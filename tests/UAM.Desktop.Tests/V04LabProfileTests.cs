using System.Reflection;
using UAM.Application;
using UAM.Core.Models;
using UAM.Core.Serialization;

namespace UAM.Desktop.Tests;

/// <summary>
/// Protocol section 5 and 14.3: the experimental profile is Lab-scoped. It
/// records the study and the gain window, requires per-session participant
/// consent, and has no path into a GameProfile, an approved profile or an
/// exported recommendation.
/// </summary>
public sealed class V04LabProfileTests
{
    private static LabGainSet Gains() => new()
    {
        GlobalGain = 1.0,
        DirectionalGains = Enumerable.Range(0, 8)
            .ToDictionary(x => x, x => 1.0 + (x % 4) * 0.005),
        SpeedGains = Enum.GetValues<SpeedBand>()
            .ToDictionary(x => x, x => 1.0 - ((int)x + 1) * 0.005)
    };

    [Fact]
    public void CreateForSession_RecordsTheStudyAndTheGainWindow()
    {
        var gains = Gains();

        var profile = LabExperimentalProfile.CreateForSession(
            "session-1",
            "participant-1",
            gains,
            participantConsented: true,
            StudyIds.UamV04,
            gainWindowMilliseconds: 40);

        Assert.Equal(StudyIds.UamV04, profile.StudyId);
        Assert.Equal(40, profile.GainWindowMilliseconds);
        Assert.True(profile.ParticipantConsented);
        Assert.Equal(gains.ComputeHash(), profile.GainsHash);
    }

    [Fact]
    public void CreateForSession_RequiresExplicitConsentForThisSession()
    {
        Assert.Throws<InvalidOperationException>(() =>
            LabExperimentalProfile.CreateForSession(
                "session-1",
                "participant-1",
                Gains(),
                participantConsented: false,
                StudyIds.UamV04,
                gainWindowMilliseconds: 40));
    }

    [Fact]
    public void CreateForSession_RejectsAnotherStudy()
    {
        Assert.Throws<ArgumentException>(() =>
            LabExperimentalProfile.CreateForSession(
                "session-1",
                "participant-1",
                Gains(),
                participantConsented: true,
                "uam-v0.3",
                gainWindowMilliseconds: 40));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void CreateForSession_RejectsAnInvalidGainWindow(double window)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LabExperimentalProfile.CreateForSession(
                "session-1",
                "participant-1",
                Gains(),
                participantConsented: true,
                StudyIds.UamV04,
                gainWindowMilliseconds: window));
    }

    [Fact]
    public void LabProfile_IsNotAProfileAndHasNoConversionMember()
    {
        var type = typeof(LabExperimentalProfile);

        Assert.False(typeof(GameProfile).IsAssignableFrom(type));
        Assert.False(typeof(ApprovedProfile).IsAssignableFrom(type));

        var conversions = type
            .GetMethods(BindingFlags.Public | BindingFlags.Instance |
                        BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(x => typeof(GameProfile).IsAssignableFrom(x.ReturnType) ||
                        typeof(ApprovedProfile).IsAssignableFrom(x.ReturnType) ||
                        typeof(OptimizationRecommendation)
                            .IsAssignableFrom(x.ReturnType))
            .ToList();

        Assert.Empty(conversions);
    }

    [Fact]
    public void ApplicationAndExportApis_DoNotAcceptLabOnlyValues()
    {
        var labTypes = new[]
        {
            typeof(LabGainSet),
            typeof(LabExperimentalProfile)
        };

        var profileTypes = new[]
        {
            typeof(GameProfile),
            typeof(ApprovedProfile),
            typeof(OptimizationRecommendation),
            typeof(StoredRecommendation)
        };

        foreach (var assembly in new[]
                 {
                     typeof(LabExperimentalProfile).Assembly,
                     typeof(ProfileJson).Assembly
                 })
        {
            foreach (var type in assembly.GetExportedTypes())
            {
                foreach (var method in type.GetMethods(
                             BindingFlags.Public | BindingFlags.Instance |
                             BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (!profileTypes.Any(x =>
                            x.IsAssignableFrom(method.ReturnType)))
                    {
                        continue;
                    }

                    Assert.DoesNotContain(
                        method.GetParameters(),
                        parameter => labTypes.Contains(parameter.ParameterType));
                }
            }
        }
    }
}
