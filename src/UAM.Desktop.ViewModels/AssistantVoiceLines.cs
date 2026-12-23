using System.Reflection;
using System.Text.Json;

namespace UAM.Desktop.ViewModels;

/// <summary>
/// One fixed line in the pre-recorded voice bank. Its ID, kind, condition,
/// text and file name come from the embedded manifest, which is the single
/// source of truth shared by the selector, the tests and the offline recorder.
/// </summary>
public sealed record AssistantLine(
    string Id,
    AssistantMessageKind Kind,
    string Condition,
    string Text,
    string File);

/// <summary>
/// The embedded voice line manifest. Reading it needs no model and no network.
/// </summary>
public static class AssistantVoiceLines
{
    public const int BankVersion = 2;
    public const int Pitch = -4;
    public const int SampleRate = 48000;

    private const string ResourceName =
        "UAM.Desktop.ViewModels.Assistant.voice-lines.json";

    private static readonly IReadOnlyList<AssistantLine> Lines = Load();

    /// <summary>Every line in documented order.</summary>
    public static IReadOnlyList<AssistantLine> All => Lines;

    public static int Count => Lines.Count;

    public static AssistantLine? Find(string? id)
    {
        return string.IsNullOrWhiteSpace(id)
            ? null
            : Lines.FirstOrDefault(line =>
                string.Equals(line.Id, id.Trim(), StringComparison.Ordinal));
    }

    /// <summary>The lines of one kind and condition, in documented order.</summary>
    public static IReadOnlyList<AssistantLine> ForCondition(
        AssistantMessageKind kind,
        string condition)
    {
        return Lines
            .Where(line => line.Kind == kind &&
                string.Equals(line.Condition, condition, StringComparison.Ordinal))
            .ToList();
    }

    private static IReadOnlyList<AssistantLine> Load()
    {
        var assembly = typeof(AssistantVoiceLines).Assembly;

        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                "The embedded voice line manifest is missing from this build.");
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;

        if (!root.TryGetProperty("lines", out var linesElement) ||
            linesElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                "The voice line manifest has no lines array.");
        }

        var lines = new List<AssistantLine>();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in linesElement.EnumerateArray())
        {
            var id = ReadString(item, "id");
            var kindText = ReadString(item, "kind");
            var condition = ReadString(item, "condition");
            var text = ReadString(item, "text");
            var file = ReadString(item, "file");

            if (!Enum.TryParse<AssistantMessageKind>(kindText, ignoreCase: false, out var kind))
            {
                throw new InvalidOperationException(
                    $"The voice line '{id}' has an unknown kind '{kindText}'.");
            }

            if (!ids.Add(id))
            {
                throw new InvalidOperationException(
                    $"The voice line manifest repeats the id '{id}'.");
            }

            if (!string.Equals(file, id + ".wav", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The voice line '{id}' must use the file '{id}.wav'.");
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                throw new InvalidOperationException(
                    $"The voice line '{id}' has no text.");
            }

            lines.Add(new AssistantLine(id, kind, condition, text, file));
        }

        if (lines.Count == 0)
        {
            throw new InvalidOperationException(
                "The voice line manifest is empty.");
        }

        return lines;
    }

    private static string ReadString(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidOperationException(
                $"A voice line manifest entry has no '{name}'.");
        }

        return value.GetString()!.Trim();
    }
}
