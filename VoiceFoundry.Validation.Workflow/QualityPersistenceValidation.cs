using System.Text.Json;
using Microsoft.Data.Sqlite;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;

namespace VoiceFoundry.Validation.Workflow;

internal static partial class Program
{
    private static async Task VerifyQualityPersistenceAsync(string root, QualityEvaluationRecord original)
    {
        var path = Path.Combine(root, "quality-persistence.sqlite");
        var runs = new SqliteQualityAssessmentCatalog(path);
        var segments = new SqliteSegmentCatalog(path);
        var management = new SegmentManagementService(segments);
        var segment = original.Segments.Single();
        await runs.UpsertAsync(original);
        await management.SetAuthorizationAsync(segment.SourceId, segment.Id, AuthorizationStatus.Authorized, "operator", "authorised clip");
        await management.SetReviewAsync(segment.SourceId, segment.Id, ReviewStatus.Approved, "reviewer", "listened");
        var selected = await management.SetEnrollmentAsync(segment.SourceId, segment.Id, true, "reviewer", "for export");

        // Start the rerun with reviewed rows in the schema used before decision history.
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE segment_decision_history; PRAGMA user_version = 2;";
        await command.ExecuteNonQueryAsync();

        // Recognition confidence can change while the reviewed transcript and its timings stay identical.
        Assert(segment.Words.Count > 0, "The quality fixture requires a word timing.");
        var rescored = segment with { Words = segment.Words.Select(word => word with { Confidence = 0.123 }).ToArray() };
        await runs.UpsertAsync(original with { Segments = [rescored] });
        var afterRescore = await segments.GetAsync(segment.SourceId, segment.Id);
        Assert(afterRescore?.Review == selected.Review && afterRescore.Enrollment == selected.Enrollment &&
            afterRescore.Words[0].Confidence == 0.123, "A word confidence update invalidated a review of identical material.");

        // Replacing the run alone would leave an enrolled segment pointing at different evidence.
        await ExpectAsync<InvalidOperationException>(() => runs.UpsertAsync(original with { Segments = [] }),
            "A same-ID retry replaced a run while leaving a managed segment behind.");
        Assert((await runs.GetAsync(original.RunId))?.Segments.Count == 1 &&
            (await segments.GetAsync(segment.SourceId, segment.Id))?.Enrollment == selected.Enrollment,
            "Rejecting a partial retry changed the stored run or enrollment.");

        // A stricter quality rule can block enrollment on exactly the same reviewed material.
        var rejectedSegment = segment with { PipelineRunId = "stricter-rules", Quality = new QualityAssessment { Accepted = false } };
        var rejectedRun = original with { RunId = "stricter-rules", Segments = [rejectedSegment] };
        await runs.UpsertAsync(rejectedRun);
        var rejected = await segments.GetAsync(segment.SourceId, segment.Id);
        Assert(rejected is { Quality.Accepted: false, Enrollment.Selected: false } &&
            rejected.Review == selected.Review && rejected.Authorization == selected.Authorization,
            "A stricter quality result did not clear enrollment and retain human decisions.");

        var changed = segment with { PipelineRunId = "changed-clip", StartSeconds = segment.StartSeconds + 0.01 };
        var second = segment with { PipelineRunId = "changed-clip", Id = "second-segment" };
        var changedRun = original with { RunId = "changed-clip", Segments = [changed, second] };
        command.CommandText = """
            CREATE TRIGGER break_second BEFORE INSERT ON segments WHEN NEW.segment_id = 'second-segment'
            BEGIN SELECT RAISE(ABORT, 'second segment write failed'); END;
            """;
        await command.ExecuteNonQueryAsync();
        await ExpectAsync<SqliteException>(() => runs.UpsertAsync(changedRun), "The second segment failure did not propagate.");
        await AssertRolledBackAsync();
        command.CommandText = """
            DROP TRIGGER break_second;
            CREATE TRIGGER break_run BEFORE INSERT ON quality_runs WHEN NEW.run_id = 'changed-clip'
            BEGIN SELECT RAISE(ABORT, 'quality run write failed'); END;
            """;
        await command.ExecuteNonQueryAsync();
        await ExpectAsync<SqliteException>(() => runs.UpsertAsync(changedRun), "The run write failure did not propagate.");
        await AssertRolledBackAsync();
        command.CommandText = "DROP TRIGGER break_run;";
        await command.ExecuteNonQueryAsync();

        await runs.UpsertAsync(changedRun);
        await runs.UpsertAsync(changedRun);
        var current = await segments.GetAsync(segment.SourceId, segment.Id);
        Assert(current is { Review.Status: ReviewStatus.Pending, Authorization.Status: AuthorizationStatus.Pending, Enrollment.Selected: false } &&
            current.StartSeconds == changed.StartSeconds && current.PipelineRunId == changedRun.RunId &&
            (await runs.GetAsync(changedRun.RunId))?.Segments.Count == 2 &&
            (await segments.GetAsync(second.SourceId, second.Id))?.PipelineRunId == changedRun.RunId,
            "Retrying the quality save did not publish both segments or reused decisions for a different clip.");
        command.CommandText = "SELECT payload_json FROM segment_decision_history WHERE superseded_by_run_id = 'changed-clip';";
        await using (var reader = await command.ExecuteReaderAsync())
        {
            Assert(await reader.ReadAsync(), "A changed clip lost its preceding decision history.");
            var archived = JsonSerializer.Deserialize<VoiceSegment>(reader.GetString(0), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert(archived?.StartSeconds == segment.StartSeconds && archived.Review == selected.Review &&
                archived.Authorization == selected.Authorization && archived.Enrollment == rejected!.Enrollment && !await reader.ReadAsync(),
                "The prior decisions were archived against the wrong clip or duplicated on retry.");
        }
        // Even at the same path and bounds, replaced audio needs a fresh review.
        await management.SetReviewAsync(segment.SourceId, segment.Id, ReviewStatus.Approved, "reviewer", "new bounds");
        var replacedAudio = changedRun with { Provenance = original.Provenance! with { InputContentHash = new string('a', 64) } };
        await runs.UpsertAsync(replacedAudio);
        Assert((await segments.GetAsync(segment.SourceId, segment.Id))?.Review.Status == ReviewStatus.Pending,
            "A same-ID retry transferred a review to different audio bytes.");
        command.CommandText = "SELECT COUNT(*) FROM segment_decision_history;";
        Assert(Convert.ToInt32(await command.ExecuteScalarAsync()) == 2, "Replacing the audio did not retain its predecessor.");
        await segments.DeleteAsync(segment.SourceId, segment.Id);
        command.CommandText = "SELECT COUNT(*) FROM segment_decision_history;";
        Assert(Convert.ToInt32(await command.ExecuteScalarAsync()) == 0, "Segment deletion left its decision history behind.");

        async Task AssertRolledBackAsync()
        {
            var stored = await segments.GetAsync(segment.SourceId, segment.Id);
            command.CommandText = "SELECT COUNT(*) FROM segment_decision_history;";
            Assert(await runs.GetAsync(changedRun.RunId) is null && await segments.GetAsync(second.SourceId, second.Id) is null &&
                stored?.PipelineRunId == rejectedRun.RunId && stored.StartSeconds == segment.StartSeconds &&
                stored.Review == selected.Review && Convert.ToInt32(await command.ExecuteScalarAsync()) == 0,
                "A failed quality save published a partial run, segment, or decision archive.");
        }
    }
}
