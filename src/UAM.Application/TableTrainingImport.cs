using System.Globalization;
using System.Text;
using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Application;

/// <summary>
/// Thrown when a delimited table cannot be read as a training table (empty
/// file, no header row, too many rows or a value that is not a number).
/// </summary>
public sealed class TableImportException : InvalidOperationException
{
    public TableImportException(string message)
        : base(message)
    {
    }
}

/// <summary>The canonical fields a table column can be mapped to.</summary>
public enum TrainingTableField
{
    SessionId,
    GameId,
    ScenarioId,
    TimestampUtc,
    DirectionDegrees,
    SpeedPixelsPerSecond,
    SignedErrorRatio,
    AcquisitionTimeMs,
    Hit,
    MovementKind,
    ParticipantId,
    TrialIndex,
    BlockIndex
}

/// <summary>Describes one mappable canonical field.</summary>
public sealed record TrainingTableFieldInfo(
    TrainingTableField Field,
    string Label,
    bool Required,
    IReadOnlyList<string> Aliases);

/// <summary>
/// The canonical table schema: which fields a CSV or TSV file can supply and
/// the header names that are recognised during automatic mapping.
/// </summary>
public static class TrainingTableSchema
{
    public static IReadOnlyList<TrainingTableFieldInfo> Fields { get; } =
    [
        new(TrainingTableField.SessionId, "Session id", true,
            ["sessionid", "session", "sessions", "sessionkey"]),
        new(TrainingTableField.GameId, "Game id", true,
            ["gameid", "game", "gamename"]),
        new(TrainingTableField.ScenarioId, "Scenario id", true,
            ["scenarioid", "scenario", "scenarios", "scenarioname", "task", "taskname"]),
        new(TrainingTableField.TimestampUtc, "Timestamp (UTC)", false,
            ["timestamp", "timestamputc", "time", "datetime", "date", "playedat"]),
        new(TrainingTableField.DirectionDegrees, "Direction (degrees)", true,
            ["direction", "directiondegrees", "directiondeg", "angle"]),
        new(TrainingTableField.SpeedPixelsPerSecond, "Speed (px/s)", true,
            ["speed", "speedpixelspersecond", "speedpxs", "speedpx", "velocity"]),
        new(TrainingTableField.SignedErrorRatio, "Signed error ratio", true,
            ["signederrorratio", "errorratio", "signederror", "error"]),
        new(TrainingTableField.AcquisitionTimeMs, "Acquisition time (ms)", true,
            ["acquisitiontimems", "acquisitiontime", "acquisitionms", "acquisition",
             "timetohitms", "timems"]),
        new(TrainingTableField.Hit, "Hit", true,
            ["hit", "ishit", "hitflag", "success", "hitmiss"]),
        new(TrainingTableField.MovementKind, "Movement kind", false,
            ["movementkind", "kind", "movement", "movementtype", "type"]),
        new(TrainingTableField.ParticipantId, "Participant id", false,
            ["participantid", "participant", "subject", "subjectid"]),
        new(TrainingTableField.TrialIndex, "Trial index", false,
            ["trialindex", "trial", "trialnumber", "trialno"]),
        new(TrainingTableField.BlockIndex, "Block index", false,
            ["blockindex", "block", "blocknumber", "blockno"])
    ];

    public static IReadOnlyList<TrainingTableField> RequiredFields { get; } =
        Fields.Where(x => x.Required).Select(x => x.Field).ToList();

    public static TrainingTableFieldInfo Get(TrainingTableField field) =>
        Fields.First(x => x.Field == field);

    public static string LabelOf(TrainingTableField field) => Get(field).Label;
}

/// <summary>A parsed delimited table: header names plus data rows.</summary>
public sealed record CsvTable
{
    public required IReadOnlyList<string> Columns { get; init; }

    public required IReadOnlyList<IReadOnlyList<string>> Rows { get; init; }

    public char Delimiter { get; init; } = ',';

