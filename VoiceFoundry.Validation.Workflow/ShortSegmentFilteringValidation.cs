using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Validation.Workflow;

internal static partial class Program
{
    private static async Task VerifyShortSegmentFilteringAsync(string root, FixtureAssets assets)
    {
        SpeakerTurn shortTurn = new() { Id = "short", StartSeconds = 0, EndSeconds = 0.999, Speaker = "speaker-1" };
        SpeakerTurn boundaryTurn = new() { Id = "boundary", StartSeconds = 1, EndSeconds = 2, Speaker = "speaker-1" };
        var cases = new[]
        {
            (Name: "mixed", Turns: new[] { shortTurn, boundaryTurn }, Minimum: (string?)null, Expected: new[] { "boundary" }),
            (Name: "all-short", Turns: new[] { shortTurn }, Minimum: (string?)null, Expected: Array.Empty<string>()),
            (Name: "no-speech", Turns: Array.Empty<SpeakerTurn>(), Minimum: (string?)null, Expected: Array.Empty<string>()),
            (Name: "custom-minimum", Turns: new[] { shortTurn, boundaryTurn }, Minimum: (string?)"1.1", Expected: Array.Empty<string>()),
            (Name: "disabled", Turns: new[] { shortTurn, boundaryTurn }, Minimum: (string?)"0", Expected: new[] { "short", "boundary" }),
        };

        foreach (var test in cases)
        {
            var fixture = new ShortSegmentFixture(test.Turns);
            await using var services = BuildServices(
                Path.Combine(root, $"duration-{test.Name}.sqlite"), Path.Combine(root, $"duration-{test.Name}"), assets,
                shortSegments: fixture, minimumDurationSeconds: test.Minimum);
            var minimum = services.GetRequiredService<VoiceFoundryPipelineOptions>().QualityMinimumDurationSeconds;
            if (test.Minimum is null)
                Assert(minimum == 1.0, "The dataset minimum did not default to one second.");
            var source = new SourceMedia { Id = $"duration-{test.Name}", Path = assets.AudioPath };
            await services.GetRequiredService<ISourceCatalog>().UpsertAsync(source);
            var executor = services.GetRequiredService<AvailablePipelineExecutor>();
            var result = await executor.ExecuteAsync(source, "duration-full", _ => Task.CompletedTask);
            Assert(result.Status == WorkerStatus.Completed, $"{test.Name}: filtered pipeline did not complete.");
            Assert(result.Segments.Select(segment => segment.Id).SequenceEqual(test.Expected) &&
                result.Segments.All(segment => segment.Quality?.Accepted == true),
                $"{test.Name}: unexpected quality output after duration filtering.");
            var original = await services.GetRequiredService<ISpeakerTurnCatalog>().GetAsync("duration-full");
            Assert(original!.Turns.SequenceEqual(test.Turns), "Duration filtering changed the persisted diarization turns.");
            var identification = await services.GetRequiredService<ISpeakerMatchCatalog>().GetAsync("duration-full");
            var transcription = await services.GetRequiredService<ITranscriptCatalog>().GetAsync("duration-full");
            Assert(identification!.Matches.Select(match => match.SegmentId).SequenceEqual(test.Expected),
                "A short turn produced a speaker match.");
            Assert(transcription!.Segments.Select(segment => segment.Id).SequenceEqual(test.Expected),
                "A short turn produced a transcript.");

            foreach (var stageId in new[] { PipelineStage.SpeakerIdentification, PipelineStage.Transcribe })
            {
                var stage = result.Stages.Single(stage => stage.Stage == stageId);
                var skippedCount = test.Turns.Length - test.Expected.Length;
                Assert(stage.Status == WorkerStatus.Completed, "An empty stage prevented downstream continuation.");
                Assert(stage.Diagnostics.Count == (skippedCount > 0 ? 1 : 0), "Duration skip diagnostics are missing or spurious.");
                if (skippedCount > 0)
                {
                    var diagnostic = stage.Diagnostics.Single();
                    Assert(diagnostic is { Code: "duration_below_minimum", IsError: false } &&
                        diagnostic.Message.Contains($"Skipped {skippedCount} of {test.Turns.Length}", StringComparison.Ordinal),
                        "Duration diagnostics lost the skip reason or count.");
                    if (test.Name == "mixed")
                        Assert(diagnostic.Message.Contains("totaling 0.999 seconds", StringComparison.Ordinal),
                            "Duration diagnostics lost the skipped speech duration.");
                }
            }

            await executor.ExecuteStageAsync(
                source, "duration-id-rerun", PipelineStage.SpeakerIdentification, "duration-full", _ => Task.CompletedTask);
            var transcriptionRerun = await executor.ExecuteStageAsync(
                source, "duration-text-rerun", PipelineStage.Transcribe, "duration-id-rerun", _ => Task.CompletedTask);
            await executor.ExecuteStageAsync(source, "duration-align-rerun", PipelineStage.Align, "duration-text-rerun", _ => Task.CompletedTask);
            var qualityRerun = await executor.ExecuteStageAsync(
                source, "duration-quality-rerun", PipelineStage.Quality, "duration-align-rerun", _ => Task.CompletedTask);
            Assert(qualityRerun.Segments.Select(segment => segment.Id).SequenceEqual(test.Expected),
                "Individual stage reruns bypassed the duration filter.");
            Assert(executor.GetCompletedStageForContinuation(new PipelineJobRecord
            {
                JobId = "duration-text-rerun", SourceId = source.Id,
                Profile = AvailablePipelineExecutor.Profile, Status = PipelineJobStatus.Completed,
                RequestedStage = PipelineStage.Transcribe, Result = transcriptionRerun,
            }) == PipelineStage.Transcribe, "An empty transcription result blocked continuation.");
            var persistedTranscription = await services.GetRequiredService<ITranscriptCatalog>().GetAsync("duration-text-rerun");
            Assert(persistedTranscription!.InputRunId == "duration-id-rerun", "The filtered rerun lost its exact input run.");
            var catalog = await services.GetRequiredService<ISegmentCatalog>().ListBySourceAsync(source.Id);
            Assert(catalog.Select(segment => segment.Id).Order().SequenceEqual(test.Expected.Order()),
                "Discarded turns entered the dataset segment catalog.");

            if (test.Expected.Length == 0)
            {
                Assert(fixture.IdentificationResolutions == 0 && fixture.TranscriptionResolutions == 0,
                    "An empty filtered stage resolved a model worker.");
                Assert(await File.ReadAllTextAsync(identification.OutputPath) == "[]" &&
                    await File.ReadAllTextAsync(transcription.OutputPath) == "[]" &&
                    await File.ReadAllTextAsync(persistedTranscription.OutputPath) == "[]",
                    "An empty filtered stage failed to persist a valid empty artifact.");
            }
            else
            {
                Assert(fixture.IdentificationCalls.Count == 2 && fixture.TranscriptionCalls.Count == 2,
                    "Eligible turns did not reach both full-run and rerun workers.");
                Assert(fixture.IdentificationCalls.All(call => call.SpeakerTurns.Select(turn => turn.Id).SequenceEqual(test.Expected)) &&
                    fixture.TranscriptionCalls.All(call => call.SpeakerTurns.Select(turn => turn.Id).SequenceEqual(test.Expected) &&
                        call.SpeakerMatches.Select(match => match.SegmentId).SequenceEqual(test.Expected)),
                    "Model workers received discarded turns or unrelated matches.");
            }
        }

        await VerifyDiscardedOverlapAsync(root, assets, boundaryTurn);
        await VerifyDurationProvenanceAsync(root, assets, shortTurn, boundaryTurn);
        foreach (var invalid in new[] { "NaN", "Infinity", "-1" })
        {
            await ExpectAsync<InvalidOperationException>(() =>
            {
                using var services = BuildServices(Path.Combine(root, "invalid-minimum.sqlite"),
                    Path.Combine(root, "invalid-minimum"), assets, minimumDurationSeconds: invalid);
                return Task.CompletedTask;
            }, $"Invalid dataset duration minimum '{invalid}' was accepted.");
        }
        Console.WriteLine("Short-segment filtering passed: boundaries, empty input, worker bypass, reruns, catalog, overlap, and provenance.");
    }

