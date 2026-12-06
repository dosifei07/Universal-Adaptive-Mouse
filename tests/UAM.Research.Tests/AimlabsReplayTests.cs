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
    public void Converter_LeavesUnknownOutcomeAndTrialIdentityUnavailable()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());

        var document = AimlabsReplayConverter.ToResearchDocument(report);

        Assert.Equal(ProviderRegistry.Aimlabs, document.Provider);
        Assert.Equal("aimlabs-replay-camera", document.CaptureMethod);
        Assert.Equal(30, document.Observations.Count);
        Assert.Null(document.SessionStartUtc);
        Assert.All(document.Observations, observation =>
        {
            Assert.Null(observation.Hit);
            Assert.Null(observation.SignedErrorRatio);
            Assert.Null(observation.TrialIndex);
            Assert.Null(observation.TimestampUtc);
            Assert.Equal(AimlabsOutcomeStatus.Unknown, observation.OutcomeStatus);
            Assert.Equal(
                AimlabsOutcomeStatus.Unavailable,
                observation.SignedErrorStatus);
            Assert.InRange(observation.DirectionDegrees, 0, 360);
            Assert.True(observation.DeltaSeconds > 0);
            Assert.True(observation.ReplayTimeSeconds >= 0);
        });

        Assert.Equal(
            Enumerable.Range(0, document.Observations.Count),
            document.Observations.Select(x => x.SampleIndex));
        Assert.Contains("replay-relative", document.TimeBasis);
        Assert.Contains("trialIndex is null", document.TrialIndexBasis);
        Assert.Contains("PermissionRequested", document.ImportStatus);
        Assert.False(ProviderAuthorizationRegistry.IsAuthorized(
            ProviderRegistry.Aimlabs,
            ProviderPermissionScope.CanonicalTrainingImport,
            DateTime.UtcNow));
    }

    [Fact]
    public void ResearchDocument_RemainsResearchOnlyUnderAuthorization()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());
        var document = AimlabsReplayConverter.ToResearchDocument(report);
        var authorization = ProviderAuthorizationRegistry.Get(
            ProviderRegistry.Aimlabs);

        Assert.Equal(ProviderRegistry.Aimlabs, document.Provider);
        Assert.Equal(
            ProviderAuthorizationState.PermissionRequested,
            authorization.EffectiveState(DateTime.UtcNow));
        Assert.Empty(authorization.AuthorizedScopes(DateTime.UtcNow));
        Assert.DoesNotContain(
            ProviderPermissionScope.CanonicalTrainingImport,
            authorization.AuthorizedScopes(DateTime.UtcNow));
        Assert.Throws<InvalidOperationException>(
            () => AimlabsReplayConverter.ToTrainingDocument(report));
    }

    [Fact]
    public void Converter_UsesOnlyAnExplicitSessionStartAsWallClockTime()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());
        var start = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

        var document = AimlabsReplayConverter.ToResearchDocument(
            report,
            new AimlabsReplayConversionOptions { StartUtc = start });

        Assert.Equal(start, document.SessionStartUtc);
        Assert.All(document.Observations, observation =>
            Assert.Equal(
                start.AddSeconds(observation.ReplayTimeSeconds),
                observation.TimestampUtc));
    }

    [Fact]
    public void Converter_DerivesExperimentalTrainingTrialsFromAPlausibleFit()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());
        var start = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);

        Assert.Equal(6, report.TrainingTrials.Count);

        var document = AimlabsReplayConverter.ToTrainingDocument(
            report,
            new AimlabsReplayConversionOptions { StartUtc = start });

        Assert.Equal(ProviderRegistry.Aimlabs, document.Provider);
        Assert.Equal(
            AimlabsReplayConverter.TrainingCaptureMethod,
            document.CaptureMethod);
        Assert.Equal(6, document.Observations.Count);
        Assert.All(document.Observations, observation =>
        {
            Assert.Equal(ProviderRegistry.Aimlabs, observation.GameId);
            Assert.Equal(StudyCondition.A, observation.Condition);
            Assert.Equal(StudyPhase.Calibration, observation.StudyPhase);
            Assert.True(observation.TimestampUtc >= start);
            Assert.True(observation.AcquisitionTimeMs > 0);
            Assert.InRange(observation.SignedErrorRatio, -2, 2);
            Assert.InRange(observation.SpeedPixelsPerSecond, 0, double.MaxValue);
        });

        Assert.NotNull(document.Capture);
        Assert.Contains(
            "endpoint",
            document.Capture.Value
                .GetProperty("trainingDerivation")
                .GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Converter_RefusesTrainingWithoutAnExplicitSessionStart()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());

        var exception = Assert.Throws<InvalidOperationException>(
            () => AimlabsReplayConverter.ToTrainingDocument(report));

        Assert.Contains("session start", exception.Message);
        Assert.Contains("never invents", exception.Message);
    }

    [Fact]
    public void CameraSelection_ReportsCompetingCandidatesAndStaysHeuristic()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());

        Assert.NotNull(report.CameraSelection);
        var selection = report.CameraSelection!;
        Assert.True(selection.IsHeuristic);
        Assert.Equal(report.Camera!.TimeOffset, selection.TimeOffset);
        Assert.True(selection.Candidates.Count > 1);
        Assert.Single(selection.Candidates, x => x.Selected);
        Assert.Contains("heuristic", selection.Reason);
        Assert.Contains(
            report.Warnings,
            warning => warning.Contains(
                "Camera selection is heuristic",
                StringComparison.Ordinal));
    }

    [Fact]
    public void CameraSelection_WithEqualLengthCandidatesKeepsTheFallbackOrder()
    {
        var path = WriteAmbiguousCameraFixture();

        var report = AimlabsReplayDecoder.ReadFile(path);

        Assert.NotNull(report.CameraSelection);
        var selection = report.CameraSelection!;
        Assert.True(selection.IsHeuristic);
        Assert.Equal(2, selection.Candidates.Count);
        Assert.Equal(
            selection.Candidates.Min(x => x.TimeOffset),
            selection.TimeOffset);
        Assert.Contains("from 2 candidates", selection.Reason);
    }

    [Fact]
    public void ScalarSeries_RemainExplicitlyUnidentified()
    {
        var report = AimlabsReplayDecoder.ReadFile(WriteFixture());

        Assert.Equal(2, report.ScalarSeries.Count);
        Assert.All(report.ScalarSeries, scalar =>
        {
            Assert.Equal(1, scalar.Stride);
            Assert.True(scalar.Count > 0);
            Assert.True(scalar.IsNonDecreasingTime);
            Assert.Single(scalar.Components);
            Assert.Contains("unidentified", scalar.Interpretation);
        });
    }

    [Fact]
    public void UnknownRanges_CoverTheHeaderAndTailWithoutDiscardingBytes()
    {
        var path = WriteFixture();
        var length = new FileInfo(path).Length;

        var report = AimlabsReplayDecoder.ReadFile(path);

        Assert.NotEmpty(report.UnknownRanges);
        Assert.All(report.UnknownRanges, range =>
        {
            Assert.True(range.Start >= 0);
            Assert.True(range.Length > 0);
            Assert.True(range.EndExclusive <= length);
        });
        Assert.Contains(report.UnknownRanges, range =>
            range.Start == 0 && range.Length == 20);
        Assert.Equal(
            length,
            report.UnknownRanges.Max(x => x.EndExclusive));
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

        using var documentJson = JsonDocument.Parse(
            await File.ReadAllTextAsync(documentPath));
        var root = documentJson.RootElement;

        Assert.Equal("aimlabs-replay-research", root
            .GetProperty("kind")
            .GetString());
        Assert.Equal(ProviderRegistry.Aimlabs, root
            .GetProperty("provider")
            .GetString());
        Assert.Equal("aimlabs-test", root
            .GetProperty("sourceSessionId")
            .GetString());
        Assert.Equal(
            JsonValueKind.Null,
            root.GetProperty("sessionStartUtc").ValueKind);

        var observations = root.GetProperty("observations");
        Assert.Equal(30, observations.GetArrayLength());
        Assert.Equal("task-test", root
            .GetProperty("scenarioId")
            .GetString());
        Assert.Equal(
            JsonValueKind.Null,
            observations[0].GetProperty("hit").ValueKind);
        Assert.Equal(
            JsonValueKind.Null,
            observations[0].GetProperty("signedErrorRatio").ValueKind);
        Assert.Equal(
            JsonValueKind.Null,
            observations[0].GetProperty("trialIndex").ValueKind);
        Assert.Equal(
            JsonValueKind.Null,
            observations[0].GetProperty("timestampUtc").ValueKind);
    }

    [Fact]
    public void Metadata_ReadsNestedNamedPerformanceEntries()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """
            {
              "metadata": {
                "task": "Strafeswitch Elite S2",
                "raw": {
                  "performanceData": [
                    { "name": "Shots", "value": 5999 },
                    { "name": "Hits", "value": 1480 },
                    { "name": "Misses", "value": 4519 },
                    { "name": "Accuracy", "value": 24.679 },
                    { "name": "Kills", "value": 32 },
                    { "name": "Targets", "value": 37 },
                    { "name": "Damage", "value": 220 },
                    { "name": "Time per kill", "value": 1.7873 },
                    { "name": "Bodyshots", "value": 1487 },
                    { "name": "Headshots", "value": 0 }
                  ]
                }
              }
            }
            """);

        Assert.Equal("Strafeswitch Elite S2", metadata.TaskName);
        Assert.Equal(5999, metadata.Shots);
        Assert.Equal(1480, metadata.Hits);
        Assert.Equal(4519, metadata.Misses);
        Assert.Equal(24.679, metadata.Accuracy);
        Assert.Equal(32, metadata.Kills);
        Assert.Equal(37, metadata.Targets);
        Assert.Equal(220, metadata.Damage);
        Assert.Equal(1.7873, metadata.TimePerKill);
        Assert.Equal(1487, metadata.Bodyshots);
        Assert.Equal(0, metadata.Headshots);
        Assert.True(metadata.HasPerformanceData);

        Assert.Contains(
            metadata.ConsistencyWarnings,
            warning => warning.Contains("bodyshots", StringComparison.Ordinal) &&
                       warning.Contains("hits", StringComparison.Ordinal));
    }

    [Fact]
    public void Metadata_ReadsNestedPerformanceObjectsAndKeepsMissingFieldsNull()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """
            {
              "metadata": {
                "raw": {
                  "performanceData": {
                    "shots": 100,
                    "hits": 25,
                    "accuracy": { "value": 25.0 },
                    "kills": { "statistic": 4 }
                  }
                }
              }
            }
            """);

        Assert.Equal(100, metadata.Shots);
        Assert.Equal(25, metadata.Hits);
        Assert.Equal(25, metadata.Accuracy);
        Assert.Equal(4, metadata.Kills);
        Assert.Null(metadata.Misses);
        Assert.Null(metadata.Targets);
        Assert.Null(metadata.Damage);
        Assert.Null(metadata.TimePerKill);
        Assert.Null(metadata.Bodyshots);
        Assert.Null(metadata.Headshots);
        Assert.True(metadata.HasPerformanceData);
        Assert.Empty(metadata.ConsistencyWarnings);
    }

    [Fact]
    public void CliMetadataSummary_ShowsAvailableValuesAndQuestionMarks()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """
            {
              "task": "Strafeswitch Elite S2",
              "performanceData": {
                "shots": 5999,
                "hits": 1480,
                "misses": 4519,
                "accuracy": 24.679,
                "kills": 32,
                "targets": 37,
                "bodyshots": 1487,
                "headshots": 0
              }
            }
            """);

        var lines = ResearchApplication.FormatAimlabsMetadata(metadata);

        Assert.Contains(lines, line => line.Contains("Strafeswitch Elite S2"));
        Assert.Contains(lines, line => line.Contains("shots:") &&
                                       line.Contains("5999"));
        Assert.Contains(lines, line => line.Contains("hits:") &&
                                       line.Contains("1480"));
        Assert.Contains(lines, line => line.Contains("accuracy:") &&
                                       line.Contains("24.679"));
        Assert.Contains(lines, line => line.Contains("bodyshots:") &&
                                       line.Contains("1487"));
        Assert.Contains(lines, line => line.Contains("damage:") &&
                                       line.Contains("?"));
        Assert.Contains(lines, line => line.Contains("time/kill:") &&
                                       line.Contains("?"));
        Assert.Contains(lines, line => line.StartsWith(
            "warning:",
            StringComparison.Ordinal));
    }

    [Fact]
    public void Metadata_PrefersPerformanceDataOverAmbientDuplicateKeys()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """
            {
              "shots": 0,
              "accuracy": 0,
              "metadata": {
                "raw": {
                  "performanceData": {
                    "shots": 5999,
                    "accuracy": 24.679
                  }
                }
              }
            }
            """);

        Assert.Equal(5999, metadata.Shots);
        Assert.Equal(24.679, metadata.Accuracy);
    }

    [Fact]
    public void Metadata_WithNoPerformanceBlockLeavesAllMetricsUnavailable()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """{ "task": "Strafeswitch Elite S2" }""");

        Assert.Equal("Strafeswitch Elite S2", metadata.TaskName);
        Assert.False(metadata.HasPerformanceData);
        Assert.Null(metadata.Shots);
        Assert.Null(metadata.Hits);
        Assert.Null(metadata.Accuracy);
        Assert.Null(metadata.Kills);
        Assert.Null(metadata.Misses);
        Assert.Null(metadata.Targets);
        Assert.Null(metadata.Damage);
        Assert.Null(metadata.TimePerKill);
        Assert.Null(metadata.Bodyshots);
        Assert.Null(metadata.Headshots);
    }

    [Fact]
    public void Metadata_PreservesInconsistentSourceValuesInsteadOfReconciling()
    {
        var metadata = AimlabsSessionMetadata.FromJson(
            """
            {
              "performanceData": {
                "shots": 5999,
                "hits": 1480,
                "misses": 4519,
                "accuracy": 24.679,
                "kills": 32,
                "targets": 37,
                "damage": 220,
                "timePerKill": 1.7873,
                "bodyshots": 1487,
                "headshots": 0
              }
            }
            """);

        Assert.Equal(1487, metadata.Bodyshots);
        Assert.Equal(1480, metadata.Hits);
        Assert.Equal(0, metadata.Headshots);
        Assert.NotEqual(
            metadata.Hits,
            metadata.Bodyshots + metadata.Headshots);
        Assert.Contains(
            metadata.ConsistencyWarnings,
            warning => warning.Contains(
                "source values preserved unchanged",
                StringComparison.Ordinal));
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

    private string WriteAmbiguousCameraFixture()
    {
        var builder = new ReplayBuilder();
        var times = Enumerable.Range(0, 12).Select(x => (float)x).ToArray();

        for (var pair = 0; pair < 2; pair++)
        {
            var values = new float[times.Length * 3];

            for (var index = 0; index < times.Length; index++)
            {
                values[index * 3] = (float)(pair * 90 + index);
                values[index * 3 + 1] = (float)(index * 0.5);
                values[index * 3 + 2] = pair;
            }

            builder.WritePair(times, values, 3);
        }

        var path = Path.Combine(
            _directory,
            $"ambiguous-{Guid.NewGuid():N}.avro");
        File.WriteAllBytes(path, builder.ToArray());
        return path;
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