    public string DelimiterName => Delimiter switch
    {
        '\t' => "tab",
        ';' => "semicolon",
        _ => "comma"
    };
}

/// <summary>
/// Maps canonical fields to zero-based source column indexes. A null index
/// means the field is not mapped; optional fields stay unmapped unless the
/// user maps them or the header matches one of their aliases.
/// </summary>
public sealed class TableColumnMapping
{
    private readonly Dictionary<TrainingTableField, int?> _columns;

    public TableColumnMapping(IEnumerable<KeyValuePair<TrainingTableField, int?>>? columns = null)
    {
        _columns = new Dictionary<TrainingTableField, int?>();

        foreach (var field in TrainingTableSchema.Fields)
        {
            _columns[field.Field] = null;
        }

        if (columns is not null)
        {
            foreach (var pair in columns)
            {
                if (_columns.ContainsKey(pair.Key))
                {
                    _columns[pair.Key] = pair.Value;
                }
            }
        }
    }

    public int? this[TrainingTableField field] =>
        _columns.TryGetValue(field, out var column) ? column : null;

    public IReadOnlyDictionary<TrainingTableField, int?> Columns => _columns;

    public TableColumnMapping With(TrainingTableField field, int? columnIndex) =>
        new(_columns.Select(x => new KeyValuePair<TrainingTableField, int?>(
            x.Key,
            x.Key == field ? columnIndex : x.Value)));

    public IReadOnlyList<TrainingTableField> MissingRequiredFields() =>
        TrainingTableSchema.RequiredFields
            .Where(field => this[field] is null)
            .ToList();
}

/// <summary>One data row of a preview, with its mapped values or errors.</summary>
public sealed record TablePreviewRow
{
    public required int LineNumber { get; init; }

    public required string Summary { get; init; }

    public required IReadOnlyList<string> Errors { get; init; }

    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// The result of applying a column mapping to a whole table. Counts cover
/// every row; <see cref="Rows"/> holds only the first few rows for display.
/// </summary>
public sealed record TableImportPreview
{
    public required IReadOnlyList<TrainingTableField> MissingRequiredFields { get; init; }

    public required IReadOnlyList<TablePreviewRow> Rows { get; init; }

    public required int TotalRowCount { get; init; }

    public required int ValidRowCount { get; init; }

    public required int InvalidRowCount { get; init; }

    public bool CanImport =>
        MissingRequiredFields.Count == 0 && ValidRowCount > 0;

    public string SummaryText
    {
        get
        {
            if (MissingRequiredFields.Count > 0)
            {
                return "Map every required field: " +
                    string.Join(", ", MissingRequiredFields.Select(TrainingTableSchema.LabelOf)) +
                    ".";
            }

            if (TotalRowCount == 0)
            {
                return "The file has a header but no data rows.";
            }

            return $"{ValidRowCount} of {TotalRowCount} row(s) are valid" +
                (InvalidRowCount > 0
                    ? $"; {InvalidRowCount} row(s) will be skipped."
                    : ".");
        }
    }
}

/// <summary>Result of importing the rows of a mapped table.</summary>
public sealed record TableImportResult
{
    public required IReadOnlyList<TrainingDocument> Documents { get; init; }

    public int ImportedDocuments { get; init; }

    public int DuplicateDocuments { get; init; }

    public int RejectedDocuments { get; init; }

    public int SavedCount { get; init; }

    public int RejectedCount { get; init; }

    public int SkippedInvalidRows { get; init; }

    public required string Message { get; init; }
}

/// <summary>
/// Item 5: generic CSV/TSV import with explicit column mapping and a preview.
///
/// The parser knows nothing about any provider; it turns a delimited file plus
/// a mapping into provider-neutral canonical documents. Every document then
/// goes through the ordinary <see cref="IImportService"/> path, so validation,
/// provenance, authorization and duplicate detection are the same as for a
/// canonical JSON file. The source file is read only and never modified.
/// </summary>
public sealed class TableImportService
{
    public const int MaxRows = 250_000;

    public const int DefaultPreviewRowCount = 8;

