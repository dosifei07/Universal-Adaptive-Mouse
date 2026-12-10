using System.Globalization;
using System.Text;
using System.Text.Json;
using UAM.Core.Models;

namespace UAM.Research;

/// <summary>One excluded session/attempt in the research export.</summary>
public sealed record SessionExclusionRow
{
    public string ParticipantId { get; init; } = string.Empty;

    public required string SessionId { get; init; }

    public StudyPhase Plan { get; init; }

    public required string Reason { get; init; }

    public int RowCount { get; init; }
}

/// <summary>
/// Lists excluded attempts without any trial data. The canonical documents and
/// block metrics still omit these rows; this file keeps the exclusion auditable
/// alongside the export.
/// </summary>
public static class SessionExclusionsCsv
{
    public const string FileName = "exclusions.csv";

    private static readonly string[] Headers =
    [
        "participantId",
        "sessionId",
        "plan",
        "reason",
        "rowCount"
    ];

    public static string Serialize(IEnumerable<SessionExclusionRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var builder = new StringBuilder();
        builder.Append(string.Join(',', Headers)).Append('\n');

        foreach (var row in rows)
        {
            builder.Append(string.Join(',',
            [
                Escape(row.ParticipantId),
                Escape(row.SessionId),
                JsonNamingPolicy.CamelCase.ConvertName(row.Plan.ToString()),
                Escape(row.Reason),
                row.RowCount.ToString(CultureInfo.InvariantCulture)
            ])).Append('\n');
        }

        return builder.ToString();
    }

    private static string Escape(string value)
    {
        return value.Contains(',') || value.Contains('"') ||
               value.Contains('\r') || value.Contains('\n')
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }
}
