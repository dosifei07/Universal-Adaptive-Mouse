using UAM.Core.Models;
using UAM.Core.Serialization;
using UAM.Desktop.Shared.Formatting;

namespace UAM.Desktop.ViewModels;

/// <summary>One readable export format, for the picker on Game Profiles.</summary>
public sealed record ProfileExportFormatOption(
    ProfileExportFormat Format,
    string Label);

/// <summary>One saved copy of an earlier approved profile.</summary>
public sealed class ProfileRevisionItemViewModel
{
    public ProfileRevisionItemViewModel(ProfileRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);

        Revision = revision;

        var gains = revision.Profile.DirectionalGains.Values
            .Concat(revision.Profile.SpeedGains.Values)
            .ToList();

        var changed = gains.Count(gain => Math.Abs(gain - 1.0) >= 0.0005);

        CreatedText = UamFormat.Date(revision.CreatedAtUtc);
        OriginText = revision.GainBasis == ApprovedGainBasis.Custom
            ? "Approved (Custom)"
            : "Approved (Recommended)";
        DetailText = $"{changed} of {gains.Count} gains differ from 1.000x";
    }

    public ProfileRevision Revision { get; }

    public string Id => Revision.Id;

    public string CreatedText { get; }

    public string OriginText { get; }

    public string DetailText { get; }

    public string Actor => Revision.Actor;

    public string Summary => $"{CreatedText} · {OriginText}";
}
