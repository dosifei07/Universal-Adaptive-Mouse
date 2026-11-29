using System.Globalization;
using UAM.Core.Models;

namespace UAM.Research;

public static class DispersionBucketKinds
{
    public const string Sector = "sector";

    public const string Speed = "speed";
}

/// <summary>
/// Dispersion for one directional or speed bucket: the mean, its variance and
/// its reliability across sessions. Section 8.1 and 8.2 need both pieces to
/// tell a stable bias apart from random error.
/// </summary>
public sealed record DispersionBucket
{
    public required string Kind { get; init; }

    public required string Label { get; init; }

    public int SampleCount { get; init; }

    public int SessionCount { get; init; }

    public double MeanErrorRatio { get; init; }

    public double Variance { get; init; }

    /// <summary>Cross-session reliability in [0, 1]; zero when unknown.</summary>
    public double CrossSessionReliability { get; init; }
}

public sealed record DispersionReport
{
    public required string PlayerId { get; init; }

    public required IReadOnlyList<DispersionBucket> Buckets { get; init; }

    public bool HasData => Buckets.Count > 0;
}

/// <summary>
/// Flattens a fitted <see cref="PlayerModel"/> into one dispersion row per
/// sector and speed band so the research analyses never report a mean without
/// its dispersion.
/// </summary>
public static class Dispersion
{
    public static DispersionReport Build(PlayerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var buckets = model.DirectionalEstimates
            .OrderBy(x => x.Sector)
            .Select(x => new DispersionBucket
            {
                Kind = DispersionBucketKinds.Sector,
                Label = x.Sector.ToString(CultureInfo.InvariantCulture),
                SampleCount = x.SampleCount,
                SessionCount = x.SessionCount,
                MeanErrorRatio = x.MeanErrorRatio,
                Variance = x.Variance,
                CrossSessionReliability = x.CrossSessionReliability
            })
            .Concat(model.SpeedEstimates
                .OrderBy(x => x.Band)
                .Select(x => new DispersionBucket
                {
                    Kind = DispersionBucketKinds.Speed,
                    Label = x.Band.ToString(),
                    SampleCount = x.SampleCount,
                    SessionCount = x.SessionCount,
                    MeanErrorRatio = x.MeanErrorRatio,
                    Variance = x.Variance,
                    CrossSessionReliability = x.CrossSessionReliability
                }))
            .ToList();

        return new DispersionReport
        {
            PlayerId = model.PlayerId,
            Buckets = buckets
        };
    }
}
