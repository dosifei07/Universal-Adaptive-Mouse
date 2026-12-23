using System.Text;

namespace UAM.Desktop.Shared;

/// <summary>
/// Reads the licence and third-party notice texts embedded in the desktop
/// assembly. The single-file Windows build has no files beside the
/// executable, so Settings shows these embedded copies.
/// </summary>
public static class ThirdPartyNotices
{
    private static readonly (string Resource, string Title)[] Parts =
    {
        ("UAM.Desktop.Notices.LICENSE", "UAM licence (MIT)"),
        ("UAM.Desktop.Notices.THIRD-PARTY-NOTICES.md", "Third-party notices"),
        ("UAM.Desktop.Notices.Infinity-Gen-Icons-LICENSE", "Infinity-Gen-Icons licence (MIT)")
    };

    /// <summary>The combined notice text shown on the Settings page.</summary>
    public static string Text { get; } = Load();

    private static string Load()
    {
        var assembly = typeof(ThirdPartyNotices).Assembly;
        var builder = new StringBuilder();

        foreach (var (resource, title) in Parts)
        {
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException(
                    $"The embedded notice '{resource}' is missing.");
            using var reader = new StreamReader(stream);

            if (builder.Length > 0)
            {
                builder.AppendLine().AppendLine();
            }

            builder.AppendLine(title).AppendLine();
            builder.Append(reader.ReadToEnd().TrimEnd());
        }

        return builder.ToString();
    }
}
