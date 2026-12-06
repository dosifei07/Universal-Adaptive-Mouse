using System.Buffers.Binary;
using System.Text;

namespace UAM.Research.Aimlabs;

/// <summary>
/// Semantic decode of the Aimlabs gameplay record. Replays written by the
/// current client are raw Avro records (not container files) using the public
/// schema emitted by the replay writer: one <c>GameplayData</c> record with
/// player position/rotation tracks, target tracks, gameplay events and stats.
///
/// The earlier decoder inferred field meaning from byte shape. This type is
/// different: when the record parses against the declared schema, player,
/// target and event semantics are read directly, so shot/hit/miss outcomes are
/// no longer guessed.
/// </summary>
public sealed record AimlabsGameplayData
{
    public required string SchemaVersion { get; init; }

    public required AimlabsPlayerTracks Player { get; init; }

    public required IReadOnlyList<AimlabsTargetData> Targets { get; init; }

    public required IReadOnlyList<AimlabsGameplayEvent> Events { get; init; }

    public required AimlabsGameplayStats Stats { get; init; }

    public required IReadOnlyList<AimlabsPause> Pauses { get; init; }

    public string? Custom { get; init; }
}

public sealed record AimlabsPlayerTracks
{
    public required AimlabsKeyedVector3 Position { get; init; }

    /// <summary>Euler rotation in degrees; X is pitch, Y is yaw, Z is roll.</summary>
    public required AimlabsKeyedVector3 Rotation { get; init; }

    public required AimlabsKeyedFloat Fov { get; init; }
}

public sealed record AimlabsTargetData
{
    public required int Id { get; init; }

    public required int Type { get; init; }

    public required double SpawnTime { get; init; }

    public required double DestroyTime { get; init; }

    public required double TimeToLive { get; init; }

    public required AimlabsKeyedVector3 Position { get; init; }

    /// <summary>
    /// Visual scaling track. The replay stores the target's local scale here;
    /// it is needed to recover the visual centre and angular radius because a
    /// target's <see cref="Position"/> is its pivot, not necessarily its centre.
    /// </summary>
    public required AimlabsKeyedVector3 Scaling { get; init; }

    public required AimlabsKeyedBool Visible { get; init; }
}

public sealed record AimlabsGameplayEvent
{
    public required double Time { get; init; }

    public required int Type { get; init; }

    public required int SenderId { get; init; }

    public required int ReceiverId { get; init; }

    public string? CustomData { get; init; }
}

public sealed record AimlabsGameplayStats
{
    public required AimlabsKeyedFloat Score { get; init; }

    public required AimlabsKeyedFloat Accuracy { get; init; }
}

public sealed record AimlabsPause
{
    public required long Begin { get; init; }

    public required long End { get; init; }
}

/// <summary>Event type values from the replay schema.</summary>
public static class AimlabsEventType
{
    public const int TaskStart = 0;
    public const int TaskEnd = 1;
    public const int TargetKill = 2;
    public const int TargetMiss = 3;
    public const int TargetOutOfTime = 4;
    public const int TargetSpawn = 5;
    public const int OnTarget = 6;
    public const int OffTarget = 7;
    public const int TargetHit = 8;
    public const int TargetRespawn = 9;
    public const int TargetStartMotion = 10;
    public const int TargetStopMotion = 11;
    public const int SoundStart = 12;
    public const int PlayerShot = 13;
    public const int TargetShot = 14;
}

public readonly record struct AimlabsVector3(double X, double Y, double Z);

public sealed record AimlabsKeyedVector3
{
    public required IReadOnlyList<double> Keys { get; init; }

    public required IReadOnlyList<AimlabsVector3> Values { get; init; }
}

public sealed record AimlabsKeyedFloat
{
    public required IReadOnlyList<double> Keys { get; init; }

    public required IReadOnlyList<double> Values { get; init; }
}

public sealed record AimlabsKeyedBool
{
    public required IReadOnlyList<double> Keys { get; init; }

    public required IReadOnlyList<bool> Values { get; init; }
}

/// <summary>
/// Reads the raw Avro gameplay record used by current Aimlabs replays. Both
/// the single-player schema (2.0) and the multiplayer-extended schema (2.1)
/// are accepted. Unknown or older layouts fail closed and the caller falls
/// back to the structural scanner.
/// </summary>
public static class AimlabsGameplayReader
{
    private const int MaximumArrayEntries = 1_000_000;
    private const int MaximumStringBytes = 4 * 1024 * 1024;

