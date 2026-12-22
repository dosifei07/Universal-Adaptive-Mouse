using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop.Tests;

/// <summary>
/// Structural rules for the presentation layer. They fail the build if a view
/// model starts reaching around the application services.
/// </summary>
public sealed class ArchitectureTests
{
    private static readonly string[] References =
        typeof(MainViewModel).Assembly
            .GetReferencedAssemblies()
            .Select(x => x.Name ?? string.Empty)
            .ToArray();

    [Fact]
    public void ViewModels_DoNotReferenceTheDataLayer()
    {
        Assert.DoesNotContain("UAM.Data", References);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", References);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", References);
    }

    [Fact]
    public void ViewModels_DoNotReferenceTheApprovalEngine()
    {
        // Approval happens inside IOptimizationService. A reference to the
        // engine assembly would mean a view model could call the approver.
        Assert.DoesNotContain("UAM.AdaptiveEngine", References);
    }

    [Fact]
    public void ViewModels_DoNotReferenceAUiFramework()
    {
        Assert.DoesNotContain(References, x => x.StartsWith("Avalonia", StringComparison.Ordinal));
    }

    [Fact]
    public void EverySectionIsBackedByAPageViewModel()
    {
        var pageTypes = typeof(MainViewModel).Assembly
            .GetTypes()
            .Where(x => !x.IsAbstract && typeof(PageViewModelBase).IsAssignableFrom(x))
            .ToList();

        Assert.Equal(NavigationCatalog.Items.Count, pageTypes.Count);
    }

    [Fact]
    public void ApplicationAssemblies_DoNotReferenceANetworkClient()
    {
        var assemblies = new[]
        {
            typeof(MainViewModel).Assembly,
            typeof(UAM.Application.ImportService).Assembly,
            typeof(UAM.Core.AppVersion).Assembly,
            typeof(UAM.Data.TrainingStore).Assembly
        };

        foreach (var assembly in assemblies)
        {
            var references = assembly.GetReferencedAssemblies()
                .Select(x => x.Name ?? string.Empty)
                .ToList();

            Assert.DoesNotContain(
                references,
                name => name is "System.Net.Http" or
                    "System.Net.Sockets" or
                    "System.Net.WebSockets" or
                    "System.Net.WebSockets.Client");
        }
    }

    [Fact]
    public void PackageVersionsArePinnedByLockFiles()
    {
        var root = FindRepositoryRoot();
        var projects = Directory.GetFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();

        Assert.NotEmpty(projects);

        foreach (var project in projects)
        {
            if (!File.ReadAllText(project).Contains("PackageReference", StringComparison.Ordinal))
            {
                continue;
            }

            var lockPath = Path.Combine(
                Path.GetDirectoryName(project)!,
                "packages.lock.json");

            Assert.True(File.Exists(lockPath), $"Missing lock file for {project}");
        }
    }

    [Fact]
    public void SourceDeletesOnlyItsOwnStateFiles()
    {
        // UAM writes local state beside the database and must never delete a
        // file the user brought in. That holds while every deletion call sits
        // in one of the state-file owners listed here; an import, input or
        // profile file that deletes anything fails this test.
        var root = FindRepositoryRoot();
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "src/UAM.Application/DatabaseMaintenanceService.cs",
            "src/UAM.Desktop.Shared/Diagnostics/CrashReporter.cs",
            "src/UAM.Desktop.ViewModels/TrayPreferences.cs",
            "src/UAM.Desktop.ViewModels/BackupPreferences.cs",
            "src/UAM.Desktop.ViewModels/TutorialPreferences.cs",
            "src/UAM.Desktop.ViewModels/TransformationBoundaryPreferences.cs",
            "src/UAM.Desktop.ViewModels/CrosshairPreferences.cs",
            "src/UAM.Desktop.ViewModels/AssistantPreferences.cs",
            "src/UAM.Desktop/Assistant/AssistantVoiceService.cs",
            "src/UAM.Desktop.ViewModels/TransformationRunCheckpoint.cs",
            "src/UAM.Desktop/Theming/ThemePreferences.cs",
            "src/UAM.Desktop/SingleInstanceGuard.cs",
            "src/UAM.Desktop/SelfTestRunner.cs"
        };

        var offenders = Directory
            .GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("File.Delete(", StringComparison.Ordinal) ||
                       text.Contains("Directory.Delete(", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !allowed.Contains(path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void AnalysisOptimizationAndProfileCode_DoNotReadRunSummaries()
    {
        var root = FindRepositoryRoot();
        var files = new List<string>();

        foreach (var folder in new[] { "UAM.Analytics", "UAM.AdaptiveEngine" })
        {
            files.AddRange(Directory
                .GetFiles(Path.Combine(root, "src", folder), "*.cs", SearchOption.AllDirectories)
                .Where(path =>
                    !path.Contains(Path.DirectorySeparatorChar + "bin" +
                        Path.DirectorySeparatorChar) &&
                    !path.Contains(Path.DirectorySeparatorChar + "obj" +
                        Path.DirectorySeparatorChar)));
        }

        foreach (var name in new[]
                 {
                     "AnalysisService.cs",
                     "OptimizationService.cs",
                     "ProfileService.cs",
                     "HistoryService.cs",
                     "DashboardService.cs",
                     "ProgressService.cs"
                 })
        {
            files.Add(Path.Combine(root, "src", "UAM.Application", name));
        }

        var offenders = files
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("TransformationRun", StringComparison.Ordinal) ||
                       text.Contains("TransformationRuns", StringComparison.Ordinal) ||
                       text.Contains("GameFeedback", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void GameFeedbackService_ExposesOnlyDescriptiveStorageOperations()
    {
        var methods = typeof(UAM.Application.IGameFeedbackService)
            .GetMethods()
            .Select(method => method.Name)
            .ToList();

        Assert.Equal(10, methods.Count);

        foreach (var forbidden in new[]
                 {
                     "Analyze", "Optimize", "Recommend", "Approve",
                     "Apply", "Export", "Import", "Send"
                 })
        {
            Assert.DoesNotContain(
                methods,
                name => name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void GameFeedbackFormat_HasNoRawAudioOrOutcomeFields()
    {
        var fields = new[]
            {
                typeof(UAM.GameFeedback.GameFeedbackProfile),
                typeof(UAM.GameFeedback.GameFeedbackRunSummary)
            }
            .SelectMany(type => type.GetProperties())
            .Select(property => property.Name)
            .ToList();

        foreach (var forbidden in new[]
                 {
                     "Pcm", "Waveform", "Wave", "Clip", "Spectrogram",
                     "RawAudio", "AudioData", "Transcript", "Coordinate",
                     "Timestamp", "WindowTitle", "Keystroke", "ProcessName",
                     "ProcessList", "Screenshot", "Network", "Outcome"
                 })
        {
            Assert.DoesNotContain(
                fields,
                name => name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void GameFeedbackCode_WritesNoAudioFileAndUsesNoNetwork()
    {
        var root = FindRepositoryRoot();
        var folders = new[]
        {
            "UAM.GameFeedback",
            "UAM.GameFeedback.Windows",
            "UAM.GameFeedback.Linux"
        };
        var forbidden = new[]
        {
            "File.Write", "File.Create", "File.Append", "FileStream",
            "File.Open", "new StreamWriter", "HttpClient", "WebClient",
            "System.Net", "Socket",
            "ReadProcessMemory", "WriteProcessMemory", "OpenProcess"
        };

        foreach (var folder in folders)
        {
            foreach (var path in Directory.GetFiles(
                         Path.Combine(root, "src", folder),
                         "*.cs",
                         SearchOption.AllDirectories).Where(path =>
                !path.Contains(Path.DirectorySeparatorChar + "bin" +
                    Path.DirectorySeparatorChar) &&
                !path.Contains(Path.DirectorySeparatorChar + "obj" +
                    Path.DirectorySeparatorChar)))
            {
                var text = File.ReadAllText(path);

                foreach (var token in forbidden)
                {
                    Assert.False(
                        text.Contains(token, StringComparison.Ordinal),
                        $"{Path.GetRelativePath(root, path)} contains '{token}'.");
                }
            }
        }
    }

    [Fact]
    public void GameFeedbackAssemblies_DoNotReferenceANetworkClient()
    {
        var assemblies = new[]
        {
            typeof(UAM.GameFeedback.GameFeedbackProfile).Assembly,
            typeof(UAM.GameFeedback.Windows.WindowsGameFeedbackModule).Assembly,
            typeof(UAM.GameFeedback.Linux.LinuxGameFeedbackModule).Assembly
        };

        foreach (var assembly in assemblies)
        {
            var references = assembly.GetReferencedAssemblies()
                .Select(x => x.Name ?? string.Empty)
                .ToList();

            Assert.DoesNotContain(
                references,
                name => name is "System.Net.Http" or
                    "System.Net.Sockets" or
                    "System.Net.WebSockets" or
                    "System.Net.WebSockets.Client");
        }
    }

    [Fact]
    public void RunSummaryService_ExposesNoAnalysisOrProfileOperation()
    {
        var methods = typeof(UAM.Application.ITransformationRunSummaryService)
            .GetMethods()
            .Select(method => method.Name)
            .ToList();

        Assert.Equal(5, methods.Count);
        Assert.Contains("SaveAsync", methods);
        Assert.Contains("GetSummariesAsync", methods);
        Assert.Contains("GetSummaryAsync", methods);
        Assert.Contains("DeleteAsync", methods);
        Assert.Contains("ClearAsync", methods);

        foreach (var forbidden in new[]
                 {
                     "Analyze", "Optimize", "Recommend", "Approve",
                     "Apply", "Profile", "Export", "Import"
                 })
        {
            Assert.DoesNotContain(
                methods,
                name => name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void RunSummaryFormat_HasNoRawMovementOrOutcomeFields()
    {
        var fields = typeof(UAM.Core.Models.TransformationRunSummary)
            .GetProperties()
            .Select(property => property.Name)
            .ToList();

        foreach (var forbidden in new[]
                 {
                     "Delta", "Coordinate", "Cursor", "Timestamp", "Trace",
                     "Hit", "Miss", "Error", "Keystroke", "WindowTitle",
                     "Observation", "Replay"
                 })
        {
            Assert.DoesNotContain(
                fields,
                name => name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "UAM.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("UAM.slnx was not found above the test output.");
    }
}
