using System.Globalization;
using System.Xml.Linq;

namespace UAM.Desktop.Tests;

/// <summary>
/// Avalonia's Grid does not create rows implicitly (unlike WPF): a child with
/// Grid.Row="1" in a Grid without RowDefinitions is placed in row 0 and drawn
/// on top of its neighbour. These pages stack label/value pairs and place
/// side-by-side cells, so every grid must declare the rows and columns its
/// children actually use. The structural check runs over every page so a new
/// grid cannot be added with a missing definition.
/// </summary>
public sealed class PageGridLayoutTests
{
    /// <summary>Every page the shell navigates to.</summary>
    public static TheoryData<string> Pages => new()
    {
        "DashboardView.axaml",
        "AnalysisView.axaml",
        "OptimizationView.axaml",
        "ProfilesView.axaml",
        "HistoryView.axaml",
        "IntegrationsView.axaml",
        "CrosshairView.axaml",
        "AssistantView.axaml",
        "InputView.axaml",
        "GameFeedbackView.axaml",
        "DataView.axaml",
        "SettingsView.axaml"
    };

    [Theory]
    [MemberData(nameof(Pages))]
    public void EveryGridDeclaresTheRowsAndColumnsItsChildrenUse(string fileName)
    {
        var grids = LoadGrids(fileName);

        Assert.NotEmpty(grids);

        foreach (var grid in grids)
        {
            var rowCount = DeclaredCount(grid, "RowDefinitions", "RowDefinition");
            var columnCount = DeclaredCount(grid, "ColumnDefinitions", "ColumnDefinition");

            foreach (var child in grid.Elements())
            {
                var row = Index(child, "Grid.Row");
                var column = Index(child, "Grid.Column");

                Assert.False(
                    row > 0 && rowCount <= row,
                    $"{fileName}: <{child.Name.LocalName}> uses Grid.Row=\"{row}\" " +
                    $"but the Grid declares {rowCount} row(s). Add the matching " +
                    "RowDefinitions; Avalonia does not create rows implicitly " +
                    "and the child would be drawn over row 0.");

                Assert.False(
                    column > 0 && columnCount <= column,
                    $"{fileName}: <{child.Name.LocalName}> uses " +
                    $"Grid.Column=\"{column}\" but the Grid declares " +
                    $"{columnCount} column(s). Add the matching " +
                    "ColumnDefinitions; Avalonia does not create columns " +
                    "implicitly and the child would be drawn over column 0.");

                Assert.False(
                    row > 0 && RowDefinitionsElement(grid) is null &&
                    grid.Attribute("RowDefinitions") is null,
                    $"{fileName}: <{child.Name.LocalName}> is placed below " +
                    "row 0 in a Grid with no RowDefinitions.");

                Assert.False(
                    column > 0 && ColumnDefinitionsElement(grid) is null &&
                    grid.Attribute("ColumnDefinitions") is null,
                    $"{fileName}: <{child.Name.LocalName}> is placed beside " +
                    "column 0 in a Grid with no ColumnDefinitions.");
            }
        }
    }

    [Theory]
    [InlineData("InputView.axaml", 1)]
    [InlineData("GameFeedbackView.axaml", 1)]
    [InlineData("DataView.axaml", 4)]
    [InlineData("SettingsView.axaml", 1)]
    [InlineData("IntegrationsView.axaml", 3)]
    public void StackedGridsGiveEveryLabelAndValueItsOwnCell(
        string fileName,
        int expectedGrids)
    {
        var grids = StackedGrids(fileName);

        // Settings keeps the Identity card. Input, Game Feedback and Data hold
        // the transformation, calibration and database cards that moved out
        // of Settings. Integrations has the cm/360 panel, the study session
        // panel and the Lab progress/trials/hit rate/session table.
        Assert.Equal(expectedGrids, grids.Count);

        foreach (var grid in grids)
        {
            var cells = grid.Elements().Select(Cell).ToList();

            Assert.All(
                grid.Elements(),
                child =>
                {
                    Assert.True(
                        child.Attribute("Grid.Column") is not null,
                        $"{fileName}: <{child.Name.LocalName}> in a stacked Grid needs an " +
                        "explicit Grid.Column.");
                    Assert.True(
                        child.Attribute("Grid.Row") is not null,
                        $"{fileName}: <{child.Name.LocalName}> in a stacked Grid needs an " +
                        "explicit Grid.Row.");
                });

            // One row per label/value pair, no shared cell.
            var rows = cells.GroupBy(x => x.Row).OrderBy(x => x.Key).ToList();

            Assert.Equal(DeclaredRows(grid), rows.Count);
            Assert.Equal(Enumerable.Range(0, rows.Count), rows.Select(x => x.Key));

            foreach (var row in rows)
            {
                Assert.Equal(2, row.Count());
                Assert.Equal(new[] { 0, 1 }, row.Select(x => x.Column).OrderBy(x => x).ToArray());
            }
        }
    }

    private static (int Row, int Column) Cell(XElement element)
    {
        return (
            int.Parse(element.Attribute("Grid.Row")!.Value, CultureInfo.InvariantCulture),
            int.Parse(element.Attribute("Grid.Column")!.Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Reads a child-grid index, defaulting to 0 when absent.</summary>
    private static int Index(XElement element, string attribute)
    {
        return element.Attribute(attribute) is { } value
            ? int.Parse(value.Value, CultureInfo.InvariantCulture)
            : 0;
    }

    private static int DeclaredRows(XElement grid)
    {
        return DeclaredCount(grid, "RowDefinitions", "RowDefinition");
    }

    /// <summary>
    /// Counts the definitions of one axis. Both the compact attribute form
    /// ("Auto,Auto") and the element form are accepted.
    /// </summary>
    private static int DeclaredCount(
        XElement grid,
        string attribute,
        string elementName)
    {
        if (grid.Attribute(attribute) is { } definitions)
        {
            return definitions.Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Length;
        }

        if (DefinitionsElement(grid, attribute) is { } container)
        {
            return container.Elements().Count(x => x.Name.LocalName == elementName);
        }

        return 0;
    }

    private static XElement? RowDefinitionsElement(XElement grid)
    {
        return DefinitionsElement(grid, "RowDefinitions");
    }

    private static XElement? ColumnDefinitionsElement(XElement grid)
    {
        return DefinitionsElement(grid, "ColumnDefinitions");
    }

    private static XElement? DefinitionsElement(XElement grid, string name)
    {
        var ns = grid.Name.Namespace;

        return grid.Element(ns + "Grid." + name);
    }

    private static List<XElement> LoadGrids(string fileName)
    {
        var document = LoadPage(fileName);
        var ns = document.Root!.Name.Namespace;

        return document.Descendants(ns + "Grid").ToList();
    }

    /// <summary>
    /// The Grids that place a child below row 0, which is exactly the set that
    /// needs RowDefinitions.
    /// </summary>
    private static List<XElement> StackedGrids(string fileName)
    {
        var document = LoadPage(fileName);
        var ns = document.Root!.Name.Namespace;

        return document
            .Descendants(ns + "Grid")
            .Where(grid => grid.Elements().Any(child =>
                child.Attribute("Grid.Row") is { } row &&
                int.Parse(row.Value, CultureInfo.InvariantCulture) > 0))
            .ToList();
    }

    private static XDocument LoadPage(string fileName)
    {
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Views",
            "Pages",
            fileName);

        return XDocument.Load(path);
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

        throw new InvalidOperationException(
            "Could not find the repository root (UAM.slnx) above " +
            AppContext.BaseDirectory + ".");
    }
}
