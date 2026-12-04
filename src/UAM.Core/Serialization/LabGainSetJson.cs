using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using UAM.Core.Models;

namespace UAM.Core.Serialization;

/// <summary>
/// Storage format for a <see cref="LabGainSet"/>. Gains are Lab-scoped and must
/// never be confused with a <see cref="GameProfile"/>; this format is only used
/// to persist the frozen gains attached to a session block.
/// </summary>
public static class LabGainSetJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static string Serialize(LabGainSet? gains)
    {
        if (gains is null)
        {
            throw new ArgumentNullException(nameof(gains));
        }

        var dto = new GainSetDto
        {
            GlobalGain = gains.GlobalGain,
            DirectionalGains = gains.DirectionalGains
                .OrderBy(x => x.Key)
                .ToDictionary(
                    x => x.Key.ToString(CultureInfo.InvariantCulture),
                    x => x.Value),
            SpeedGains = gains.SpeedGains
                .OrderBy(x => x.Key)
                .ToDictionary(x => x.Key.ToString(), x => x.Value)
        };

        return JsonSerializer.Serialize(dto, Options);
    }

    public static LabGainSet Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var dto = JsonSerializer.Deserialize<GainSetDto>(json, Options)
            ?? throw new JsonException("The gain set was empty.");

        return new LabGainSet
        {
            GlobalGain = dto.GlobalGain,
            DirectionalGains = dto.DirectionalGains.ToDictionary(
                x => int.Parse(x.Key, CultureInfo.InvariantCulture),
                x => x.Value),
            SpeedGains = dto.SpeedGains.ToDictionary(
                x => Enum.Parse<SpeedBand>(x.Key, ignoreCase: true),
                x => x.Value)
        };
    }

    public static LabGainSet? TryDeserialize(string? json)
    {
        return string.IsNullOrWhiteSpace(json) ? null : Deserialize(json);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        options.Converters.Add(
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));

        return options;
    }

    private sealed record GainSetDto
    {
        public double GlobalGain { get; init; } = 1.0;

        public Dictionary<string, double> DirectionalGains { get; init; } = [];

        public Dictionary<string, double> SpeedGains { get; init; } = [];
    }
}