    private readonly IImportService _imports;

    public TableImportService(IImportService importService)
    {
        _imports = importService ?? throw new ArgumentNullException(nameof(importService));
    }

    public static char DetectDelimiter(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var line = FirstNonEmptyLine(content);
        var best = ',';
        var bestCount = 0;

        foreach (var candidate in new[] { ',', '\t', ';' })
        {
            var count = 0;
            var inQuotes = false;

            foreach (var ch in line)
            {
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (ch == candidate && !inQuotes)
                {
                    count++;
                }
            }

            if (count > bestCount)
            {
                best = candidate;
                bestCount = count;
            }
        }

        return best;
    }

    public static CsvTable Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (content.Length > 0 && content[0] == '\uFEFF')
        {
            content = content[1..];
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new TableImportException("The table is empty.");
        }

        var delimiter = DetectDelimiter(content);
        var rawRows = SplitRows(content, delimiter);
        var headerIndex = rawRows.FindIndex(row => row.Any(cell => !string.IsNullOrWhiteSpace(cell)));

        if (headerIndex < 0)
        {
            throw new TableImportException("The table has no header row.");
        }

        var columns = BuildColumnNames(rawRows[headerIndex]);
        var rows = new List<IReadOnlyList<string>>();

        for (var index = headerIndex + 1; index < rawRows.Count; index++)
        {
            var row = rawRows[index];

            if (row.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            if (rows.Count >= MaxRows)
            {
                throw new TableImportException(
                    $"The table has more than {MaxRows:N0} rows. Split it before importing.");
            }

            rows.Add(row);
        }

        return new CsvTable
        {
            Columns = columns,
            Rows = rows,
            Delimiter = delimiter
        };
    }

    public static async Task<CsvTable> ReadFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var length = new FileInfo(filePath).Length;

        if (length > ImportService.MaxFileBytes)
        {
            throw new ImportLimitExceededException(
                $"The table is {length:N0} bytes, above the " +
                $"{ImportService.MaxFileBytes:N0}-byte limit. Nothing was stored.");
        }

        var content = await File.ReadAllTextAsync(filePath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Parse(content);
    }

    public static TableColumnMapping GuessMapping(IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);

        var normalized = columns.Select(NormalizeHeader).ToList();
        var mapping = new TableColumnMapping();
        var used = new HashSet<int>();

        foreach (var info in TrainingTableSchema.Fields)
        {
            for (var column = 0; column < normalized.Count; column++)
            {
                if (used.Contains(column))
                {
                    continue;
                }

                if (info.Aliases.Contains(normalized[column], StringComparer.Ordinal))
                {
                    mapping = mapping.With(info.Field, column);
                    used.Add(column);
                    break;
                }
            }
        }

        return mapping;
    }

    public static TableImportPreview Preview(
        CsvTable table,
        TableColumnMapping mapping,
        int previewRowCount = DefaultPreviewRowCount)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(mapping);

