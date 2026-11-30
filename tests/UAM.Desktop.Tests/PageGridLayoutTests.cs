using System.Globalization;
using System.Xml.Linq;

namespace UAM.Desktop.Tests;

/// <summary>
/// Avalonia's Grid does not create rows implicitly (unlike WPF): a child with
/// Grid.Row="1" in a Grid without RowDefinitions is placed in row 0 and drawn
/// on top of its neighbour. These pages stack label/value pairs, so every pair
/// must own a declared row and a distinct column.
/// </summary>
public sealed class PageGridLayoutTests
{
    [Theory]
    [InlineData("SettingsView.axaml", 2)]
    [InlineData("IntegrationsView.axaml", 2)]
    public void StackedGridsGiveEveryLabelAndValueItsOwnCell(string fileName, int expectedGrids)
    {
        var grids = StackedGrids(fileName);

        // Settings has the Identity and Local database cards; Integrations has
        // the study session panel and the Lab progress/trials/hit rate/session
        // table.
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

    private static int DeclaredRows(XElement grid)
    {
        return grid.Attribute("RowDefinitions") is { } definitions
            ? definitions.Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Length
            : 0;
    }

    /// <summary>
    /// The Grids that place a child below row 0, which is exactly the set that
    /// needs RowDefinitions.
    /// </summary>
    private static List<XElement> StackedGrids(string fileName)
    {
        var path = Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop",
            "Views",
            "Pages",
            fileName);

        var document = XDocument.Load(path);
        var ns = document.Root!.Name.Namespace;

        return document
            .Descendants(ns + "Grid")
            .Where(grid => grid.Elements().Any(child =>
                child.Attribute("Grid.Row") is { } row &&
                int.Parse(row.Value, CultureInfo.InvariantCulture) > 0))
            .ToList();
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
            "Could not find the repository root (UAM.slnx) above " + AppContext.BaseDirectory + ".");
    }
}
