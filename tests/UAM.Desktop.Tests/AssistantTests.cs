using System.Diagnostics;
using System.Text.Json;
using UAM.Application;
using UAM.Core.Models;
using UAM.Desktop.ViewModels;
using UAM.GameFeedback;

namespace UAM.Desktop.Tests;

public sealed class AssistantTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(),
        "uam-assistant-tests",
        Guid.NewGuid().ToString("N"));

    public AssistantTests()
    {
        Directory.CreateDirectory(_folder);
    }

    // ---- Manifest ----

    [Fact]
    public void ManifestHasTheDocumentedCountsAndSafeFixedText()
    {
        var lines = AssistantVoiceLines.All;

        Assert.Equal(43, lines.Count);
        Assert.Equal(15, lines.Count(x => x.Kind == AssistantMessageKind.Tip));
        Assert.Equal(24, lines.Count(x => x.Kind == AssistantMessageKind.GameComment));
        Assert.Equal(4, lines.Count(x => x.Kind == AssistantMessageKind.Compliment));
        Assert.Equal(43, lines.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(43, lines.Select(x => x.File).Distinct(StringComparer.Ordinal).Count());

        var gameNames = new[]
        {
            "valorant", "cs2", "counter-strike", "aim-trainer", "aimlabs",
            "sober", "notepad", ".exe", "fortnite", "overwatch"
        };
        var forbiddenClaims = new[]
        {
            "enemy was hit", "aim improved", "gains helped", "you hit "
        };

        foreach (var line in lines)
        {
            Assert.False(string.IsNullOrWhiteSpace(line.Text), line.Id);
            Assert.Equal(line.Id + ".wav", line.File);
            Assert.DoesNotContain(line.Text, char.IsDigit);
            Assert.DoesNotContain("{", line.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("}", line.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("%", line.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("#", line.Text, StringComparison.Ordinal);

            var lower = line.Text.ToLowerInvariant();

            foreach (var name in gameNames)
            {
                Assert.DoesNotContain(name, lower, StringComparison.Ordinal);
            }

            foreach (var claim in forbiddenClaims)
            {
                Assert.DoesNotContain(claim, lower, StringComparison.Ordinal);
            }
        }

        var branchCounts = new Dictionary<string, int>
        {
            [AssistantMessages.BranchIncomplete] = 2,
            [AssistantMessages.BranchAutoFire] = 2,
            [AssistantMessages.BranchNoPulls] = 3,
            [AssistantMessages.BranchComparisonHigher] = 2,
            [AssistantMessages.BranchComparisonLower] = 2,
            [AssistantMessages.BranchComparisonSame] = 2,
            [AssistantMessages.BranchRate] = 3,
            [AssistantMessages.BranchRateHidden] = 3,
            [AssistantMessages.BranchTransformation] = 3,
            [AssistantMessages.BranchSessions] = 1,
            [AssistantMessages.BranchNoData] = 1
        };

        Assert.Equal(
            branchCounts.Keys.Order(StringComparer.Ordinal),
            AssistantVoiceLines.All
                .Where(line => line.Kind == AssistantMessageKind.GameComment)
                .Select(line => line.Condition)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));

        foreach (var (branch, count) in branchCounts)
        {
            Assert.Equal(
                count,
                AssistantVoiceLines
                    .ForCondition(AssistantMessageKind.GameComment, branch)
                    .Count);
        }
    }

    [Fact]
    public void ManifestMatchesTheReadableLineDocument()
    {
        var documentPath = Path.Combine(
            FindRepositoryRoot(),
            "docs",
            "assistant-voice-lines.md");

        Assert.True(File.Exists(documentPath), "Missing " + documentPath);

        var document = File.ReadAllText(documentPath);

        foreach (var line in AssistantVoiceLines.All)
        {
            Assert.Contains(line.Id, document, StringComparison.Ordinal);
            Assert.Contains(line.Text, document, StringComparison.Ordinal);
            Assert.Contains(line.File, document, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RecorderDryRunReadsTheSameManifestWithoutModels()
    {
        var python = FindPython();

        if (python is null)
        {
            // The dry run needs only a Python 3 interpreter; when the test host
            // has none, the C# manifest tests above still cover the source.
            return;
        }

        var script = Path.Combine(
            FindRepositoryRoot(),
            "scripts",
            "generate-assistant-voice-bank.py");
        var start = new ProcessStartInfo(python)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        start.ArgumentList.Add(script);
        start.ArgumentList.Add("--dry-run");
        start.ArgumentList.Add("--manifest");
        start.ArgumentList.Add(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "UAM.Desktop.ViewModels",
            "Assistant",
            "voice-lines.json"));

        using var process = Process.Start(start);
        Assert.NotNull(process);

        var output = process!.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();

        Assert.True(process.WaitForExit(15000), "Recorder dry run timed out.");
        Assert.True(
            process.ExitCode == 0,
            "Recorder dry run failed (" + process.ExitCode + "): " + error);

        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;

        Assert.Equal(2, root.GetProperty("bankVersion").GetInt32());
        Assert.Equal(-4, root.GetProperty("pitch").GetInt32());
        Assert.Equal(48000, root.GetProperty("sampleRate").GetInt32());
        Assert.Equal(AssistantVoiceLines.Count, root.GetProperty("lines").GetInt32());
        Assert.Equal(
            AssistantVoiceLines.All.Select(x => x.File),
            root.GetProperty("files").EnumerateArray().Select(x => x.GetString()));
    }

    // ---- Selection ----

    [Fact]
    public void TipsUseEveryEligibleLineInDocumentedOrderAndRotateDeterministically()
    {
        var empty = new AssistantContext();
        var firstStep = Enumerable.Range(0, 9)
            .Select(turn => AssistantMessages.SelectTip(empty, turn))
            .ToList();

        Assert.Equal(
            [
                "tip.general.01", "tip.general.02", "tip.general.03",
                "tip.general.04", "tip.general.05", "tip.general.06",
                "tip.general.07", "tip.general.08", "tip.first-step"
            ],
            firstStep.Select(x => x.Id));
        Assert.Equal(firstStep[0], AssistantMessages.SelectTip(empty, 0));
        Assert.Equal(firstStep[0], AssistantMessages.SelectTip(empty, 9));
        Assert.Equal(firstStep[5], AssistantMessages.SelectTip(empty, 5));
        Assert.DoesNotContain(firstStep, x => x.Id == "tip.sessions");

        var full = new AssistantContext
        {
            SessionCount = 3,
            ObservationCount = 250,
            PendingApprovalCount = 1,
            ActiveProfileGameId = "valorant",
            LatestFeedbackRun = FeedbackRun(),
            LatestTransformationRun = TransformationRun()
        };

        // Sessions and observations exist, so first-step does not apply.
        var tips = Enumerable.Range(0, 14)
            .Select(turn => AssistantMessages.SelectTip(full, turn))
            .ToList();

        Assert.Equal(14, tips.Select(x => x.Id).Distinct().Count());
        Assert.Equal(
            AssistantVoiceLines.All
                .Where(x => x.Kind == AssistantMessageKind.Tip &&
                    x.Id != "tip.first-step")
                .Select(x => x.Id),
            tips.Select(x => x.Id));
        Assert.Equal(tips[0], AssistantMessages.SelectTip(full, 0));
        Assert.Equal(tips[13], AssistantMessages.SelectTip(full, 13));
        Assert.Equal(tips[0], AssistantMessages.SelectTip(full, 14));

        foreach (var line in tips)
        {
            var manifest = AssistantVoiceLines.Find(line.Id);

            Assert.NotNull(manifest);
            Assert.Equal(manifest!.Text, line.Text);
            Assert.Equal(manifest.File, line.File);
            Assert.Equal(AssistantMessageKind.Tip, line.Kind);
        }
    }

    [Fact]
    public void EachTipConditionOnlyAppliesWhenItsStoredFactExists()
    {
        var map = new (AssistantContext Context, string ExpectedId)[]
        {
            (new AssistantContext { SessionCount = 1 }, "tip.sessions"),
            (new AssistantContext { ObservationCount = 4 }, "tip.observations"),
            (new AssistantContext { PendingApprovalCount = 1 }, "tip.recommendation"),
            (new AssistantContext { ActiveProfileGameId = "cs2" }, "tip.profile"),
            (new AssistantContext { LatestFeedbackRun = FeedbackRun() }, "tip.capture"),
            (new AssistantContext { LatestTransformationRun = TransformationRun() }, "tip.transformation")
        };

        foreach (var (context, expectedId) in map)
        {
            var ids = Enumerable.Range(0, 14)
                .Select(turn => AssistantMessages.SelectTip(context, turn).Id)
                .ToList();

            Assert.Contains(expectedId, ids);

            if (expectedId is "tip.sessions" or "tip.observations")
            {
                Assert.DoesNotContain("tip.first-step", ids);
            }

            foreach (var other in map.Where(x => x.ExpectedId != expectedId))
            {
                Assert.DoesNotContain(other.ExpectedId, ids);
            }
        }
    }

    [Fact]
    public void GameCommentsChooseOnlyTheFirstMatchingBranch()
    {
        var rate = FeedbackRun() with
        {
            TriggerPulls = 100,
            TriggerPullsWithHit = 60
        };
        var partial = FeedbackRun() with
        {
            TriggerPulls = 80,
            TriggerPullsWithHit = 40,
            QualityFlags = GameFeedbackQualityFlag.RunIncomplete,
            IsPartial = true
        };
        var noPulls = FeedbackRun() with { TriggerPulls = 0, TriggerPullsWithHit = 0 };
        var hidden = FeedbackRun() with { ValidationTriggerPullsSnapshot = 10 };
        var autoFire = FeedbackRun() with
        {
            TriggerPulls = 100,
            TriggerPullsWithHit = 50,
            Status = GameFeedbackRunStatus.AutomaticFireUnsupported,
            QualityFlags = GameFeedbackQualityFlag.AutomaticFireUnsupported
        };
        var autoFireFlag = autoFire with { Status = GameFeedbackRunStatus.Completed };
        var interrupted = FeedbackRun() with
        {
            TriggerPulls = 100,
            TriggerPullsWithHit = 50,
            Status = GameFeedbackRunStatus.Interrupted
        };

        Assert.True(rate.CanShowInferredRate);
        Assert.False(partial.CanShowInferredRate);
        Assert.False(hidden.CanShowInferredRate);

        var branchRate = new AssistantContext { LatestFeedbackRun = rate };
        var branchIncomplete = new AssistantContext { LatestFeedbackRun = partial };
        var branchNoPulls = new AssistantContext { LatestFeedbackRun = noPulls };
        var branchHidden = new AssistantContext { LatestFeedbackRun = hidden };
        var branchAutoFire = new AssistantContext { LatestFeedbackRun = autoFire };
        var branchTransformation = new AssistantContext
        {
            LatestTransformationRun = TransformationRun(),
            SessionCount = 4
        };
        var branchSessions = new AssistantContext { SessionCount = 2 };
        var branchNoData = new AssistantContext();

        Assert.Equal(AssistantMessages.BranchRate, AssistantMessages.GameCommentBranch(branchRate));
        Assert.Equal(AssistantMessages.BranchIncomplete, AssistantMessages.GameCommentBranch(branchIncomplete));
        Assert.Equal(AssistantMessages.BranchNoPulls, AssistantMessages.GameCommentBranch(branchNoPulls));
        Assert.Equal(AssistantMessages.BranchRateHidden, AssistantMessages.GameCommentBranch(branchHidden));
        Assert.Equal(AssistantMessages.BranchAutoFire, AssistantMessages.GameCommentBranch(branchAutoFire));
        Assert.Equal(
            AssistantMessages.BranchAutoFire,
            AssistantMessages.GameCommentBranch(new AssistantContext { LatestFeedbackRun = autoFireFlag }));
        Assert.Equal(
            AssistantMessages.BranchIncomplete,
            AssistantMessages.GameCommentBranch(new AssistantContext { LatestFeedbackRun = interrupted }));

        // An incomplete capture is never treated as "no pulls" and never
        // compared, even when it recorded pulls and an earlier run exists.
        Assert.Equal(
            AssistantMessages.BranchIncomplete,
            AssistantMessages.GameCommentBranch(new AssistantContext
            {
                LatestFeedbackRun = partial with { TriggerPulls = 0, TriggerPullsWithHit = 0 },
                EarlierFeedbackRuns = [FeedbackRun() with { Id = "gfr_prev", TriggerPulls = 100, TriggerPullsWithHit = 10 }]
            }));

        // Unsupported automatic fire is reported before "no pulls" and never
        // gets a comparison.
        Assert.Equal(
            AssistantMessages.BranchAutoFire,
            AssistantMessages.GameCommentBranch(new AssistantContext
            {
                LatestFeedbackRun = autoFire with { TriggerPulls = 0, TriggerPullsWithHit = 0 }
            }));

        foreach (var failed in new[]
        {
            GameFeedbackRunStatus.AudioUnavailable,
            GameFeedbackRunStatus.ProfileInvalid,
            GameFeedbackRunStatus.CaptureFailed,
            GameFeedbackRunStatus.Truncated,
            GameFeedbackRunStatus.Interrupted
        })
        {
            Assert.Equal(
                AssistantMessages.BranchIncomplete,
                AssistantMessages.GameCommentBranch(new AssistantContext
                {
                    LatestFeedbackRun = rate with { Status = failed }
                }));
        }

        Assert.Equal(
            AssistantMessages.BranchIncomplete,
            AssistantMessages.GameCommentBranch(new AssistantContext
            {
                LatestFeedbackRun = rate with { IsPartial = true }
            }));

        Assert.Equal(AssistantMessages.BranchTransformation, AssistantMessages.GameCommentBranch(branchTransformation));
        Assert.Equal(AssistantMessages.BranchSessions, AssistantMessages.GameCommentBranch(branchSessions));
        Assert.Equal(AssistantMessages.BranchNoData, AssistantMessages.GameCommentBranch(branchNoData));

        // The sessions and no-data branches need both stores readable. A
        // failed ordinary read with a readable empty feedback store cannot
        // claim there is no run.
        var transformationUnreadable = branchNoData with
        {
            SessionCount = 2,
            TransformationRunsAvailable = false
        };

        Assert.False(AssistantMessages.HasGameComment(transformationUnreadable));
        Assert.Throws<InvalidOperationException>(
            () => AssistantMessages.GameCommentBranch(transformationUnreadable));

        var feedbackUnreadable = branchNoData with { FeedbackRunsAvailable = false };

        Assert.False(AssistantMessages.HasGameComment(feedbackUnreadable));
        Assert.Throws<InvalidOperationException>(
            () => AssistantMessages.GameCommentBranch(feedbackUnreadable));

        // A known run in either readable store still permits its branch.
        var knownTransformation = branchTransformation with { FeedbackRunsAvailable = false };

        Assert.True(AssistantMessages.HasGameComment(knownTransformation));
        Assert.Equal(
            AssistantMessages.BranchTransformation,
            AssistantMessages.GameCommentBranch(knownTransformation));
        Assert.True(AssistantMessages.HasGameComment(branchRate with
        {
            TransformationRunsAvailable = false
        }));

        // A feedback run wins over a transformation run.
        Assert.Equal(
            AssistantMessages.BranchRate,
            AssistantMessages.GameCommentBranch(branchRate with
            {
                LatestTransformationRun = TransformationRun()
            }));

        var rateLines = AssertRotation(branchRate, 3, "comment.capture-rate.");
        Assert.All(rateLines, line =>
        {
            Assert.Contains("inferred proxy from audio and click timing", line.Text, StringComparison.Ordinal);
            Assert.Contains("not game telemetry", line.Text, StringComparison.Ordinal);
            Assert.Contains("cannot compare it with an earlier capture yet", line.Text, StringComparison.Ordinal);
        });

        var hiddenLines = AssertRotation(branchHidden, 3, "comment.capture-pulls.");
        Assert.All(hiddenLines, line =>
        {
            Assert.Contains("inferred signal, not game telemetry", line.Text, StringComparison.Ordinal);
            Assert.Contains("did not pass every check", line.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("share of trigger pulls", line.Text, StringComparison.Ordinal);
        });

        var incompleteLines = AssertRotation(branchIncomplete, 2, "comment.capture-incomplete.");
        Assert.All(incompleteLines, line =>
        {
            Assert.DoesNotContain("trigger pulls", line.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hitmarker", line.Text, StringComparison.OrdinalIgnoreCase);
        });

        var autoFireLines = AssertRotation(branchAutoFire, 2, "comment.capture-auto-fire.");
        Assert.All(autoFireLines, line =>
        {
            Assert.Contains("inferred signal, not game telemetry", line.Text, StringComparison.Ordinal);
            Assert.Contains("fire", line.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("share of trigger pulls", line.Text, StringComparison.Ordinal);
        });

        AssertRotation(branchNoPulls, 3, "comment.capture-no-pulls.");
        AssertRotation(branchTransformation, 3, "comment.transformation.");

        foreach (var line in AssistantVoiceLines.All.Where(line =>
            line.Kind == AssistantMessageKind.GameComment))
        {
            var lower = line.Text.ToLowerInvariant();

            Assert.DoesNotContain("enemy was hit", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("aim improved", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("gains helped", lower, StringComparison.Ordinal);
            Assert.DoesNotContain("you hit ", lower, StringComparison.Ordinal);
        }

        Assert.Equal("comment.no-capture", AssistantMessages.SelectGameComment(branchSessions, 0).Id);
        Assert.Equal("comment.no-capture", AssistantMessages.SelectGameComment(branchSessions, 5).Id);
        Assert.Equal("comment.no-data", AssistantMessages.SelectGameComment(branchNoData, 0).Id);
        Assert.Equal("comment.no-data", AssistantMessages.SelectGameComment(branchNoData, 5).Id);
    }

    [Fact]
    public void ComparisonsRequireLikeForLikeValidatedCaptures()
    {
        var previous = FeedbackRun() with
        {
            Id = "gfr_previous",
            EndedAtUtc = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc),
            TriggerPulls = 100,
            TriggerPullsWithHit = 50
        };
        var latest = FeedbackRun() with
        {
            Id = "gfr_latest",
            EndedAtUtc = new DateTime(2026, 12, 20, 11, 0, 0, DateTimeKind.Utc),
            TriggerPulls = 100,
            TriggerPullsWithHit = 60
        };

        Assert.True(previous.CanShowInferredRate);
        Assert.True(latest.CanShowInferredRate);

        string Branch(
            GameFeedbackRunSummary current,
            params GameFeedbackRunSummary[] earlier)
        {
            return AssistantMessages.GameCommentBranch(new AssistantContext
            {
                LatestFeedbackRun = current,
                EarlierFeedbackRuns = earlier
            });
        }

        Assert.Equal(AssistantMessages.BranchComparisonHigher, Branch(latest, previous));
        Assert.Equal(
            AssistantMessages.BranchComparisonLower,
            Branch(latest with { TriggerPullsWithHit = 40 }, previous));
        Assert.Equal(
            AssistantMessages.BranchComparisonSame,
            Branch(latest with { TriggerPulls = 200, TriggerPullsWithHit = 100 }, previous));

        // Game id matching ignores case.
        Assert.Equal(
            AssistantMessages.BranchComparisonHigher,
            Branch(
                latest with { GameId = "Aim-Trainer" },
                previous with { GameId = "aim-trainer" }));

        // Different game, profile id, profile version or audio source is not comparable.
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { GameId = "other-game" }));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { ProfileId = "gfp_other" }));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { ProfileVersion = 2 }));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(
                latest with { AudioSourceKind = GameFeedbackAudioSourceKind.PerProcess },
                previous));

        // Both runs must be able to show an inferred rate and be complete.
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { ValidationTriggerPullsSnapshot = 10 }));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { IsPartial = true }));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { Status = GameFeedbackRunStatus.CaptureFailed }));
        Assert.Equal(
            AssistantMessages.BranchRateHidden,
            Branch(latest with { ValidationPrecisionSnapshot = 0.5 }, previous));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { ValidationPrecisionSnapshot = 0.5 }));

        // Each run needs at least 50 recorded trigger pulls for a comparison.
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest with { TriggerPulls = 49, TriggerPullsWithHit = 30 }, previous));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { TriggerPulls = 49, TriggerPullsWithHit = 25 }));

        // A run ending after the latest one, or the same run, is not earlier.
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { EndedAtUtc = latest.EndedAtUtc.AddMinutes(1) }));
        Assert.Equal(
            AssistantMessages.BranchRate,
            Branch(latest, previous with { Id = latest.Id }));

        // The most recent comparable earlier run is used, skipping other games
        // in between; unordered input still picks it by end time.
        var olderComparable = previous with
        {
            Id = "gfr_older",
            EndedAtUtc = latest.EndedAtUtc.AddDays(-2),
            TriggerPullsWithHit = 50
        };
        var recentOtherGame = previous with
        {
            Id = "gfr_other_game",
            GameId = "other-game",
            EndedAtUtc = latest.EndedAtUtc.AddHours(-1),
            TriggerPullsWithHit = 90
        };
        var recentComparable = previous with
        {
            Id = "gfr_recent",
            EndedAtUtc = latest.EndedAtUtc.AddMinutes(-5),
            TriggerPullsWithHit = 80
        };

        Assert.Equal(
            AssistantMessages.BranchComparisonLower,
            Branch(latest, olderComparable, recentOtherGame, recentComparable));
        Assert.Equal(
            AssistantMessages.BranchComparisonHigher,
            Branch(latest, recentOtherGame, olderComparable));

        // Rotation and honesty labels for the three comparison pools.
        foreach (var (context, prefix) in new[]
        {
            (
                new AssistantContext
                {
                    LatestFeedbackRun = latest,
                    EarlierFeedbackRuns = [previous]
                },
                "comment.comparison-higher."
            ),
            (
                new AssistantContext
                {
                    LatestFeedbackRun = latest with { TriggerPullsWithHit = 40 },
                    EarlierFeedbackRuns = [previous]
                },
                "comment.comparison-lower."
            ),
            (
                new AssistantContext
                {
                    LatestFeedbackRun = latest with { TriggerPullsWithHit = 50 },
                    EarlierFeedbackRuns = [previous]
                },
                "comment.comparison-same."
            )
        })
        {
            var lines = AssertRotation(context, 2, prefix);

            Assert.All(lines, line =>
            {
                var lower = line.Text.ToLowerInvariant();

                Assert.Contains("inferred proxy from audio and click timing", lower, StringComparison.Ordinal);
                Assert.Contains("not game telemetry", lower, StringComparison.Ordinal);
                Assert.Contains("gain setting helped", lower, StringComparison.Ordinal);
                Assert.True(
                    lower.Contains("not evidence that", StringComparison.Ordinal) ||
                    lower.Contains("not proof that", StringComparison.Ordinal) ||
                    lower.Contains("does not prove that", StringComparison.Ordinal),
                    line.Text);
                Assert.DoesNotContain("gains helped", lower, StringComparison.Ordinal);
                Assert.DoesNotContain("aim improved", lower, StringComparison.Ordinal);
                Assert.DoesNotContain("enemy was hit", lower, StringComparison.Ordinal);
                Assert.DoesNotContain("you hit ", lower, StringComparison.Ordinal);
            });
        }
    }

    [Fact]
    public void ComplimentsUseOnlyEligibleLinesAndFirstStepOnlyWhenNothingElseApplies()
    {
        var empty = new AssistantContext();

        Assert.Equal("compliment.first-step", AssistantMessages.SelectCompliment(empty, 0).Id);
        Assert.Equal("compliment.first-step", AssistantMessages.SelectCompliment(empty, 7).Id);

        var sessionsOnly = new AssistantContext
        {
            SessionCount = 2,
            ObservationCount = 5
        };
        Assert.Equal("compliment.sessions", AssistantMessages.SelectCompliment(sessionsOnly, 0).Id);

        // Sessions without observations must not claim observations.
        var sessionsWithoutObservations = new AssistantContext { SessionCount = 2 };
        Assert.Equal(
            "compliment.first-step",
            AssistantMessages.SelectCompliment(sessionsWithoutObservations, 0).Id);

        var gamesOnly = new AssistantContext { GameCount = 2 };
        Assert.Equal("compliment.games", AssistantMessages.SelectCompliment(gamesOnly, 0).Id);
        Assert.Equal("compliment.games", AssistantMessages.SelectCompliment(gamesOnly, 3).Id);

        var profileOnly = new AssistantContext { ActiveProfileGameId = "cs2" };
        Assert.Equal("compliment.profile", AssistantMessages.SelectCompliment(profileOnly, 0).Id);

        var full = new AssistantContext
        {
            SessionCount = 2,
            ObservationCount = 10,
            GameCount = 1,
            ActiveProfileGameId = "cs2"
        };

        var lines = Enumerable.Range(0, 6)
            .Select(turn => AssistantMessages.SelectCompliment(full, turn))
            .ToList();

        Assert.Equal(
            [
                "compliment.sessions", "compliment.games", "compliment.profile",
                "compliment.sessions", "compliment.games", "compliment.profile"
            ],
            lines.Select(x => x.Id));
        Assert.DoesNotContain(lines, x => x.Id == "compliment.first-step");
        Assert.Equal(lines[0], AssistantMessages.SelectCompliment(full, 0));

        foreach (var line in lines)
        {
            Assert.Equal(AssistantVoiceLines.Find(line.Id)!.Text, line.Text);
        }
    }

    // ---- View model ----

    [Fact]
    public void PreferencesStartOffWithNoVoiceFolderAndReload()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        var store = AssistantPreferences.ForDatabase(databasePath);

        Assert.False(store.Enabled);
        Assert.Empty(AssistantPreferences.DefaultVoiceFolder);
        Assert.Empty(store.VoiceFolder);

        store.Save(true, "/tmp/my-voice");

        var reloaded = AssistantPreferences.ForDatabase(databasePath);

        Assert.True(reloaded.Enabled);
        Assert.Equal("/tmp/my-voice", reloaded.VoiceFolder);
    }

    [Fact]
    public void BrokenPreferencesFileLeavesTheAssistantOff()
    {
        var databasePath = Path.Combine(_folder, "uam.db");
        File.WriteAllText(
            Path.Combine(_folder, AssistantPreferences.FileName),
            "not json");

        var preferences = AssistantPreferences.ForDatabase(databasePath);

        Assert.False(preferences.Enabled);
        Assert.Equal(string.Empty, preferences.VoiceFolder);
    }

    [Fact]
    public async Task ViewModelNeedsTheSwitchThenPlaysByLineIdAndSavesSettings()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice();
        var viewModel = new AssistantViewModel(preferences, voice);

        Assert.False(viewModel.IsEnabled);
        Assert.False(viewModel.CanSpeak);

        await viewModel.ReadTipAsync();

        Assert.Empty(voice.PlayedLineIds);
        Assert.True(viewModel.HasAssistantError);

        viewModel.IsEnabled = true;

        Assert.True(preferences.Enabled);

        await viewModel.ReadTipAsync();

        var firstId = Assert.Single(voice.PlayedLineIds);
        var firstLine = AssistantVoiceLines.Find(firstId);

        Assert.NotNull(firstLine);
        Assert.False(viewModel.HasAssistantError);
        Assert.True(viewModel.HasCurrentMessage);
        Assert.Equal(firstLine!.Text, viewModel.CurrentMessage);
        Assert.True(viewModel.HasRecentMessages);
        Assert.Equal(firstLine.Text, viewModel.RecentMessages[0].Text);
        Assert.Equal("Tip", viewModel.RecentMessages[0].KindLabel);
        Assert.Equal(string.Empty, voice.LastFolder);

        await viewModel.CommentOnGameAsync();
        await viewModel.ComplimentAsync();

        Assert.Equal(3, voice.PlayedLineIds.Count);
        Assert.StartsWith("comment.no-data", voice.PlayedLineIds[1], StringComparison.Ordinal);
        Assert.Equal("compliment.first-step", voice.PlayedLineIds[2]);

        viewModel.VoiceFolder = "/tmp/other-voice";

        Assert.Equal("/tmp/other-voice", viewModel.VoiceFolder);
        Assert.Equal(string.Empty, preferences.VoiceFolder);

        viewModel.SavePreferences();

        Assert.Equal("/tmp/other-voice", preferences.VoiceFolder);

        // The list keeps only the five newest lines, and tips rotate through
        // the eligible pool in documented order.
        for (var index = 0; index < 4; index++)
        {
            await viewModel.ReadTipAsync();
        }

        Assert.Equal(5, viewModel.RecentMessages.Count);
        Assert.Equal("Tip", viewModel.RecentMessages[0].KindLabel);
        Assert.Equal(
            [
                "tip.general.01", "tip.general.02", "tip.general.03",
                "tip.general.04", "tip.general.05"
            ],
            voice.PlayedLineIds.Where(x => x.StartsWith("tip.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ViewModelShowsMissingBankMessageAndDoesNotPlay()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice
        {
            Status = new AssistantVoiceStatus(
                false,
                "Voice bank incomplete — missing tip.general.01",
                "Record the bank again.")
        };
        var viewModel = new AssistantViewModel(preferences, voice)
        {
            IsEnabled = true
        };

        await viewModel.ReadTipAsync();

        Assert.Empty(voice.PlayedLineIds);
        Assert.False(viewModel.IsVoiceReady);
        Assert.Contains(
            "Voice bank incomplete — missing tip.general.01",
            viewModel.AssistantError,
            StringComparison.Ordinal);
        Assert.True(viewModel.HasCurrentMessage);
        Assert.Equal(
            AssistantVoiceLines.Find("tip.general.01")!.Text,
            viewModel.CurrentMessage);

        voice.Status = new AssistantVoiceStatus(
            true,
            "Voice bank ready: 43 of 43 lines.",
            "Ready.");
        voice.Result = new AssistantVoiceResult(false, "Voice playback failed: test");

        await viewModel.ReadTipAsync();

        Assert.True(viewModel.IsVoiceReady);
        Assert.Equal(
            "Voice bank ready: 43 of 43 lines.",
            viewModel.VoiceStatusText);
        Assert.Contains(
            "Voice playback failed: test",
            viewModel.AssistantError,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModelLoadsLatestRecordsAndStopsSpeaking()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice();
        var feedback = new FakeFeedbackService([FeedbackRun()]);
        var summaries = new FakeRunSummaryService([TransformationRun()]);
        var dashboard = new FakeDashboardService(new DashboardSummary
        {
            SessionCount = 4,
            ObservationCount = 400,
            GameCount = 2,
            PendingApprovalCount = 1,
            ActiveProfile = new ApprovedProfile
            {
                Id = "ap_test",
                GameId = "valorant",
                RecommendationId = "rec_test",
                Profile = new GameProfile
                {
                    GameId = "valorant",
                    DirectionalGains = new Dictionary<int, double>(),
                    SpeedGains = new Dictionary<SpeedBand, double>()
                },
                ApprovedAtUtc = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc)
            },
            DirectionalEstimates = [],
            SpeedEstimates = []
        });
        var viewModel = new AssistantViewModel(
            preferences,
            voice,
            dashboard,
            feedback,
            summaries)
        {
            IsEnabled = true
        };

        await viewModel.RefreshAsync();
        await viewModel.CommentOnGameAsync();

        var comment = AssistantVoiceLines.Find(Assert.Single(voice.PlayedLineIds));

        Assert.NotNull(comment);
        Assert.StartsWith("comment.capture-rate.", comment!.Id, StringComparison.Ordinal);
        Assert.Equal(comment.Text, viewModel.CurrentMessage);
        Assert.Contains("inferred", comment.Text, StringComparison.OrdinalIgnoreCase);

        viewModel.StopSpeaking();

        Assert.Equal(1, voice.StopCount);
        Assert.False(viewModel.IsSpeaking);
        Assert.Equal("Stopped speaking.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ViewModelComparesLatestCaptureWithEarlierComparableRun()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice();
        var earlier = FeedbackRun() with
        {
            Id = "gfr_earlier",
            StartedAtUtc = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 20, 9, 10, 0, DateTimeKind.Utc),
            TriggerPulls = 100,
            TriggerPullsWithHit = 40
        };
        var latest = FeedbackRun() with
        {
            Id = "gfr_latest",
            StartedAtUtc = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 20, 10, 10, 0, DateTimeKind.Utc),
            TriggerPulls = 100,
            TriggerPullsWithHit = 60
        };
        var viewModel = new AssistantViewModel(
            preferences,
            voice,
            gameFeedback: new FakeFeedbackService([earlier, latest]))
        {
            IsEnabled = true
        };

        await viewModel.RefreshAsync();
        await viewModel.CommentOnGameAsync();

        var comment = AssistantVoiceLines.Find(Assert.Single(voice.PlayedLineIds));

        Assert.NotNull(comment);
        Assert.StartsWith("comment.comparison-higher.", comment!.Id, StringComparison.Ordinal);
        Assert.Equal(comment.Text, viewModel.CurrentMessage);
        Assert.Contains("inferred", comment.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not evidence that any gain setting helped", comment.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewModelWithholdsGameCommentWhenAStoredReadFails()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice();
        var viewModel = new AssistantViewModel(
            preferences,
            voice,
            gameFeedback: new FakeFeedbackService([], failReads: true),
            runSummaries: new FakeRunSummaryService([]))
        {
            IsEnabled = true
        };

        await viewModel.RefreshAsync();
        await viewModel.CommentOnGameAsync();

        Assert.Empty(voice.PlayedLineIds);
        Assert.True(viewModel.HasAssistantError);
        Assert.Contains(
            "could not read",
            viewModel.AssistantError,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ViewModelWithholdsNoDataCommentWhenTransformationReadFails()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice();
        var viewModel = new AssistantViewModel(
            preferences,
            voice,
            gameFeedback: new FakeFeedbackService([]),
            runSummaries: new FakeRunSummaryService([], failReads: true))
        {
            IsEnabled = true
        };

        await viewModel.RefreshAsync();
        await viewModel.CommentOnGameAsync();

        Assert.Empty(voice.PlayedLineIds);
        Assert.True(viewModel.HasAssistantError);
        Assert.Contains(
            "could not read",
            viewModel.AssistantError,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OldPlaybackCompletionDoesNotClobberANewLine()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new DeferredVoice();
        var viewModel = new AssistantViewModel(preferences, voice)
        {
            IsEnabled = true
        };

        var first = viewModel.ReadTipAsync();

        Assert.True(viewModel.IsSpeaking);

        viewModel.StopSpeaking();
        Assert.False(viewModel.IsSpeaking);
        Assert.Equal("Stopped speaking.", viewModel.StatusMessage);

        var second = viewModel.ReadTipAsync();

        Assert.True(viewModel.IsSpeaking);

        voice.SecondLine.SetResult(new AssistantVoiceResult(true, "The line was read aloud."));
        await second;

        Assert.False(viewModel.IsSpeaking);
        Assert.Equal("The line was read aloud.", viewModel.StatusMessage);

        // The cancelled first line resumes after the second line finished.
        // It must not overwrite the newer status or speaking state.
        voice.FirstLine.SetResult(new AssistantVoiceResult(true, "Stopped speaking."));
        await first;

        Assert.False(viewModel.IsSpeaking);
        Assert.Equal("The line was read aloud.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task ViewModelStopsPlaybackWhenDisabledOrPageLeft()
    {
        var preferences = AssistantPreferences.CreateInMemory();
        var voice = new FakeVoice { BlockPlayback = true };
        var viewModel = new AssistantViewModel(preferences, voice) { IsEnabled = true };

        var speech = viewModel.ReadTipAsync();

        Assert.True(viewModel.IsSpeaking);

        viewModel.IsEnabled = false;

        await speech;

        Assert.False(viewModel.IsSpeaking);
        Assert.True(voice.LastToken!.Value.IsCancellationRequested);
        Assert.Equal(1, voice.StopCount);

        viewModel.IsEnabled = true;
        viewModel.OnDeactivated();

        Assert.Equal(2, voice.StopCount);
        Assert.Equal(string.Empty, preferences.VoiceFolder);
    }

    // ---- Voice bank validation ----

    [Fact]
    public void VoiceServiceReportsReadyForACompleteBank()
    {
        using var service = new AssistantVoiceService();
        var folder = WriteBank(pitch: -4, version: 2);

        var status = service.CheckStatus(folder);

        Assert.True(status.IsReady, status.Summary + " " + status.Detail);
        Assert.Equal("Voice bank ready: 43 of 43 lines.", status.Summary);
        Assert.Contains("pitch -4", status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void VoiceServiceReportsMissingFolderAndMissingBank()
    {
        using var service = new AssistantVoiceService();

        Assert.False(service.CheckStatus("").IsReady);
        Assert.False(service.CheckStatus(Path.Combine(_folder, "missing")).IsReady);

        var emptyFolder = Path.Combine(_folder, "empty-voice");
        Directory.CreateDirectory(emptyFolder);

        var status = service.CheckStatus(emptyFolder);

        Assert.False(status.IsReady);
        Assert.Contains("Voice bank incomplete", status.Summary, StringComparison.Ordinal);
        Assert.Contains("43 of 43", status.Summary, StringComparison.Ordinal);
        Assert.Contains("bank.json", status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void VoiceServiceRejectsWrongVersionAndWrongPitch()
    {
        using var service = new AssistantVoiceService();

        var version = service.CheckStatus(WriteBank(pitch: -4, version: 1));

        Assert.False(version.IsReady);
        Assert.Contains("Voice bank incomplete", version.Summary, StringComparison.Ordinal);
        Assert.Contains("version", version.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2", version.Detail, StringComparison.Ordinal);

        var pitch = service.CheckStatus(WriteBank(pitch: 0, version: 2));

        Assert.False(pitch.IsReady);
        Assert.Contains("Voice bank incomplete", pitch.Summary, StringComparison.Ordinal);
        Assert.Contains("pitch", pitch.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("-4", pitch.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void VoiceServiceRejectsMissingFileMissingIdExtraIdAndBadWav()
    {
        using var service = new AssistantVoiceService();

        var missingFileFolder = WriteBank(-4, 2);
        File.Delete(Path.Combine(missingFileFolder, "lines", "tip.general.02.wav"));

        var missingFile = service.CheckStatus(missingFileFolder);

        Assert.False(missingFile.IsReady);
        Assert.Contains("Voice bank incomplete — missing", missingFile.Summary, StringComparison.Ordinal);
        Assert.Contains("tip.general.02", missingFile.Summary, StringComparison.Ordinal);
        Assert.Contains("tip.general.02", missingFile.Detail, StringComparison.Ordinal);

        var missingIdFolder = WriteBank(-4, 2, omit: "tip.general.03");

        var missingId = service.CheckStatus(missingIdFolder);

        Assert.False(missingId.IsReady);
        Assert.Contains("Voice bank incomplete — missing", missingId.Summary, StringComparison.Ordinal);
        Assert.Contains("tip.general.03", missingId.Summary, StringComparison.Ordinal);

        var extraFolder = WriteBank(-4, 2, extra: "tip.unknown.99");

        var extra = service.CheckStatus(extraFolder);

        Assert.False(extra.IsReady);
        Assert.Contains("Voice bank incomplete — extra lines", extra.Summary, StringComparison.Ordinal);
        Assert.Contains("tip.unknown.99", extra.Summary, StringComparison.Ordinal);

        var badWavFolder = WriteBank(-4, 2);
        File.WriteAllText(
            Path.Combine(badWavFolder, "lines", "comment.no-data.wav"),
            "not a wave file");

        var badWav = service.CheckStatus(badWavFolder);

        Assert.False(badWav.IsReady);
        Assert.Contains("comment.no-data", badWav.Summary, StringComparison.Ordinal);

        var brokenJsonFolder = WriteBank(-4, 2);
        File.WriteAllText(
            Path.Combine(brokenJsonFolder, "lines", "bank.json"),
            "not json");

        var broken = service.CheckStatus(brokenJsonFolder);

        Assert.False(broken.IsReady);
        Assert.Contains("Voice bank incomplete", broken.Summary, StringComparison.Ordinal);

        var wrongBankRate = service.CheckStatus(WriteBank(-4, 2, sampleRate: 44100));

        Assert.False(wrongBankRate.IsReady);
        Assert.Contains("sample rate", wrongBankRate.Summary, StringComparison.OrdinalIgnoreCase);

        var wrongWavRateFolder = WriteBank(-4, 2);
        WriteWav(
            Path.Combine(wrongWavRateFolder, "lines", "tip.general.01.wav"),
            sampleRate: 44100);

        var wrongWavRate = service.CheckStatus(wrongWavRateFolder);

        Assert.False(wrongWavRate.IsReady);
        Assert.Contains("tip.general.01", wrongWavRate.Summary, StringComparison.Ordinal);

        var stereoFolder = WriteBank(-4, 2);
        WriteWav(
            Path.Combine(stereoFolder, "lines", "tip.general.01.wav"),
            channels: 2);

        Assert.False(service.CheckStatus(stereoFolder).IsReady);

        var eightBitFolder = WriteBank(-4, 2);
        WriteWav(
            Path.Combine(eightBitFolder, "lines", "tip.general.01.wav"),
            bits: 8);

        Assert.False(service.CheckStatus(eightBitFolder).IsReady);
    }

    [Fact]
    public void VoiceServiceRejectsTruncatedWavDataChunk()
    {
        using var service = new AssistantVoiceService();
        var folder = WriteBank(-4, 2);
        var path = Path.Combine(folder, "lines", "tip.general.01.wav");

        // The data chunk claims 32 bytes of samples but the file ends after
        // only 10, so a decoder would read past the end of the file.
        using (var stream = File.Create(path))
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + 32);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(48000);
            writer.Write(48000 * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(32);
            writer.Write(new byte[10]);
        }

        var status = service.CheckStatus(folder);

        Assert.False(status.IsReady);
        Assert.Contains("tip.general.01", status.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VoiceServicePlayLineRejectsUnknownIdsAndIncompleteBanks()
    {
        using var service = new AssistantVoiceService();
        var folder = WriteBank(-4, 2);

        var unknown = await service.PlayLineAsync("tip.unknown.99", folder);

        Assert.False(unknown.Spoken);
        Assert.Contains("voice line list", unknown.Message, StringComparison.OrdinalIgnoreCase);

        var incomplete = await service.PlayLineAsync(
            "tip.general.01",
            Path.Combine(_folder, "missing"));

        Assert.False(incomplete.Spoken);
        Assert.Contains("Voice folder not found", incomplete.Message, StringComparison.Ordinal);

        service.Dispose();

        var closed = await service.PlayLineAsync("tip.general.01", folder);

        Assert.False(closed.Spoken);
        Assert.Contains("closed", closed.Message, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---- Helpers ----

    private string WriteBank(
        int pitch,
        int version,
        string? omit = null,
        string? extra = null,
        int sampleRate = 48000)
    {
        var folder = Path.Combine(_folder, "voice-" + Guid.NewGuid().ToString("N"));
        var linesFolder = Path.Combine(folder, "lines");
        Directory.CreateDirectory(linesFolder);

        foreach (var line in AssistantVoiceLines.All)
        {
            if (line.Id == omit)
            {
                continue;
            }

            WriteWav(Path.Combine(linesFolder, line.File));
        }

        var entries = AssistantVoiceLines.All
            .Where(line => line.Id != omit)
            .Select(line => new { id = line.Id, file = line.File, seconds = 7.5 })
            .ToList<object>();

        if (extra is not null)
        {
            entries.Add(new { id = extra, file = extra + ".wav", seconds = 1.0 });
        }

        var bank = new
        {
            bankVersion = version,
            pitch,
            sampleRate,
            model = "voice.pth",
            modelSha256 = new string('a', 64),
            generatedAtUtc = "2026-12-21T00:00:00Z",
            lines = entries
        };

        File.WriteAllText(
            Path.Combine(linesFolder, "bank.json"),
            JsonSerializer.Serialize(bank));

        return folder;
    }

    private static void WriteWav(
        string path,
        int sampleRate = 48000,
        short channels = 1,
        short bits = 16,
        short format = 1)
    {
        const int dataBytes = 32;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
        writer.Write(36 + dataBytes);
        writer.Write(new byte[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
        writer.Write(new byte[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
        writer.Write(16);
        writer.Write(format);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write(bits);
        writer.Write(new byte[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
    }

    private static List<AssistantLine> AssertRotation(
        AssistantContext context,
        int poolSize,
        string prefix)
    {
        var first = Enumerable.Range(0, poolSize)
            .Select(turn => AssistantMessages.SelectGameComment(context, turn))
            .ToList();
        var second = Enumerable.Range(poolSize, poolSize)
            .Select(turn => AssistantMessages.SelectGameComment(context, turn))
            .ToList();

        Assert.Equal(
            poolSize,
            first.Select(line => line.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(first, line =>
            Assert.StartsWith(prefix, line.Id, StringComparison.Ordinal));
        Assert.Equal(
            first.Select(line => line.Id),
            second.Select(line => line.Id));

        foreach (var line in first)
        {
            var manifestLine = AssistantVoiceLines.Find(line.Id);

            Assert.NotNull(manifestLine);
            Assert.Equal(manifestLine!.Text, line.Text);
            Assert.Equal(manifestLine.File, line.File);
        }

        return first;
    }

    private static string? FindPython()
    {
        foreach (var name in new[] { "python3", "python" })
        {
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

            foreach (var directory in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(directory))
                {
                    continue;
                }

                var candidate = Path.Combine(directory, name);

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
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

        throw new InvalidOperationException("Could not find the repository root.");
    }

    private static GameFeedbackRunSummary FeedbackRun()
    {
        return new GameFeedbackRunSummary
        {
            Id = "gfr_test",
            ProfileId = "gfp_test",
            GameId = "aim-trainer",
            StartedAtUtc = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 20, 10, 10, 0, DateTimeKind.Utc),
            Platform = "linux",
            TriggerPulls = 50,
            TriggerPullsWithHit = 25,
            ValidationTriggerPullsSnapshot = 50,
            ValidationPrecisionSnapshot = 0.96,
            ValidationRecallSnapshot = 0.85
        };
    }

    private static TransformationRunSummary TransformationRun()
    {
        return new TransformationRunSummary
        {
            Id = "tr_test",
            StartedAtUtc = new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc),
            EndedAtUtc = new DateTime(2026, 12, 20, 9, 12, 0, DateTimeKind.Utc),
            AppVersion = "1.2.7",
            Platform = "linux",
            ApplicationBoundary = "aim-trainer.exe",
            TransformedEvents = 120
        };
    }

    private sealed class FakeVoice : IAssistantVoiceService
    {
        public AssistantVoiceStatus Status { get; set; } =
            new(true, "Voice bank ready: 43 of 43 lines.", "Ready.");

        public AssistantVoiceResult Result { get; set; } =
            new(true, "The line was read aloud.");

        public bool BlockPlayback { get; set; }

        public CancellationToken? LastToken { get; private set; }

        public List<string> PlayedLineIds { get; } = [];

        public string? LastFolder { get; private set; }

        public int StopCount { get; private set; }

        public AssistantVoiceStatus CheckStatus(string voiceFolder)
        {
            LastFolder = voiceFolder;
            return Status;
        }

        public async Task<AssistantVoiceResult> PlayLineAsync(
            string lineId,
            string voiceFolder,
            CancellationToken cancellationToken = default,
            AssistantVoiceStatus? validatedStatus = null)
        {
            PlayedLineIds.Add(lineId);
            LastFolder = voiceFolder;
            LastToken = cancellationToken;

            if (BlockPlayback)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return new AssistantVoiceResult(true, "Stopped speaking.");
                }
            }

            return Result;
        }

        public void Stop()
        {
            StopCount++;
        }

        public void Dispose()
        {
        }
    }

    private sealed class DeferredVoice : IAssistantVoiceService
    {
        private int _calls;

        public TaskCompletionSource<AssistantVoiceResult> FirstLine { get; } = new();

        public TaskCompletionSource<AssistantVoiceResult> SecondLine { get; } = new();

        public AssistantVoiceStatus CheckStatus(string voiceFolder) =>
            new(true, "Voice bank ready: 43 of 43 lines.", "Ready.");

        public Task<AssistantVoiceResult> PlayLineAsync(
            string lineId,
            string voiceFolder,
            CancellationToken cancellationToken = default,
            AssistantVoiceStatus? validatedStatus = null)
        {
            return Interlocked.Increment(ref _calls) == 1
                ? FirstLine.Task
                : SecondLine.Task;
        }

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeDashboardService(DashboardSummary summary)
        : IDashboardService
    {
        public Task<DashboardSummary> GetSummaryAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(summary);

        public Task<DashboardCounts> GetCountsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new DashboardCounts());
    }

    private sealed class FakeFeedbackService(
        IReadOnlyList<GameFeedbackRunSummary> runs,
        bool failReads = false) : IGameFeedbackService
    {
        public Task SaveProfileAsync(
            GameFeedbackProfile profile,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<GameFeedbackProfile>> GetProfilesAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GameFeedbackProfile>>([]);

        public Task<GameFeedbackProfile?> GetProfileAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<GameFeedbackProfile?>(null);

        public Task<bool> DeleteProfileAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task SaveRunAsync(
            GameFeedbackRunSummary run,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<GameFeedbackRunSummary>> GetRunsAsync(
            CancellationToken cancellationToken = default) =>
            failReads
                ? Task.FromException<IReadOnlyList<GameFeedbackRunSummary>>(
                    new IOException("feedback store failed"))
                : Task.FromResult(runs);

        public Task<GameFeedbackRunSummary?> GetRunAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<GameFeedbackRunSummary?>(null);

        public Task<GameFeedbackRunSummary?> GetRunForTransformationAsync(
            string transformationRunId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<GameFeedbackRunSummary?>(null);

        public Task<bool> DeleteRunAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<int> ClearRunsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class FakeRunSummaryService(
        IReadOnlyList<TransformationRunSummary> summaries,
        bool failReads = false)
        : ITransformationRunSummaryService
    {
        public Task SaveAsync(
            TransformationRunSummary summary,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<TransformationRunSummary>> GetSummariesAsync(
            CancellationToken cancellationToken = default) =>
            failReads
                ? Task.FromException<IReadOnlyList<TransformationRunSummary>>(
                    new IOException("transformation store failed"))
                : Task.FromResult(summaries);

        public Task<TransformationRunSummary?> GetSummaryAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<TransformationRunSummary?>(null);

        public Task<bool> DeleteAsync(
            string id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<int> ClearAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