        if (previewRowCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(previewRowCount));
        }

        var missing = mapping.MissingRequiredFields();
        var previewRows = new List<TablePreviewRow>();
        var valid = 0;
        var invalid = 0;

        for (var index = 0; index < table.Rows.Count; index++)
        {
            var row = table.Rows[index];
            var observation = TryReadObservation(row, mapping, out var summary, out var errors);

            if (observation is not null)
            {
                valid++;
            }
            else
            {
                invalid++;
            }

            if (previewRows.Count < previewRowCount)
            {
                previewRows.Add(new TablePreviewRow
                {
                    LineNumber = index + 2,
                    Summary = summary,
                    Errors = errors
                });
            }
        }

        return new TableImportPreview
        {
            MissingRequiredFields = missing,
            Rows = previewRows,
            TotalRowCount = table.Rows.Count,
            ValidRowCount = valid,
            InvalidRowCount = invalid
        };
    }

    /// <summary>
    /// Converts every valid row into observations grouped by session id, one
    /// canonical document per session. Rows with errors are left out and
    /// counted, never guessed at.
    /// </summary>
    public static (IReadOnlyList<TrainingDocument> Documents, int ValidRows, int SkippedRows)
        BuildDocuments(CsvTable table, TableColumnMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(mapping);

        var missing = mapping.MissingRequiredFields();

        if (missing.Count > 0)
        {
            throw new TableImportException(
                "Map every required field before importing: " +
                string.Join(", ", missing.Select(TrainingTableSchema.LabelOf)) + ".");
        }

        var sessions = new Dictionary<string, List<TrainingObservation>>(StringComparer.Ordinal);
        var order = new List<string>();
        var valid = 0;
        var skipped = 0;

        foreach (var row in table.Rows)
        {
            var observation = TryReadObservation(row, mapping, out _, out _);

            if (observation is null)
            {
                skipped++;
                continue;
            }

            if (!sessions.TryGetValue(observation.SessionId, out var list))
            {
                list = [];
                sessions[observation.SessionId] = list;
                order.Add(observation.SessionId);
            }

            list.Add(observation);
            valid++;
        }

        var documents = order
            .Select(sessionId => new TrainingDocument
            {
                Provider = ProviderRegistry.CanonicalJson,
                CaptureMethod = "table-import",
                SourceSessionId = sessionId,
                Observations = sessions[sessionId]
            })
            .ToList();

        return (documents, valid, skipped);
    }

    public async Task<TableImportResult> ImportAsync(
        CsvTable table,
        TableColumnMapping mapping,
        CancellationToken cancellationToken = default)
    {
        var (documents, valid, skipped) = BuildDocuments(table, mapping);

        if (documents.Count == 0)
        {
            return new TableImportResult
            {
                Documents = documents,
                SkippedInvalidRows = skipped,
                Message = skipped > 0
                    ? $"No row passed validation, so nothing was imported; {skipped} row(s) were skipped."
                    : "The table has no data rows to import."
            };
        }

        var importedDocuments = 0;
        var duplicates = 0;
        var rejectedDocuments = 0;
        var saved = 0;
        var rejectedRows = 0;

        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Hash the serialized canonical document, so importing the same
            // mapped content again is detected as a duplicate exactly like a
            // re-imported JSON file.
            var json = TrainingDocumentJson.Serialize(document);
            var hash = TrainingDocumentJson.ComputeContentHash(json);

            var result = await _imports.ImportDocumentAsync(
                document,
                hash,
                cancellationToken);

            saved += result.SavedCount;
            rejectedRows += result.RejectedCount;

            switch (result.Outcome)
            {
                case ImportOutcome.Imported:
                    importedDocuments++;
                    break;
                case ImportOutcome.Duplicate:
                    duplicates++;
                    break;
                default:
                    rejectedDocuments++;
                    break;
            }
        }

        var parts = new List<string>
        {
            $"Imported {saved} observation(s) from {importedDocuments} session(s)"
        };

        if (duplicates > 0)
        {
            parts.Add($"{duplicates} session(s) were already imported");
        }

        if (rejectedDocuments > 0)
        {
            parts.Add($"{rejectedDocuments} session(s) were rejected");
        }

        if (rejectedRows > 0)
        {
            parts.Add($"{rejectedRows} stored row(s) were rejected by validation");
        }

        if (skipped > 0)
        {
            parts.Add($"{skipped} invalid row(s) were skipped");
        }

        return new TableImportResult
        {
            Documents = documents,
            ImportedDocuments = importedDocuments,
            DuplicateDocuments = duplicates,
            RejectedDocuments = rejectedDocuments,
            SavedCount = saved,
            RejectedCount = rejectedRows,
            SkippedInvalidRows = skipped,
            Message = string.Join("; ", parts) + "."
        };
    }

    private static TrainingObservation? TryReadObservation(
        IReadOnlyList<string> row,
        TableColumnMapping mapping,
        out string summary,
        out IReadOnlyList<string> errors)
    {
        var problems = new List<string>();

        var sessionId = Cell(row, mapping, TrainingTableField.SessionId);
        var gameId = Cell(row, mapping, TrainingTableField.GameId);
        var scenarioId = Cell(row, mapping, TrainingTableField.ScenarioId);
        var participantId = Cell(row, mapping, TrainingTableField.ParticipantId);

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            problems.Add("Session id is empty.");
        }

        if (string.IsNullOrWhiteSpace(gameId))
        {
            problems.Add("Game id is empty.");
        }

        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            problems.Add("Scenario id is empty.");
        }

        var timestamp = DateTime.UnixEpoch;

        if (mapping[TrainingTableField.TimestampUtc] is not null)
        {
            var text = Cell(row, mapping, TrainingTableField.TimestampUtc);

            if (!string.IsNullOrWhiteSpace(text) && !TryParseTimestamp(text, out timestamp))
            {
                problems.Add($"Timestamp '{text}' is not a date or ISO-8601 time.");
            }
        }

        var direction = ReadDouble(
            row, mapping, TrainingTableField.DirectionDegrees, problems);
        var speed = ReadDouble(
            row, mapping, TrainingTableField.SpeedPixelsPerSecond, problems);
        var error = ReadDouble(
            row, mapping, TrainingTableField.SignedErrorRatio, problems);
        var acquisition = ReadDouble(
            row, mapping, TrainingTableField.AcquisitionTimeMs, problems);

        if (speed is < 0)
        {
            problems.Add("Speed cannot be negative.");
        }

        if (acquisition is < 0)
        {
            problems.Add("Acquisition time cannot be negative.");
        }

        var hit = false;

        if (mapping[TrainingTableField.Hit] is not null)
        {
            var text = Cell(row, mapping, TrainingTableField.Hit);

            if (!TryParseHit(text, out hit))
            {
                problems.Add(
                    $"Hit '{text}' must be true/false, yes/no, 1/0 or hit/miss.");
            }
        }

        var kind = MovementKind.Flick;

        if (mapping[TrainingTableField.MovementKind] is not null)
        {
            var text = Cell(row, mapping, TrainingTableField.MovementKind);

            if (!string.IsNullOrWhiteSpace(text) && !TryParseMovementKind(text, out kind))
            {
                problems.Add(
                    $"Movement kind '{text}' must be flick, tracking or microcorrection.");
            }
        }

        var trial = ReadOptionalInt(row, mapping, TrainingTableField.TrialIndex, problems);
        var block = ReadOptionalInt(row, mapping, TrainingTableField.BlockIndex, problems);

        if (problems.Count > 0 ||
            direction is null || speed is null || error is null || acquisition is null)
        {
            summary = string.Join(" | ", row);
            errors = problems;
            return null;
        }

        summary = string.Join("  ",
            [
                $"session={sessionId}",
                $"game={gameId}",
                $"scenario={scenarioId}",
                $"dir={direction.Value.ToString("0.##", CultureInfo.InvariantCulture)}",
                $"speed={speed.Value.ToString("0.##", CultureInfo.InvariantCulture)}px/s",
                $"error={error.Value.ToString("0.###", CultureInfo.InvariantCulture)}",
                $"time={acquisition.Value.ToString("0.##", CultureInfo.InvariantCulture)}ms",
                $"hit={(hit ? "true" : "false")}",
                $"kind={kind}"
            ]);
        errors = [];

        return new TrainingObservation
        {
            SessionId = sessionId!.Trim(),
            GameId = gameId!.Trim(),
            ScenarioId = scenarioId!.Trim(),
            ParticipantId = string.IsNullOrWhiteSpace(participantId) ? null : participantId.Trim(),
            TimestampUtc = timestamp,
            DirectionDegrees = direction.Value,
            SpeedPixelsPerSecond = speed.Value,
            SignedErrorRatio = error.Value,
            AcquisitionTimeMs = acquisition.Value,
            Hit = hit,
            MovementKind = kind,
            TrialIndex = trial ?? 0,
            BlockIndex = block ?? 0
        };
    }

    private static string Cell(
        IReadOnlyList<string> row,
        TableColumnMapping mapping,
        TrainingTableField field)
    {
        var index = mapping[field];
        return index is { } column && column >= 0 && column < row.Count
            ? row[column].Trim()
            : string.Empty;
    }

    private static double? ReadDouble(
        IReadOnlyList<string> row,
        TableColumnMapping mapping,
        TrainingTableField field,
        List<string> problems)
    {
        if (mapping[field] is null)
        {
            return null;
        }

        var text = Cell(row, mapping, field);

        if (double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var value) &&
            double.IsFinite(value))
        {
            return value;
        }

        problems.Add(
            $"{TrainingTableSchema.LabelOf(field)} '{text}' is not a finite number " +
            "(use a dot as the decimal separator).");
        return null;
    }

    private static int? ReadOptionalInt(
        IReadOnlyList<string> row,
        TableColumnMapping mapping,
        TrainingTableField field,
        List<string> problems)
    {
        if (mapping[field] is null)
        {
            return null;
        }

        var text = Cell(row, mapping, field);

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) &&
            value >= 0)
        {
            return value;
        }

        problems.Add($"{TrainingTableSchema.LabelOf(field)} '{text}' is not a whole number.");
        return null;
    }

    private static bool TryParseTimestamp(string text, out DateTime timestamp)
    {
        if (DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            timestamp = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
            return true;
        }

        // Bare Unix timestamps are accepted as seconds or milliseconds.
        if (double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var number) &&
            double.IsFinite(number) &&
            number >= 0)
        {
            try
            {
                timestamp = number >= 100_000_000_000
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)number).UtcDateTime
                    : DateTimeOffset.FromUnixTimeSeconds((long)number).UtcDateTime;
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }

        timestamp = default;
        return false;
    }

    private static bool TryParseHit(string text, out bool hit)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "true":
            case "1":
            case "yes":
            case "y":
            case "hit":
                hit = true;
                return true;
            case "false":
            case "0":
            case "no":
            case "n":
            case "miss":
                hit = false;
                return true;
            default:
                hit = false;
                return false;
        }
    }

    private static bool TryParseMovementKind(string text, out MovementKind kind)
    {
        switch (NormalizeHeader(text))
        {
            case "flick":
            case "0":
                kind = MovementKind.Flick;
                return true;
            case "tracking":
            case "track":
            case "1":
                kind = MovementKind.Tracking;
                return true;
            case "microcorrection":
            case "micro":
            case "correction":
            case "2":
                kind = MovementKind.MicroCorrection;
                return true;
            default:
                kind = MovementKind.Flick;
                return false;
        }
    }

    private static string NormalizeHeader(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string FirstNonEmptyLine(string content)
    {
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');

            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                return trimmed;
            }
        }

        return string.Empty;
    }

    private static List<string> BuildColumnNames(IReadOnlyList<string> header)
    {
        var names = new List<string>(header.Count);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < header.Count; index++)
        {
            var name = header[index].Trim();

            if (name.Length == 0)
            {
                name = $"Column {index + 1}";
            }

            if (seen.TryGetValue(name, out var count))
            {
                seen[name] = count + 1;
                name = $"{name} ({count + 1})";
            }
            else
            {
                seen[name] = 1;
            }

            names.Add(name);
        }

        return names;
    }

    private static List<List<string>> SplitRows(string content, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldStarted = false;

        for (var index = 0; index < content.Length; index++)
        {
            var ch = content[index];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (index + 1 < content.Length && content[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }

                continue;
            }

            if (ch == '"' && !fieldStarted)
            {
                inQuotes = true;
                fieldStarted = true;
            }
            else if (ch == delimiter)
            {
                row.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
            }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && index + 1 < content.Length && content[index + 1] == '\n')
                {
                    index++;
                }

                row.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
                rows.Add(row);
                row = [];
            }
            else
            {
                field.Append(ch);
                fieldStarted = true;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