    public static AimlabsGameplayData? TryRead(
        ReadOnlySpan<byte> data,
        out string? error)
    {
        error = null;

        if (data.Length < 16)
        {
            error = "file is too small to contain a replay record";
            return null;
        }

        if (data[0] == (byte)'O' &&
            data[1] == (byte)'b' &&
            data[2] == (byte)'j')
        {
            error = "Avro container files are not supported; a raw replay " +
                    "record is expected";
            return null;
        }

        var bytes = data.ToArray();
        string singleError;

        try
        {
            var reader = new Reader(bytes);
            var data20 = ReadGameplay(reader, multiplayer: false);

            if (reader.Remaining == 0)
            {
                return data20 with { SchemaVersion = "2.0" };
            }

            singleError = $"{reader.Remaining} trailing byte(s) after the " +
                          "single-player record";
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
            ArgumentOutOfRangeException or
            IndexOutOfRangeException)
        {
            singleError = exception.Message;
        }

        try
        {
            var reader = new Reader(bytes);
            var data21 = ReadGameplay(reader, multiplayer: true);

            if (reader.Remaining == 0)
            {
                return data21 with { SchemaVersion = "2.1" };
            }

            error = $"{reader.Remaining} trailing byte(s) after the " +
                    $"multiplayer record (single-player: {singleError})";
            return null;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
            ArgumentOutOfRangeException or
            IndexOutOfRangeException)
        {
            error = $"single-player: {singleError}; multiplayer: " +
                    exception.Message;
            return null;
        }
    }

    private static AimlabsGameplayData ReadGameplay(
        Reader reader,
        bool multiplayer)
    {
        var player = ReadPlayer(reader);

        if (multiplayer)
        {
            // IdentifiedPlayerData: id, objectId, player. The local player is
            // also present in the first field, so these entries are not needed
            // for single-user training data.
            reader.ReadArray(item =>
            {
                item.ReadLong();
                item.ReadLong();
                ReadPlayer(item);
                return 0;
            });
        }

        var targets = reader.ReadArray(ReadTarget);
        var events = reader.ReadArray(ReadEvent);
        var stats = ReadStats(reader);
        var pauses = reader.ReadArray(item => new AimlabsPause
        {
            Begin = item.ReadLong(),
            End = item.ReadLong()
        });
        var custom = ReadOptionalString(reader);

        if (multiplayer)
        {
            // KeyInt: key float[], value int[]. Read and discard.
            reader.ReadFloats();
            reader.ReadLongs();
        }

        return new AimlabsGameplayData
        {
            SchemaVersion = multiplayer ? "2.1" : "2.0",
            Player = player,
            Targets = targets,
            Events = events,
            Stats = stats,
            Pauses = pauses,
            Custom = custom
        };
    }

    private static AimlabsPlayerTracks ReadPlayer(Reader reader)
    {
        var position = ReadKeyedVector3(reader);
        var rotation = ReadKeyedVector3(reader);
        ReadKeyedVector3(reader); // scaling
        ReadKeyedAnimState(reader);
        var fov = ReadKeyedFloat(reader);
        ReadKeyedFloat(reader); // health
        ReadKeyedBool(reader);  // firstPerson

        return new AimlabsPlayerTracks
        {
            Position = position,
            Rotation = rotation,
            Fov = fov
        };
    }

    private static AimlabsTargetData ReadTarget(Reader reader)
    {
        var id = checked((int)reader.ReadLong());
        var type = checked((int)reader.ReadLong());
        var spawnTime = reader.ReadFloat();
        var destroyTime = reader.ReadFloat();
        var timeToLive = reader.ReadFloat();
        var position = ReadKeyedVector3(reader);
        ReadKeyedVector3(reader); // rotation
        var scaling = ReadKeyedVector3(reader);
        ReadKeyedColorArray(reader);
        ReadKeyedFloat(reader);   // health
        var visible = ReadKeyedBool(reader);

        return new AimlabsTargetData
        {
            Id = id,
            Type = type,
            SpawnTime = spawnTime,
            DestroyTime = destroyTime,
            TimeToLive = timeToLive,
            Position = position,
            Scaling = scaling,
            Visible = visible
        };
    }

    private static AimlabsGameplayEvent ReadEvent(Reader reader)
    {
        var time = reader.ReadFloat();
        var type = checked((int)reader.ReadLong());
        var sender = checked((int)reader.ReadLong());
        var receiver = checked((int)reader.ReadLong());
        var custom = ReadOptionalString(reader);

        return new AimlabsGameplayEvent
        {
            Time = time,
            Type = type,
            SenderId = sender,
            ReceiverId = receiver,
            CustomData = custom
        };
    }

    private static AimlabsGameplayStats ReadStats(Reader reader)
    {
        return new AimlabsGameplayStats
        {
            Score = ReadKeyedFloat(reader),
            Accuracy = ReadKeyedFloat(reader)
        };
    }

    private static AimlabsKeyedVector3 ReadKeyedVector3(Reader reader)
    {
        var keys = reader.ReadFloats();
        var values = reader.ReadArray(item => new AimlabsVector3(
            item.ReadFloat(),
            item.ReadFloat(),
            item.ReadFloat()));

        return new AimlabsKeyedVector3 { Keys = keys, Values = values };
    }

    private static AimlabsKeyedFloat ReadKeyedFloat(Reader reader)
    {
        return new AimlabsKeyedFloat
        {
            Keys = reader.ReadFloats(),
            Values = reader.ReadFloats()
        };
    }

    private static AimlabsKeyedBool ReadKeyedBool(Reader reader)
    {
        return new AimlabsKeyedBool
        {
            Keys = reader.ReadFloats(),
            Values = reader.ReadArray(item => item.ReadBoolean())
        };
    }

