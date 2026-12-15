using Avalonia.Controls;
using Avalonia.Platform;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.Shared.Navigation;
using UAM.Desktop.ViewModels;

namespace UAM.Desktop;

/// <summary>
/// Runs the small packaged-app health check behind <c>--self-test</c>. It
/// works against a temporary data folder, imports an embedded sample through
/// the normal import gate, and opens every page against the real database.
/// Any failure throws, so the process can exit non-zero.
/// </summary>
internal static class SelfTestRunner
{
    /// <summary>
    /// Removes the temporary folder this self-test created. It only ever
    /// deletes the directory the self-test made, and a leftover folder is
    /// harmless if the delete fails.
    /// </summary>
    public static void DeleteTemporaryDirectory(string? directory)
    {
        if (directory is null)
        {
            return;
        }

        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temp folder is harmless; the exit code is what matters.
        }
    }

    private const string SampleResourceName =
        "UAM.Desktop.SelfTest.training-document.json";

    private const string IconAssetUri =
        "avares://UAM.Desktop/Assets/avalonia-logo.ico";

    public static async Task RunAsync(
        DesktopComposition composition,
        UamApplicationOptions options,
        Action<string> log,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);

        Require(
            Directory.Exists(Path.GetDirectoryName(options.DatabasePath)),
            "The temporary data folder was not created.");

        VerifyAvaloniaAssets();
        log("self-test: Avalonia resources loaded");

        var sample = await ReadSampleAsync(cancellationToken);

        var first = await composition.ImportService.ImportContentAsync(
            sample,
            cancellationToken);

        Require(
            first.Outcome == ImportOutcome.Imported,
            $"The sample import was '{first.Outcome}', not Imported. {first.Detail}");
        Require(
            first.SavedCount > 0,
            "The sample import saved no observations.");
        Require(
            File.Exists(options.DatabasePath),
            "The database file was not created by the first import.");

        var imports = await composition.ImportService.GetImportsAsync(
            cancellationToken);

        Require(
            imports.Count == 1,
            $"Expected one import record, found {imports.Count}.");

        var duplicate = await composition.ImportService.ImportContentAsync(
            sample,
            cancellationToken);

        Require(
            duplicate.Outcome == ImportOutcome.Duplicate &&
            duplicate.SavedCount == 0,
            "Re-importing the same sample was not rejected as a duplicate.");
        log(
            $"self-test: database migrated and sample imported " +
            $"({first.SavedCount} observations, duplicate check ok)");

        var main = composition.Main;
        await main.InitializeAsync(cancellationToken);
        CheckPageState(main, PageKey.Dashboard);

        foreach (var item in NavigationCatalog.Items)
        {
            if (main.CurrentKey != item.Key)
            {
                var navigated = await main.NavigateAsync(item.Key, cancellationToken);
                Require(navigated, $"Navigation to {item.Title} was refused.");
            }

            CheckPageState(main, item.Key);
            VerifyView(main.CurrentPage!);
            log($"self-test: page {item.Key} ok");
        }

        var dashboard = (DashboardViewModel)main.GetPage(PageKey.Dashboard);
        Require(
            dashboard.HasData,
            "The Dashboard did not show the imported observations.");

        var history = (HistoryViewModel)main.GetPage(PageKey.History);
        Require(
            history.HasSessions,
            "The History page did not show the imported session.");

        var optimization = (OptimizationViewModel)main.GetPage(PageKey.Optimization);
        await optimization.GenerateAsync(cancellationToken);
        Require(
            !optimization.HasError,
            $"Generating a recommendation failed: {optimization.ErrorMessage}");
        Require(
            optimization.Recommendations.Count > 0,
            "Generating a recommendation left the list empty.");
        log("self-test: analysis and recommendation service ok");

        await main.NavigateAsync(PageKey.Dashboard, cancellationToken);
        CheckPageState(main, PageKey.Dashboard);
    }

    private static void CheckPageState(MainViewModel main, PageKey key)
    {
        Require(
            main.CurrentKey == key,
            $"Expected {key} to be the current page, found {main.CurrentKey}.");
        Require(
            !main.HasError,
            $"The shell reported an error on {key}: {main.ErrorMessage}");

        var page = main.CurrentPage;

        Require(page is not null, $"No page is loaded for {key}.");
        Require(
            page!.HasLoaded,
            $"The {page.Title} page did not finish loading.");
        Require(
            !page.HasError,
            $"The {page.Title} page reported an error: {page.ErrorMessage}");
    }

    private static void VerifyView(PageViewModelBase page)
    {
        var viewType = ViewLocator.ResolveView(page.GetType());

        Require(
            viewType is not null,
            $"No view exists for {page.GetType().Name}.");

        object? instance;

        try
        {
            instance = Activator.CreateInstance(viewType!);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"The view for {page.Title} could not be created: " +
                exception.Message,
                exception);
        }

        Require(
            instance is Control and not TextBlock,
            $"The view for {page.Title} did not load.");
    }

    private static void VerifyAvaloniaAssets()
    {
        using var icon = AssetLoader.Open(new Uri(IconAssetUri));

        Require(
            icon.Length > 0,
            "The packaged application icon resource is empty.");
    }

    private static async Task<string> ReadSampleAsync(
        CancellationToken cancellationToken)
    {
        await using var stream = typeof(SelfTestRunner).Assembly
            .GetManifestResourceStream(SampleResourceName);

        Require(
            stream is not null,
            $"The embedded self-test sample '{SampleResourceName}' is missing.");

        using var reader = new StreamReader(stream!);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
