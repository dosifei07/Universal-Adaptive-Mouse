using System.Buffers.Binary;
using System.Text.Json;
using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Research;
using UAM.Research.Aimlabs;

namespace UAM.Research.Tests;

/// <summary>
/// The replay decoder is a field-boundary tool, not a claim that the whole file
/// is an Avro container. These fixtures reproduce the observed packed-array
/// shape: a 20-byte header, then repeated (time[], vec3[]) and (time[], scalar[])
/// pairs, each terminated by a zero byte.
/// </summary>
public sealed class AimlabsReplayTests : IDisposable
{
    private static readonly double[][] TargetPositions =
    [
        [3, 1, 10],
        [-4, 2, 12],
        [5, 3, 15],
        [-6, 1, 8],
        [2, 4, 20],
        [-3, 0, 9]
    ];

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-aimlabs-tests",
        Guid.NewGuid().ToString("N"));

    public AimlabsReplayTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Decode_FindsTheCameraTargetTracksScalarSeriesAndUnknownBytes()
    {
        var path = WriteFixture();

        var report = AimlabsReplayDecoder.ReadFile(path);

        Assert.NotNull(report.Camera);
        Assert.Equal(31, report.Camera!.Count);
        Assert.Equal(6, report.TargetTracks.Count);
        Assert.True(
            report.ScalarSeries.Count == 2,
            string.Join(
                " | ",
                report.Series.Select(x =>
                    $"{x.TimeOffset}:{x.ValueOffset}:stride{x.Stride}:{x.Kind}")));
        Assert.Equal(30, report.Movement.Count);
        Assert.NotEmpty(report.UnknownRanges);
        Assert.Contains(report.Arrays, x => x.Offset == 20 && x.Stride == 1);
    }

    [Fact]
    public void TrackFit_RecoversTheCameraPositionAndYawColumn()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());

        var fit = report.TrackFit;

        Assert.NotNull(fit);
        Assert.Equal(6, fit!.TargetCount);
        Assert.Equal(0, fit.YawColumn);
        Assert.Equal(1, fit.PitchColumn);
        Assert.Equal(1, fit.PitchSign);
        Assert.Equal(0, fit.CameraX, 6);
        Assert.Equal(0, fit.CameraY, 6);
        Assert.Equal(0, fit.CameraZ, 6);
        Assert.True(fit.MedianAngularErrorDegrees < 0.5);
        Assert.Equal(1, fit.FractionWithin3Degrees, 6);
        Assert.True(fit.IsPlausible);
    }

    [Fact]
    public void Decode_KeepsTheCompanionStatisticsSeparate()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """
            {
              "task": "rA S4 Wideswitch Med",
              "taskDuration": 60,
              "recordedShotsStatistic": 5999,
              "recordedHitsStatistic": 2392,
              "accuracy": 0.3987,
              "kills": 119,
              "bodyshots": 2403,
              "score": { "value": 1234 }
            }
            """);

        Assert.Equal("rA S4 Wideswitch Med", metadata.TaskName);
        Assert.Equal(60, metadata.DurationSeconds);
        Assert.Equal(5999, metadata.Shots);
        Assert.Equal(2392, metadata.Hits);
        Assert.Equal(2403, metadata.Numbers["bodyshots"]);
        Assert.Equal(1234, metadata.Numbers["score"]);
        Assert.Equal(0.3987, metadata.Accuracy);
    }

    [Fact]
    public void Converter_BuildsNeutralObservationsAndStatesWhatIsUndecoded()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());

        var document = AimlabsReplayConverter.ToTrainingDocument(report);

        Assert.Equal(ProviderRegistry.Aimlabs, document.Provider);
        Assert.Equal("aimlabs-replay-camera", document.CaptureMethod);
        Assert.Equal(30, document.Observations.Count);
        Assert.All(document.Observations, observation =>
        {
            Assert.Equal("aimlabs", observation.GameId);
            Assert.Equal(0, observation.SignedErrorRatio);
            Assert.False(observation.Hit);
            Assert.InRange(observation.DirectionDegrees, 0, 360);
            Assert.True(observation.AcquisitionTimeMs > 0);
        });

        Assert.NotNull(document.Capture);
        var decoded = document.Capture!.Value
            .GetProperty("decoded");
        Assert.True(decoded.GetProperty("cameraOrientation").GetBoolean());
        Assert.False(decoded.GetProperty("shotEvents").GetBoolean());
        Assert.False(decoded.GetProperty("hitOrMiss").GetBoolean());
        Assert.False(decoded.GetProperty("signedEndpointError").GetBoolean());
    }

    [Fact]
    public async Task Command_WritesTheReportAndAnUnimportedDocument()
    {
        var replay = WriteFixture();
        var metadata = Path.Combine(_directory, "session.json");
        var reportPath = Path.Combine(_directory, "out", "report.json");
        var documentPath = Path.Combine(_directory, "out", "document.json");

        await File.WriteAllTextAsync(
            metadata,
            """
            {
              "task": "rA S4 Wideswitch Med",
              "taskDuration": 60,
              "recordedShotsStatistic": 5999,
              "recordedHitsStatistic": 2392,
              "accuracy": 0.3987,
              "kills": 119
            }
            """);

        var exitCode = await ResearchApplication.RunAsync(
        [
            ResearchApplication.AimlabsReplayCommand,
            replay,
            "--metadata",
            metadata,
            "--report",
            reportPath,
            "--document",
            documentPath,
            "--session",
            "aimlabs-test",
            "--scenario",
            "task-test"
        ]);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(reportPath));
        Assert.True(File.Exists(documentPath));

        using var reportJson = JsonDocument.Parse(
            await File.ReadAllTextAsync(reportPath));
        Assert.Equal(6, reportJson.RootElement
            .GetProperty("targetTracks")
            .GetArrayLength());

        var document = TrainingDocumentJson.Deserialize(
            await File.ReadAllTextAsync(documentPath));

        Assert.Equal(ProviderRegistry.Aimlabs, document.Provider);
        Assert.Equal("aimlabs-test", document.SourceSessionId);
        Assert.Equal("task-test", document.Observations[0].ScenarioId);
        Assert.Equal(30, document.Observations.Count);
    }

    [Fact]
    public void Varint_ReadsTheZigZagEncodingUsedByTheArrays()
    {
        var bytes = WriteVarint(3237);

        var found = AimlabsReplayDecoder.TryReadVarint(
            bytes,
            0,
            out var value,
            out var next);

        Assert.True(found);
        Assert.Equal(3237, value);
        Assert.Equal(bytes.Length, next);
    }

    private string WriteFixture()
    {
        var builder = new ReplayBuilder();

        var cameraTimes = Enumerable.Range(0, 31)
            .Select(x => (float)x)
            .ToArray();
        var cameraValues = new float[cameraTimes.Length * 3];

        var targetEnds = new Dictionary<int, double[]>
        {
            [5] = TargetPositions[0],
            [10] = TargetPositions[1],
            [15] = TargetPositions[2],
            [20] = TargetPositions[3],
            [25] = TargetPositions[4],
            [30] = TargetPositions[5]
        };

        for (var index = 0; index < cameraTimes.Length; index++)
        {
            var time = (int)cameraTimes[index];

            if (targetEnds.TryGetValue(time, out var target))
            {
                var length = Math.Sqrt(
                    target[0] * target[0] +
                    target[1] * target[1] +
                    target[2] * target[2]);
                var x = target[0] / length;
                var y = target[1] / length;
                var z = target[2] / length;
                var pitch = -Math.Asin(y);
                var yaw = Math.Atan2(x, z);

                cameraValues[index * 3] = (float)NormalizeDegrees(
                    yaw * 180 / Math.PI);
                cameraValues[index * 3 + 1] = (float)(pitch * 180 / Math.PI);
                cameraValues[index * 3 + 2] = 0;
            }
        }

        builder.WritePair(cameraTimes, cameraValues, 3);

        foreach (var (end, position) in targetEnds)
        {
            var times = Enumerable.Range(0, 5)
                .Select(x => (float)(end - 2 + x * 0.5))
                .ToArray();
            var positions = new float[times.Length * 3];

            for (var index = 0; index < times.Length; index++)
            {
                positions[index * 3] = (float)position[0];
                positions[index * 3 + 1] = (float)position[1];
                positions[index * 3 + 2] = (float)position[2];
            }

            builder.WritePair(times, positions, 3);
        }

        builder.WritePair(
            [0, 1, 2, 3, 4, 5],
            [0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 1.0f],
            1);
        builder.WritePair(
            [0, 1, 2, 3, 4, 5],
            [100f, 200f, 300f, 400f, 500f, 600f],
            1);
        builder.WriteUnknown(37);

        var path = Path.Combine(_directory, $"replay-{Guid.NewGuid():N}.avro");
        File.WriteAllBytes(path, builder.ToArray());
        return path;
    }

    private static double NormalizeDegrees(double value)
    {
        var normalized = value % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }

    private static byte[] WriteVarint(long value)
    {
        var stream = new MemoryStream();
        WriteVarint(stream, value);
        return stream.ToArray();
    }

    private static void WriteVarint(Stream stream, long value)
    {
        var raw = (ulong)((value << 1) ^ (value >> 63));

        while (raw >= 0x80)
        {
            stream.WriteByte((byte)(raw | 0x80));
            raw >>= 7;
        }

        stream.WriteByte((byte)raw);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp output is disposable.
        }
    }

    private sealed class ReplayBuilder
    {
        private readonly MemoryStream _stream = new();

        public ReplayBuilder()
        {
            // The observed files carry a 20-byte header before the first
            // packed float32 array.
            _stream.Write(new byte[20]);
        }

        public void WritePair(
            IReadOnlyList<float> times,
            IReadOnlyList<float> values,
            int stride)
        {
            WriteArray(times, 1);
            WriteArray(values, stride);
        }

        public void WriteArray(IReadOnlyList<float> values, int stride)
        {
            WriteVarint(_stream, values.Count / stride);
            Span<byte> buffer = stackalloc byte[sizeof(float)];

            foreach (var value in values)
            {
                BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
                _stream.Write(buffer);
            }

            _stream.WriteByte(0);
        }

        public void WriteUnknown(int count)
        {
            _stream.Write(Enumerable.Repeat((byte)0xA5, count).ToArray());
        }

        public byte[] ToArray()
        {
            return _stream.ToArray();
        }
    }
}