    private static void ReadKeyedAnimState(Reader reader)
    {
        reader.ReadFloats();
        reader.ReadArray(item =>
        {
            var name = item.ReadString();
            var time = item.ReadFloat();
            return (name, time);
        });
    }

    private static void ReadKeyedColorArray(Reader reader)
    {
        reader.ReadFloats();
        reader.ReadArray(item => item.ReadArray(colour =>
        {
            colour.ReadFloat();
            colour.ReadFloat();
            colour.ReadFloat();
            colour.ReadFloat();
            return 0;
        }));
    }

    private static string? ReadOptionalString(Reader reader)
    {
        var branch = reader.ReadLong();

        return branch switch
        {
            0 => null,
            1 => reader.ReadString(),
            _ => throw new InvalidOperationException(
                $"unknown union branch {branch} for an optional string")
        };
    }

    private sealed class Reader(byte[] data)
    {
        private readonly byte[] _data = data;
        private int _position;

        public int Remaining => _data.Length - _position;

        public long ReadLong()
        {
            ulong raw = 0;
            var shift = 0;

            while (shift < 64)
            {
                Need(1);
                var current = _data[_position++];
                raw |= (ulong)(current & 0x7F) << shift;

                if ((current & 0x80) == 0)
                {
                    return (long)(raw >> 1) ^ -(long)(raw & 1);
                }

                shift += 7;
            }

            throw new InvalidOperationException("Avro varint is too long");
        }

        public float ReadFloat()
        {
            Need(sizeof(float));
            var value = BinaryPrimitives.ReadSingleLittleEndian(
                _data.AsSpan(_position, sizeof(float)));
            _position += sizeof(float);
            return value;
        }

        public bool ReadBoolean()
        {
            Need(1);
            return _data[_position++] != 0;
        }

        public string ReadString()
        {
            var length = ReadLong();

            if (length < 0 || length > MaximumStringBytes)
            {
                throw new InvalidOperationException(
                    $"invalid Avro string length {length}");
            }

            Need((int)length);
            var value = Encoding.UTF8.GetString(
                _data,
                _position,
                (int)length);
            _position += (int)length;
            return value;
        }

        public T[] ReadArray<T>(Func<Reader, T> item)
        {
            var values = new List<T>();

            while (true)
            {
                var count = ReadLong();

                if (count == 0)
                {
                    return values.ToArray();
                }

                if (count < 0)
                {
                    count = -count;
                    ReadLong(); // block byte size
                }

                if (count > MaximumArrayEntries)
                {
                    throw new InvalidOperationException(
                        $"array count {count} exceeds the safety limit");
                }

                for (var index = 0; index < count; index++)
                {
                    values.Add(item(this));
                }
            }
        }

        public double[] ReadFloats()
        {
            return ReadArray(item => (double)item.ReadFloat());
        }

        public long[] ReadLongs()
        {
            return ReadArray(item => item.ReadLong());
        }

        private void Need(int count)
        {
            if (count < 0 || _position > _data.Length - count)
            {
                throw new InvalidOperationException(
                    "unexpected end of replay data");
            }
        }
    }
}

/// <summary>Extracts view-rotation movement samples from a decoded rotation track.</summary>
public static class AimlabsGameplayMovement
{
    public static IReadOnlyList<AimlabsMovementSample> Extract(
        AimlabsKeyedVector3 rotation)
    {
        ArgumentNullException.ThrowIfNull(rotation);

        var samples = new List<AimlabsMovementSample>();

        for (var index = 1; index < rotation.Keys.Count; index++)
        {
            var deltaSeconds = rotation.Keys[index] - rotation.Keys[index - 1];

            if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
            {
                continue;
            }

            var previous = rotation.Values[index - 1];
            var current = rotation.Values[index];
            var yawDelta = ShortestDeltaDegrees(previous.Y, current.Y);
            // Pitch is stored as Euler degrees in [0, 360), so a value just
            // below zero appears as e.g. 359.963. Take the shortest signed
            // delta or the wrap looks like a 360-degree flick.
            var pitchDelta = ShortestDeltaDegrees(previous.X, current.X);
            var magnitude = Math.Sqrt(
                (yawDelta * yawDelta) + (pitchDelta * pitchDelta));

            samples.Add(new AimlabsMovementSample
            {
                TimeSeconds = rotation.Keys[index],
                DeltaSeconds = deltaSeconds,
                YawDeltaDegrees = yawDelta,
                PitchDeltaDegrees = pitchDelta,
                DirectionDegrees = NormalizeDegrees(
                    Math.Atan2(pitchDelta, yawDelta) * 180 / Math.PI),
                AngularSpeedDegreesPerSecond = magnitude / deltaSeconds
            });
        }

        return samples;
    }

    internal static double ShortestDeltaDegrees(double from, double to)
    {
        var delta = (to - from) % 360;

        if (delta > 180)
        {
            delta -= 360;
        }
        else if (delta < -180)
        {
            delta += 360;
        }

        return delta;
    }

    internal static double NormalizeDegrees(double value)
    {
        var normalized = value % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }
}
