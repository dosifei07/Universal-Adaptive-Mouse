using System.Buffers.Binary;
using UAM.AimlabsExperimental;
using UAM.Application;
using UAM.Core.Models;
using UAM.Research.Aimlabs;

namespace UAM.Desktop.Tests;

/// <summary>
/// The Aimlabs module is removable: these tests pin both the real experimental
/// path and the stable no-op fallback. They also prove that replay-derived
/// observations reach the same dashboard/analysis pipeline as UAM Lab data.
/// </summary>
public sealed class AimlabsExperimentalModuleTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "uam-aimlabs-module-tests",
        Guid.NewGuid().ToString("N"));

    private readonly string _databasePath;

    public AimlabsExperimentalModuleTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "uam.db");
    }

    [Fact]
    public async Task ImportIsRefusedWhileExperimentalModeIsOff()
    {
        var experimental = new FileExperimentalModeService(
            ExperimentalModePaths.ForDatabase(_databasePath));
        var module = AimlabsExperimentalModule.Create(
            experimental,
            new TrainingStoreFactory(_databasePath));

        Assert.True(module.IsAvailable);
        Assert.False(module.IsEnabled);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => module.TrainingImport.ImportAsync(
                WriteReplayFixture(),
                new AimlabsReplayImportOptions
                {
                    StartUtc = new DateTime(
                        2026,
                        6,
                        1,
                        10,
                        0,
                        0,
                        DateTimeKind.Utc)
                }));
    }

    [Fact]
    public async Task ReplayImportFeedsTheCanonicalDashboardPipeline()
    {
        var experimental = new FileExperimentalModeService(
            ExperimentalModePaths.ForDatabase(_databasePath));
        await experimental.SetEnabledAsync(
            true,
            ExperimentalModeNotice.AimlabsWarning,
            new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc));

        var module = AimlabsExperimentalModule.Create(
            experimental,
            new TrainingStoreFactory(_databasePath));

        Assert.True(module.IsEnabled);

        var result = await module.TrainingImport.ImportAsync(
            WriteReplayFixture(),
            new AimlabsReplayImportOptions
            {
                StartUtc = new DateTime(
                    2026,
                    6,
                    1,
                    10,
                    0,
                    0,
                    DateTimeKind.Utc),
                SessionId = "aimlabs-module-test",
                PixelsPerDegree = 10
            });

        Assert.Equal(ImportOutcome.Imported, result.Outcome);
        Assert.Equal(6, result.SavedCount);
        Assert.Equal(ProviderRegistry.Aimlabs, result.Document.Provider);
        Assert.Equal(
            AimlabsReplayConverter.TrainingCaptureMethod,
            result.Document.CaptureMethod);

        await using var store = await new TrainingStoreFactory(_databasePath)
            .CreateAsync();

        var observations = await store.LoadObservationsAsync();

        Assert.Equal(6, observations.Count);
        Assert.All(observations, observation =>
        {
            Assert.Equal(ProviderRegistry.Aimlabs, observation.GameId);
            Assert.Equal("aimlabs-module-test", observation.SessionId);
            Assert.Equal(StudyCondition.A, observation.Condition);
            Assert.Equal(StudyPhase.Calibration, observation.StudyPhase);
            Assert.True(observation.SpeedPixelsPerSecond > 0);
        });

        var summary = await new DashboardService(
            new TrainingStoreFactory(_databasePath),
            new UamApplicationOptions { DatabasePath = _databasePath })
            .GetSummaryAsync();

        Assert.NotEmpty(summary.DirectionalEstimates);
        Assert.Equal(6, summary.ObservationCount);
    }

    [Fact]
    public async Task DisabledFallbackKeepsStablePolicyAndRefusesTraining()
    {
        var module = new DisabledAimlabsExperimentalModule(
            new TrainingStoreFactory(_databasePath));

        Assert.False(module.IsAvailable);
        Assert.False(module.IsEnabled);
        Assert.False(module.ImportPolicy.CanImport(
            ProviderRegistry.Get(ProviderRegistry.Aimlabs)));
        Assert.Same(
            CodeDefinedProviderAuthorizationStore.Instance,
            module.AuthorizationStore);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => module.TrainingImport.ImportAsync("unused.avro"));
    }

    private string WriteReplayFixture()
    {
        var builder = new ReplayBuilder();
        var cameraTimes = Enumerable.Range(0, 31)
            .Select(x => (float)x)
            .ToArray();
        var cameraValues = new float[cameraTimes.Length * 3];

        var targets = new Dictionary<int, double[]>
        {
            [5] = [3, 1, 10],
            [10] = [-4, 2, 12],
            [15] = [5, 3, 15],
            [20] = [-6, 1, 8],
            [25] = [2, 4, 20],
            [30] = [-3, 0, 9]
        };

        foreach (var (time, position) in targets)
        {
            var length = Math.Sqrt(
                (position[0] * position[0]) +
                (position[1] * position[1]) +
                (position[2] * position[2]));
            var x = position[0] / length;
            var y = position[1] / length;
            var z = position[2] / length;
            var pitch = -Math.Asin(y);
            var yaw = Math.Atan2(x, z);

            cameraValues[time * 3] = (float)(yaw * 180 / Math.PI);
            cameraValues[(time * 3) + 1] = (float)(pitch * 180 / Math.PI);
        }

        builder.WritePair(cameraTimes, cameraValues, 3);

        foreach (var (end, position) in targets)
        {
            var times = Enumerable.Range(0, 5)
                .Select(x => (float)(end - 2 + (x * 0.5)))
                .ToArray();
            var positions = new float[times.Length * 3];

            for (var index = 0; index < times.Length; index++)
            {
                positions[index * 3] = (float)position[0];
                positions[(index * 3) + 1] = (float)position[1];
                positions[(index * 3) + 2] = (float)position[2];
            }

            builder.WritePair(times, positions, 3);
        }

        var path = Path.Combine(
            _directory,
            $"replay-{Guid.NewGuid():N}.avro");
        File.WriteAllBytes(path, builder.ToArray());
        return path;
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

        private void WriteArray(IReadOnlyList<float> values, int stride)
        {
            WriteVarint(values.Count / stride);
            Span<byte> buffer = stackalloc byte[sizeof(float)];

            foreach (var value in values)
            {
                BinaryPrimitives.WriteSingleLittleEndian(buffer, value);
                _stream.Write(buffer);
            }

            _stream.WriteByte(0);
        }

        private void WriteVarint(long value)
        {
            var raw = (ulong)((value << 1) ^ (value >> 63));

            while (raw >= 0x80)
            {
                _stream.WriteByte((byte)(raw | 0x80));
                raw >>= 7;
            }

            _stream.WriteByte((byte)raw);
        }

        public byte[] ToArray()
        {
            return _stream.ToArray();
        }
    }
}