    private static async Task VerifyDiscardedOverlapAsync(string root, FixtureAssets assets, SpeakerTurn retained)
    {
        var fixture = new ShortSegmentFixture(new[]
        {
            retained,
            new SpeakerTurn { Id = "short-overlap", StartSeconds = 1.25, EndSeconds = 1.5, Speaker = "speaker-2" },
        });
        await using var services = BuildServices(Path.Combine(root, "duration-overlap.sqlite"),
            Path.Combine(root, "duration-overlap"), assets, shortSegments: fixture);
        var source = new SourceMedia { Id = "duration-overlap", Path = assets.AudioPath };
        await services.GetRequiredService<ISourceCatalog>().UpsertAsync(source);
        var result = await services.GetRequiredService<AvailablePipelineExecutor>().ExecuteAsync(
            source, "overlap-run", _ => Task.CompletedTask);
        var segment = result.Segments.Single();
        Assert(segment.Id == retained.Id && segment.Quality is { Accepted: false, Overlap: true } &&
            segment.Quality.Flags.Contains("segment_overlap"),
            "Dropping a short overlapping turn made the retained dataset segment appear clean.");
    }

    private static async Task VerifyDurationProvenanceAsync(
        string root, FixtureAssets assets, params SpeakerTurn[] turns)
    {
        var database = Path.Combine(root, "duration-provenance.sqlite");
        var output = Path.Combine(root, "duration-provenance");
        var source = new SourceMedia { Id = "duration-provenance", Path = assets.AudioPath };
        SpeakerIdentificationRecord originalIdentification;
        TranscriptionRecord originalTranscription;
        await using (var services = BuildServices(database, output, assets, shortSegments: new ShortSegmentFixture(turns), minimumDurationSeconds: "0"))
        {
            await services.GetRequiredService<ISourceCatalog>().UpsertAsync(source);
            await services.GetRequiredService<AvailablePipelineExecutor>().ExecuteAsync(source, "unfiltered", _ => Task.CompletedTask);
            originalIdentification = (await services.GetRequiredService<ISpeakerMatchCatalog>().GetAsync("unfiltered"))!;
            originalTranscription = (await services.GetRequiredService<ITranscriptCatalog>().GetAsync("unfiltered"))!;
        }
        var fixture = new ShortSegmentFixture(turns);
        await using (var services = BuildServices(database, output, assets, shortSegments: fixture))
        {
            var executor = services.GetRequiredService<AvailablePipelineExecutor>();
            await executor.ExecuteStageAsync(source, "filtered-id", PipelineStage.SpeakerIdentification, "unfiltered", _ => Task.CompletedTask);
            // Rerunning from historical M5 must filter its matches as well as the original M4 turns.
            await executor.ExecuteStageAsync(source, "filtered-text", PipelineStage.Transcribe, "unfiltered", _ => Task.CompletedTask);
            var identification = await services.GetRequiredService<ISpeakerMatchCatalog>().GetAsync("filtered-id");
            var transcription = await services.GetRequiredService<ITranscriptCatalog>().GetAsync("filtered-text");
            Assert(identification!.Provenance!.ConfigurationHash != originalIdentification.Provenance!.ConfigurationHash &&
                transcription!.Provenance!.ConfigurationHash != originalTranscription.Provenance!.ConfigurationHash,
                "Changing the dataset minimum did not change M5/M6 configuration provenance.");
            Assert(fixture.TranscriptionCalls.Single().SpeakerMatches is [{ SegmentId: "boundary" }],
                "Historical short-turn matches leaked into a filtered transcription rerun.");
        }
    }

    private sealed class ShortSegmentFixture(IReadOnlyList<SpeakerTurn> turns)
    {
        public IReadOnlyList<SpeakerTurn> Turns { get; } = turns;
        public int IdentificationResolutions { get; set; }
        public int TranscriptionResolutions { get; set; }
        public List<SpeakerIdentificationArguments> IdentificationCalls { get; } = [];
        public List<TranscriptionArguments> TranscriptionCalls { get; } = [];
    }
}
