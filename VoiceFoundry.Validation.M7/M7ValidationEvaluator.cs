using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Validation.Reports;

namespace VoiceFoundry.Validation.M7;

/// <summary>Evaluates persisted M1-M6 artifacts against versioned M7 reference labels.</summary>
public sealed class M7ValidationEvaluator
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };
    private static readonly JsonSerializerOptions PersistedArtifactJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<M7EvaluationReport> EvaluateAsync(
        string manifestPath,
        string? reportPath = null,
        CancellationToken cancellationToken = default)
    {
        var fullManifestPath = Path.GetFullPath(manifestPath);
        var manifestDirectory = Path.GetDirectoryName(fullManifestPath) ?? Directory.GetCurrentDirectory();
        var manifest = await ReadRequiredJsonAsync<M7ValidationManifest>(fullManifestPath, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The M7 manifest did not contain a valid object.");
        if (manifest.Cases.Count == 0)
            throw new InvalidDataException("The M7 manifest must contain at least one validation case.");

        var fullProfilePath = ResolvePath(manifestDirectory, manifest.Profile);
        var profile = await ReadRequiredJsonAsync<M7ValidationProfile>(fullProfilePath, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The M7 profile did not contain a valid object.");
        ValidateProfile(profile);

        var cases = new List<M7CaseEvaluation>(manifest.Cases.Count);
        foreach (var validationCase in manifest.Cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cases.Add(await EvaluateCaseAsync(manifestDirectory, manifest, profile, validationCase, cancellationToken)
                .ConfigureAwait(false));
        }

        var fullReportPath = reportPath is null
            ? Path.Combine(manifestDirectory, manifest.ReportsDirectory, "m7-report.json")
            : Path.GetFullPath(reportPath);
        var reportDirectory = Path.GetDirectoryName(fullReportPath);
        if (string.IsNullOrWhiteSpace(reportDirectory))
            throw new InvalidDataException("The M7 report path must include a directory.");
        Directory.CreateDirectory(reportDirectory);

        var report = new M7EvaluationReport
        {
            ValidationSetId = manifest.ValidationSetId,
            ProfileId = profile.ProfileId,
            ProfileVersion = profile.Version,
            ManifestPath = fullManifestPath,
            ProfilePath = fullProfilePath,
            ReportPath = fullReportPath,
            ManifestSha256 = await ComputeSha256Async(fullManifestPath, cancellationToken).ConfigureAwait(false),
            ProfileSha256 = await ComputeSha256Async(fullProfilePath, cancellationToken).ConfigureAwait(false),
            EvaluatedAt = DateTimeOffset.UtcNow,
            Passed = cases.All(item => item.Passed),
            CaseCount = cases.Count,
            PassedCaseCount = cases.Count(item => item.Passed),
            Cases = cases,
        };

        foreach (var result in cases)
        {
            if (!string.IsNullOrWhiteSpace(result.RunDirectory))
            {
                Directory.CreateDirectory(result.RunDirectory);
                await WriteJsonAsync(Path.Combine(result.RunDirectory, "metrics.json"), result, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        await WriteJsonAsync(fullReportPath, report, cancellationToken).ConfigureAwait(false);
        await WriteMarkdownReportAsync(Path.ChangeExtension(fullReportPath, ".md"), report, cancellationToken)
            .ConfigureAwait(false);
        return report;
    }

    private static async Task<M7CaseEvaluation> EvaluateCaseAsync(
        string manifestDirectory,
        M7ValidationManifest manifest,
        M7ValidationProfile profile,
        M7ValidationCase validationCase,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var stages = new Dictionary<string, M7StageEvaluation>(StringComparer.OrdinalIgnoreCase);

        if (!validationCase.Split.Equals("calibration", StringComparison.OrdinalIgnoreCase) &&
            !validationCase.Split.Equals("locked-test", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Unsupported split '{validationCase.Split}'. Expected 'calibration' or 'locked-test'.");
        }
        if (!IsEvaluationMode(validationCase.EvaluationMode, M7EvaluationModes.FullDiarization) &&
            !IsEvaluationMode(validationCase.EvaluationMode, M7EvaluationModes.TargetExtraction))
        {
            errors.Add(
                $"Unsupported evaluation mode '{validationCase.EvaluationMode}'. Expected " +
                $"'{M7EvaluationModes.FullDiarization}' or '{M7EvaluationModes.TargetExtraction}'.");
        }

        var sourcePath = ResolvePath(manifestDirectory, validationCase.SourceAudio);
        var labelPath = ResolvePath(manifestDirectory, validationCase.LabelFile);
        var runDirectory = ResolvePath(
            manifestDirectory,
            validationCase.RunDirectory ?? Path.Combine(manifest.RunsDirectory, validationCase.CaseId));

        if (!File.Exists(labelPath))
            errors.Add($"Reference label file was not found: {labelPath}");
        if (profile.Persistence.RequireSourceAudio && !File.Exists(sourcePath))
            errors.Add($"Source audio was not found: {sourcePath}");
        foreach (var enrollment in validationCase.EnrollmentAudio)
        {
            var enrollmentPath = ResolvePath(manifestDirectory, enrollment);
            if (!File.Exists(enrollmentPath))
                errors.Add($"Enrollment audio was not found: {enrollmentPath}");
        }

        M7ReferenceLabels? labels = null;
        if (File.Exists(labelPath))
        {
            try
            {
                labels = await ReadRequiredJsonAsync<M7ReferenceLabels>(labelPath, cancellationToken).ConfigureAwait(false);
                if (labels is null)
                    errors.Add("Reference label file did not contain a valid object.");
                else
                    ValidateLabels(validationCase, labels, errors);
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"Reference label file could not be read: {exception.Message}");
            }
        }

        var artifactPaths = new M7ResolvedArtifacts(
            ResolvePath(runDirectory, validationCase.Artifacts.ExtractedAudio),
            ResolvePath(runDirectory, validationCase.Artifacts.Vad),
            ResolvePath(runDirectory, validationCase.Artifacts.Diarization),
            ResolvePath(runDirectory, validationCase.Artifacts.SpeakerMatches),
            ResolvePath(runDirectory, validationCase.Artifacts.Transcription),
            ResolvePath(runDirectory, validationCase.Artifacts.Database));

        var persistenceMetrics = EvaluatePersistence(profile, sourcePath, runDirectory, artifactPaths, errors);
        stages["persistence"] = persistenceMetrics;
        var artifactSha256 = profile.ArtifactLineage.HashArtifacts
            ? await ComputeArtifactHashesAsync(artifactPaths, cancellationToken).ConfigureAwait(false)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var vad = await ReadArrayAsync<SpeechInterval>(artifactPaths.Vad, "VAD", errors, cancellationToken).ConfigureAwait(false);
        var diarization = await ReadArrayAsync<SpeakerTurn>(artifactPaths.Diarization, "diarization", errors, cancellationToken).ConfigureAwait(false);
        var matches = await ReadArrayAsync<SpeakerMatch>(artifactPaths.SpeakerMatches, "speaker-match", errors, cancellationToken).ConfigureAwait(false);
        var transcription = await ReadArrayAsync<TranscriptSegment>(artifactPaths.Transcription, "transcription", errors, cancellationToken).ConfigureAwait(false);

        var exclusions = labels is null
            ? Array.Empty<Interval>()
            : MergeIntervals(labels.ExcludedIntervals.Select(item => new Interval(item.StartSeconds, item.EndSeconds)));
        var scoredLabels = labels is null
            ? null
            : labels with
            {
                SpeechIntervals = ClipSpeechIntervals(labels.SpeechIntervals, exclusions),
                SpeakerTurns = ClipSpeakerTurns(labels.SpeakerTurns, exclusions),
                TranscriptSegments = ClipTranscriptSegments(labels.TranscriptSegments, exclusions),
            };
        if (vad is not null)
            vad = ClipSpeechIntervals(vad, exclusions);
        if (diarization is not null)
            diarization = ClipSpeakerTurns(diarization, exclusions);
        if (matches is not null && diarization is not null)
        {
            var scoredTurnIds = diarization.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            matches = matches.Where(item => scoredTurnIds.Contains(item.SegmentId)).ToArray();
        }
        if (transcription is not null)
            transcription = ClipTranscriptSegments(transcription, exclusions);

        M7DiarizationDiagnostics? diarizationDiagnostics = null;
        IReadOnlyList<M7TranscriptionComparison> transcriptionComparisons = Array.Empty<M7TranscriptionComparison>();
        if (scoredLabels is not null && IsEvaluationMode(validationCase.EvaluationMode, M7EvaluationModes.FullDiarization))
        {
            if (vad is not null)
                stages["vad"] = EvaluateVad(scoredLabels, vad, profile.Vad);
            if (diarization is not null)
            {
                var evaluation = EvaluateDiarization(scoredLabels, diarization, profile);
                stages["diarization"] = evaluation.Stage;
                diarizationDiagnostics = evaluation.Diagnostics;
            }
            if (diarization is not null && matches is not null)
                stages["speaker_identification"] = EvaluateSpeakerIdentification(scoredLabels, diarization, matches, profile);
            if (transcription is not null)
            {
                stages["transcription"] = EvaluateTranscription(scoredLabels.TranscriptSegments, transcription, profile);
                transcriptionComparisons = BuildTranscriptionComparisons(
                    scoredLabels.TranscriptSegments,
                    scoredLabels.SpeakerTurns,
                    transcription,
                    diarization,
                    profile);
            }
        }
        else if (scoredLabels is not null &&
                  IsEvaluationMode(validationCase.EvaluationMode, M7EvaluationModes.TargetExtraction) &&
                  diarization is not null &&
                  matches is not null)
        {
            var targetTurns = SelectTargetTurns(diarization, matches);
            stages["target_extraction"] = EvaluateTargetActivity(scoredLabels, targetTurns, profile.TargetExtraction);
            if (transcription is not null)
            {
                var referenceTranscription = SelectTargetTranscription(scoredLabels);
                var targetTranscription = SelectTranscriptionForTurns(transcription, targetTurns);
                stages["transcription"] = EvaluateTranscription(referenceTranscription, targetTranscription, profile);
                transcriptionComparisons = BuildTranscriptionComparisons(
                    referenceTranscription,
                    scoredLabels.SpeakerTurns.Where(turn => IsTargetSpeaker(turn.Speaker, scoredLabels)).ToArray(),
                    targetTranscription,
                    targetTurns,
                    profile);
            }
        }

        var passed = errors.Count == 0 && stages.Values.All(stage => stage.Passed);
        return new M7CaseEvaluation
        {
            CaseId = validationCase.CaseId,
            Split = validationCase.Split,
            EvaluationMode = validationCase.EvaluationMode,
            Passed = passed,
            RunDirectory = runDirectory,
            Errors = errors,
            Stages = stages,
            ArtifactSha256 = artifactSha256,
            Review = labels is null
                ? null
                : new M7CaseReview
                {
                    AudioPath = File.Exists(artifactPaths.ExtractedAudio) ? artifactPaths.ExtractedAudio : sourcePath,
                    ExcludedIntervals = labels.ExcludedIntervals,
                    Diarization = diarizationDiagnostics,
                    TranscriptionComparisons = transcriptionComparisons,
                },
        };
    }

    private static M7StageEvaluation EvaluatePersistence(
        M7ValidationProfile profile,
        string sourcePath,
        string runDirectory,
        M7ResolvedArtifacts artifacts,
        ICollection<string> errors)
    {
        var metrics = new List<M7MetricResult>();
        AddFileMetric(metrics, errors, "source_audio_present", sourcePath, profile.Persistence.RequireSourceAudio);
        AddFileMetric(metrics, errors, "extracted_audio_present", artifacts.ExtractedAudio, profile.Persistence.RequireExtractedAudio);
        AddFileMetric(metrics, errors, "vad_result_present", artifacts.Vad, true);
        AddFileMetric(metrics, errors, "diarization_result_present", artifacts.Diarization, true);
        AddFileMetric(metrics, errors, "speaker_matches_result_present", artifacts.SpeakerMatches, true);
        AddFileMetric(metrics, errors, "transcription_result_present", artifacts.Transcription, true);
        AddFileMetric(metrics, errors, "database_present", artifacts.Database, profile.Persistence.RequireDatabase);
        if (profile.ArtifactLineage.RequireSingleRun)
        {
            var outsideRun = artifacts.NamedPaths
                .Where(item => !IsPathWithin(runDirectory, item.Value))
                .Select(item => item.Key)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var passed = outsideRun.Length == 0;
            if (!passed)
            {
                errors.Add(
                    $"Single-run artifact lineage was required, but these artifacts resolve outside the run directory: " +
                    string.Join(", ", outsideRun));
            }
            metrics.Add(new M7MetricResult
            {
                Name = "single_run_artifact_lineage",
                Comparison = "all_within_run_directory",
                Passed = passed,
                Details = passed ? runDirectory : string.Join(", ", outsideRun),
            });
        }
        return new M7StageEvaluation { Passed = metrics.All(metric => metric.Passed), Metrics = metrics };
    }

    private static void AddFileMetric(
        ICollection<M7MetricResult> metrics,
        ICollection<string> errors,
        string name,
        string path,
        bool required)
    {
        if (!required)
            return;
        var present = File.Exists(path) && new FileInfo(path).Length > 0;
        if (!present)
            errors.Add($"Required artifact was not found or was empty: {path}");
        metrics.Add(new M7MetricResult
        {
            Name = name,
            Comparison = "present",
            Passed = present,
            Details = path,
        });
    }

    private static M7StageEvaluation EvaluateVad(
        M7ReferenceLabels labels,
        IReadOnlyList<SpeechInterval> predicted,
        M7VadRules rules)
    {
        var reference = ToIntervals(labels.SpeechIntervals);
        var actual = ToIntervals(predicted);
        var referenceDuration = UnionDuration(reference);
        var actualDuration = UnionDuration(actual);
        var overlap = OverlapDuration(reference, actual);
        var recall = referenceDuration == 0 ? 0 : overlap / referenceDuration;
        var precision = actualDuration == 0 ? 0 : overlap / actualDuration;
        return Stage(
            AtLeast("speech_recall", recall, rules.SpeechRecallMin),
            AtLeast("speech_precision", precision, rules.SpeechPrecisionMin));
    }

    private static M7StageEvaluation EvaluateTargetActivity(
        M7ReferenceLabels labels,
        IReadOnlyList<SpeakerTurn> predictedTargetTurns,
        M7TargetExtractionRules rules)
    {
        var targetTurns = labels.SpeakerTurns.Where(turn => IsTargetSpeaker(turn.Speaker, labels)).ToArray();
        var reference = targetTurns.Length > 0
            ? targetTurns.Select(turn => new Interval(turn.StartSeconds, turn.EndSeconds)).ToArray()
            : ToIntervals(labels.SpeechIntervals);
        var actual = predictedTargetTurns
            .Select(turn => new Interval(turn.StartSeconds, turn.EndSeconds))
            .ToArray();
        var referenceDuration = UnionDuration(reference);
        var actualDuration = UnionDuration(actual);
        var overlap = OverlapDuration(reference, actual);
        var recall = referenceDuration == 0 ? 0 : overlap / referenceDuration;
        var precision = actualDuration == 0 ? 0 : overlap / actualDuration;
        return Stage(
            AtLeast("target_activity_recall", recall, rules.ActivityRecallMin),
            AtLeast("target_activity_precision", precision, rules.ActivityPrecisionMin));
    }

    private static IReadOnlyList<SpeakerTurn> SelectTargetTurns(
        IReadOnlyList<SpeakerTurn> turns,
        IReadOnlyList<SpeakerMatch> matches)
    {
        var targetIds = matches.Where(match => match.IsMatch)
            .Select(match => match.SegmentId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return turns.Where(turn => targetIds.Contains(turn.Id)).ToArray();
    }

    private static IReadOnlyList<TranscriptSegment> SelectTargetTranscription(M7ReferenceLabels labels)
    {
        if (string.Equals(labels.LabelScope, M7LabelScopes.TargetSpeaker, StringComparison.OrdinalIgnoreCase))
            return labels.TranscriptSegments;
        var targetTurns = labels.SpeakerTurns.Where(turn => IsTargetSpeaker(turn.Speaker, labels)).ToArray();
        return SelectTranscriptionForTurns(labels.TranscriptSegments, targetTurns);
    }

    private static IReadOnlyList<TranscriptSegment> SelectTranscriptionForTurns(
        IReadOnlyList<TranscriptSegment> segments,
        IReadOnlyList<SpeakerTurn> turns) =>
        segments.Where(segment => turns.Any(turn =>
                Math.Min(segment.EndSeconds, turn.EndSeconds) > Math.Max(segment.StartSeconds, turn.StartSeconds)))
            .ToArray();

    private static bool IsTargetSpeaker(string speaker, M7ReferenceLabels labels) =>
        string.Equals(speaker, labels.TargetSpeaker, StringComparison.OrdinalIgnoreCase);

    private static M7DiarizationEvaluation EvaluateDiarization(
        M7ReferenceLabels labels,
        IReadOnlyList<SpeakerTurn> predicted,
        M7ValidationProfile profile)
    {
        IReadOnlyList<LabeledInterval> reference = labels.SpeakerTurns
            .Select(turn => new LabeledInterval(turn.StartSeconds, turn.EndSeconds, turn.Speaker))
            .ToArray();
        IReadOnlyList<LabeledInterval> actual = predicted
            .Select(turn => new LabeledInterval(turn.StartSeconds, turn.EndSeconds, turn.Speaker))
            .ToArray();
        var overlapExclusions = profile.Diarization.ExcludeOverlappingSpeech
            ? FindSpeakerOverlapIntervals(reference)
            : Array.Empty<Interval>();
        var boundaryCollarExclusions = FindSpeakerBoundaryCollarIntervals(
            reference,
            profile.SpeakerTimeToleranceSeconds,
            labels.DurationSeconds);
        var scoringExclusions = MergeIntervals(overlapExclusions.Concat(boundaryCollarExclusions));
        reference = ClipLabeledIntervals(reference, scoringExclusions);
        actual = ClipLabeledIntervals(actual, scoringExclusions);
        var mapping = BuildSpeakerMapping(reference, actual);
        var missed = 0.0;
        var falseAlarm = 0.0;
        var confusion = 0.0;
        var errorSegments = new List<M7DiarizationErrorSegment>();
        var slices = Timeline(
            reference.Select(item => new Interval(item.Start, item.End)),
            actual.Select(item => new Interval(item.Start, item.End)));
        var referenceDuration = 0.0;
        foreach (var slice in slices)
        {
            var referenceSpeakers = reference.Where(item => item.Contains(slice.Midpoint)).Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var actualSpeakers = actual.Where(item => item.Contains(slice.Midpoint)).Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            referenceDuration += referenceSpeakers.Length * slice.Duration;
            var mappedSpeakers = MapSpeakers(actualSpeakers, mapping);
            var correct = mappedSpeakers.Intersect(referenceSpeakers, StringComparer.OrdinalIgnoreCase).Count();
            var missedCount = Math.Max(0, referenceSpeakers.Length - actualSpeakers.Length);
            var falseAlarmCount = Math.Max(0, actualSpeakers.Length - referenceSpeakers.Length);
            var confusionCount = Math.Max(0, Math.Min(referenceSpeakers.Length, actualSpeakers.Length) - correct);

            if (missedCount > 0)
            {
                missed += missedCount * slice.Duration;
                AddDiarizationError(errorSegments, "missed_speech", slice, referenceSpeakers, actualSpeakers, mappedSpeakers);
            }
            if (falseAlarmCount > 0)
            {
                falseAlarm += falseAlarmCount * slice.Duration;
                AddDiarizationError(errorSegments, "false_alarm", slice, referenceSpeakers, actualSpeakers, mappedSpeakers);
            }
            if (confusionCount > 0)
            {
                confusion += confusionCount * slice.Duration;
                AddDiarizationError(errorSegments, "speaker_confusion", slice, referenceSpeakers, actualSpeakers, mappedSpeakers);
            }
        }

        var der = referenceDuration == 0 ? 1 : (missed + falseAlarm + confusion) / referenceDuration;
        var referenceCount = reference.Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var actualCount = actual.Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var matchedReferenceSpeakers = mapping.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unmatchedReferenceSpeakers = reference.Select(item => item.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(speaker => !matchedReferenceSpeakers.Contains(speaker))
            .OrderBy(speaker => speaker, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var unmatchedPredictedSpeakers = actual.Select(item => item.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(speaker => !mapping.ContainsKey(speaker))
            .OrderBy(speaker => speaker, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var metrics = new List<M7MetricResult>
        {
            AtMost("diarization_error_rate", der, profile.Diarization.DerMax),
        };
        if (profile.Diarization.SpeakerCountMustMatch)
        {
            metrics.Add(new M7MetricResult
            {
                Name = "speaker_count_matches",
                Comparison = "equal",
                Passed = referenceCount == actualCount,
                Details = $"reference={referenceCount}, predicted={actualCount}",
            });
        }
        var stage = new M7StageEvaluation { Passed = metrics.All(metric => metric.Passed), Metrics = metrics };
        return new M7DiarizationEvaluation(
            stage,
            new M7DiarizationDiagnostics
            {
                ExcludedTimelineSeconds = UnionDuration(ToIntervals(labels.ExcludedIntervals)),
                ExcludedOverlapTimelineSeconds = UnionDuration(overlapExclusions),
                ExcludedBoundaryCollarTimelineSeconds = UnionDuration(boundaryCollarExclusions),
                ReferenceTimelineSeconds = referenceDuration,
                MissedSpeakerSeconds = missed,
                FalseAlarmSpeakerSeconds = falseAlarm,
                ConfusionSpeakerSeconds = confusion,
                MissedSpeakerRate = Divide(missed, referenceDuration),
                FalseAlarmSpeakerRate = Divide(falseAlarm, referenceDuration),
                ConfusionSpeakerRate = Divide(confusion, referenceDuration),
                ReferenceSpeakerCount = referenceCount,
                PredictedSpeakerCount = actualCount,
                MatchedSpeakerCount = matchedReferenceSpeakers.Count,
                UnmatchedReferenceSpeakers = unmatchedReferenceSpeakers,
                UnmatchedPredictedSpeakers = unmatchedPredictedSpeakers,
                SpeakerMappings = CreateSpeakerMappings(reference, actual, mapping),
                ErrorSegments = errorSegments,
            });
    }

    private static M7StageEvaluation EvaluateSpeakerIdentification(
        M7ReferenceLabels labels,
        IReadOnlyList<SpeakerTurn> predictedTurns,
        IReadOnlyList<SpeakerMatch> matches,
        M7ValidationProfile profile)
    {
        var matchById = matches.ToDictionary(match => match.SegmentId, StringComparer.OrdinalIgnoreCase);
        var usedMatchIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matchedTurnByReference = new Dictionary<int, SpeakerTurn>();
        var usedReferenceIndices = new HashSet<int>();
        var usedTurnIndices = new HashSet<int>();
        var candidates = labels.SpeakerTurns
            .SelectMany((reference, referenceIndex) => predictedTurns.Select((turn, turnIndex) => new
            {
                ReferenceIndex = referenceIndex,
                TurnIndex = turnIndex,
                Turn = turn,
                Iou = BoundaryTolerantIoU(
                    reference.StartSeconds,
                    reference.EndSeconds,
                    turn.StartSeconds,
                    turn.EndSeconds,
                    profile.SpeakerTimeToleranceSeconds),
            }))
            .Where(candidate => candidate.Iou >= profile.IntervalIouMatchThreshold)
            .OrderByDescending(candidate => candidate.Iou)
            .ThenBy(candidate => candidate.ReferenceIndex)
            .ThenBy(candidate => candidate.TurnIndex);
        foreach (var candidate in candidates)
        {
            if (usedReferenceIndices.Contains(candidate.ReferenceIndex) || usedTurnIndices.Contains(candidate.TurnIndex))
                continue;
            usedReferenceIndices.Add(candidate.ReferenceIndex);
            usedTurnIndices.Add(candidate.TurnIndex);
            matchedTurnByReference[candidate.ReferenceIndex] = candidate.Turn;
        }
        var truePositive = 0;
        var falsePositive = 0;
        var falseNegative = 0;

        for (var referenceIndex = 0; referenceIndex < labels.SpeakerTurns.Count; referenceIndex++)
        {
            var reference = labels.SpeakerTurns[referenceIndex];
            SpeakerMatch? match = null;
            var hasPrediction = matchedTurnByReference.TryGetValue(referenceIndex, out var matchedTurn) &&
                                matchById.TryGetValue(matchedTurn.Id, out match);
            if (hasPrediction)
                usedMatchIds.Add(matchedTurn!.Id);
            var referenceIsTarget = string.Equals(reference.Speaker, labels.TargetSpeaker, StringComparison.OrdinalIgnoreCase);
            var predictedIsTarget = hasPrediction && match!.IsMatch;
            if (referenceIsTarget)
            {
                if (predictedIsTarget)
                    truePositive++;
                else
                    falseNegative++;
            }
            else if (predictedIsTarget)
            {
                falsePositive++;
            }
        }

        foreach (var match in matches.Where(item => item.IsMatch && !usedMatchIds.Contains(item.SegmentId)))
            falsePositive++;

        var precision = truePositive + falsePositive == 0 ? 0 : truePositive / (double)(truePositive + falsePositive);
        var recall = truePositive + falseNegative == 0 ? 0 : truePositive / (double)(truePositive + falseNegative);
        return Stage(
            AtLeast("speaker_match_precision", precision, profile.SpeakerIdentification.PrecisionMin,
                $"tp={truePositive}, fp={falsePositive}"),
            AtLeast("speaker_match_recall", recall, profile.SpeakerIdentification.RecallMin,
                $"tp={truePositive}, fn={falseNegative}"));
    }

    private static M7StageEvaluation EvaluateTranscription(
        IReadOnlyList<TranscriptSegment> referenceSegments,
        IReadOnlyList<TranscriptSegment> predicted,
        M7ValidationProfile profile)
    {
        if (referenceSegments.Count == 0)
        {
            return new M7StageEvaluation
            {
                Passed = false,
                Metrics = new[]
                {
                    new M7MetricResult
                    {
                        Name = "reference_transcript_present",
                        Comparison = "present",
                        Passed = false,
                        Details = "At least one reference transcript segment is required.",
                    },
                },
            };
        }

        var orderedReference = referenceSegments.OrderBy(item => item.StartSeconds).ThenBy(item => item.EndSeconds).ToArray();
        var orderedPredicted = predicted.OrderBy(item => item.StartSeconds).ThenBy(item => item.EndSeconds).ToArray();
        var referenceText = string.Concat(orderedReference.Select(item => NormalizeText(item.Text, profile.Transcription)));
        var predictedText = string.Concat(orderedPredicted.Select(item => NormalizeText(item.Text, profile.Transcription)));
        var cer = referenceText.Length == 0 ? 1 : LevenshteinDistance(referenceText, predictedText) / (double)referenceText.Length;

        var assignments = AssignPredictionsToReferences(orderedReference, orderedPredicted, profile.SpeakerTimeToleranceSeconds);
        var timeConstrainedDistance = 0;
        var totalReferenceCharacters = 0;
        var empty = 0;
        for (var referenceIndex = 0; referenceIndex < orderedReference.Length; referenceIndex++)
        {
            var referenceItemText = NormalizeText(orderedReference[referenceIndex].Text, profile.Transcription);
            var predictedItemText = string.Concat(assignments.ByReference[referenceIndex]
                .Select(index => orderedPredicted[index])
                .OrderBy(item => item.StartSeconds)
                .Select(item => NormalizeText(item.Text, profile.Transcription)));
            if (predictedItemText.Length == 0)
                empty++;
            totalReferenceCharacters += referenceItemText.Length;
            timeConstrainedDistance += LevenshteinDistance(referenceItemText, predictedItemText);
        }

        var timeConstrainedCer = totalReferenceCharacters == 0
            ? 1
            : timeConstrainedDistance / (double)totalReferenceCharacters;
        var emptyRate = empty / (double)orderedReference.Length;
        return Stage(
            AtMost("character_error_rate", cer, profile.Transcription.CharacterErrorRateMax,
                "Chronological concatenated CER; independent of segment boundaries."),
            AtMost(
                "time_constrained_character_error_rate",
                timeConstrainedCer,
                profile.Transcription.TimeConstrainedCharacterErrorRateMax,
                $"Each prediction is assigned once to its best temporal reference within a {profile.SpeakerTimeToleranceSeconds:0.###}s tolerance."),
            AtMost("empty_transcript_rate", emptyRate, profile.Transcription.EmptyTranscriptRateMax));
    }

    private static IReadOnlyList<M7TranscriptionComparison> BuildTranscriptionComparisons(
        IReadOnlyList<TranscriptSegment> referenceSegments,
        IReadOnlyList<SpeakerTurn> referenceTurns,
        IReadOnlyList<TranscriptSegment> predicted,
        IReadOnlyList<SpeakerTurn>? predictedTurns,
        M7ValidationProfile profile)
    {
        var comparisons = new List<M7TranscriptionComparison>();
        var orderedReference = referenceSegments.OrderBy(item => item.StartSeconds).ThenBy(item => item.EndSeconds).ToArray();
        var orderedPredicted = predicted.OrderBy(item => item.StartSeconds).ThenBy(item => item.EndSeconds).ToArray();
        var assignments = AssignPredictionsToReferences(orderedReference, orderedPredicted, profile.SpeakerTimeToleranceSeconds);
        for (var referenceIndex = 0; referenceIndex < orderedReference.Length; referenceIndex++)
        {
            var reference = orderedReference[referenceIndex];
            var assigned = assignments.ByReference[referenceIndex]
                .Select(index => orderedPredicted[index])
                .OrderBy(item => item.StartSeconds)
                .ToArray();
            var matched = assigned.Length > 0;
            var predictedStart = matched ? assigned.Min(item => item.StartSeconds) : (double?)null;
            var predictedEnd = matched ? assigned.Max(item => item.EndSeconds) : (double?)null;
            var start = matched ? Math.Min(reference.StartSeconds, predictedStart!.Value) : reference.StartSeconds;
            var end = matched ? Math.Max(reference.EndSeconds, predictedEnd!.Value) : reference.EndSeconds;
            comparisons.Add(new M7TranscriptionComparison
            {
                Id = $"reference-{referenceIndex + 1:D5}",
                Status = matched ? "matched" : "missing_prediction",
                StartSeconds = start,
                EndSeconds = end,
                PredictedStartSeconds = predictedStart,
                PredictedEndSeconds = predictedEnd,
                ReferenceStartSeconds = reference.StartSeconds,
                ReferenceEndSeconds = reference.EndSeconds,
                PredictedText = matched ? string.Concat(assigned.Select(item => item.Text)) : null,
                ReferenceText = reference.Text,
                PredictedSpeaker = matched && predictedTurns is not null
                    ? FindBestSpeaker(predictedTurns, predictedStart!.Value, predictedEnd!.Value)
                    : null,
                ReferenceSpeaker = FindBestSpeaker(referenceTurns, reference.StartSeconds, reference.EndSeconds),
                IntervalIou = matched
                    ? TolerantIoU(
                        reference.StartSeconds,
                        reference.EndSeconds,
                        predictedStart!.Value,
                        predictedEnd!.Value,
                        profile.SpeakerTimeToleranceSeconds)
                    : null,
            });
        }

        for (var predictedIndex = 0; predictedIndex < orderedPredicted.Length; predictedIndex++)
        {
            if (assignments.UsedPredictions.Contains(predictedIndex))
                continue;
            var segment = orderedPredicted[predictedIndex];
            comparisons.Add(new M7TranscriptionComparison
            {
                Id = $"prediction-{predictedIndex + 1:D5}",
                Status = "unexpected_prediction",
                StartSeconds = segment.StartSeconds,
                EndSeconds = segment.EndSeconds,
                PredictedStartSeconds = segment.StartSeconds,
                PredictedEndSeconds = segment.EndSeconds,
                PredictedText = segment.Text,
                PredictedSpeaker = predictedTurns is null
                    ? null
                    : FindBestSpeaker(predictedTurns, segment.StartSeconds, segment.EndSeconds),
            });
        }

        return comparisons.OrderBy(item => item.StartSeconds).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    private static M7TranscriptAssignments AssignPredictionsToReferences(
        IReadOnlyList<TranscriptSegment> references,
        IReadOnlyList<TranscriptSegment> predictions,
        double toleranceSeconds)
    {
        var byReference = Enumerable.Range(0, references.Count)
            .Select(_ => new List<int>())
            .ToArray();
        var used = new HashSet<int>();
        for (var predictionIndex = 0; predictionIndex < predictions.Count; predictionIndex++)
        {
            var prediction = predictions[predictionIndex];
            var bestReference = -1;
            var bestScore = 0.0;
            for (var referenceIndex = 0; referenceIndex < references.Count; referenceIndex++)
            {
                var reference = references[referenceIndex];
                var score = TolerantIoU(
                    reference.StartSeconds,
                    reference.EndSeconds,
                    prediction.StartSeconds,
                    prediction.EndSeconds,
                    toleranceSeconds);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestReference = referenceIndex;
                }
            }

            if (bestReference < 0)
                continue;
            byReference[bestReference].Add(predictionIndex);
            used.Add(predictionIndex);
        }
        return new M7TranscriptAssignments(byReference, used);
    }

    private static string? FindBestSpeaker(
        IReadOnlyList<SpeakerTurn> turns,
        double startSeconds,
        double endSeconds)
    {
        var best = turns
            .Select(turn => (turn.Speaker, Overlap: Math.Max(
                0,
                Math.Min(endSeconds, turn.EndSeconds) - Math.Max(startSeconds, turn.StartSeconds))))
            .OrderByDescending(item => item.Overlap)
            .FirstOrDefault();
        return best.Overlap > 0 ? best.Speaker : null;
    }

    private static IReadOnlyList<string> MapSpeakers(
        IEnumerable<string> speakers,
        IReadOnlyDictionary<string, string> mapping) =>
        speakers
            .Select(speaker => mapping.TryGetValue(speaker, out var mapped) ? mapped : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(speaker => speaker, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<M7SpeakerMapping> CreateSpeakerMappings(
        IReadOnlyList<LabeledInterval> reference,
        IReadOnlyList<LabeledInterval> actual,
        IReadOnlyDictionary<string, string> mapping) =>
        actual
            .Select(item => item.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(label => label, StringComparer.OrdinalIgnoreCase)
            .Select(actualSpeaker =>
            {
                mapping.TryGetValue(actualSpeaker, out var referenceSpeaker);
                var overlap = string.IsNullOrWhiteSpace(referenceSpeaker)
                    ? 0
                    : actual.Where(item => string.Equals(item.Label, actualSpeaker, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(actualItem => reference.Where(referenceItem =>
                            string.Equals(referenceItem.Label, referenceSpeaker, StringComparison.OrdinalIgnoreCase))
                            .Select(referenceItem => Math.Max(
                                0,
                                Math.Min(actualItem.End, referenceItem.End) - Math.Max(actualItem.Start, referenceItem.Start))))
                        .Sum();
                return new M7SpeakerMapping
                {
                    PredictedSpeaker = actualSpeaker,
                    ReferenceSpeaker = referenceSpeaker,
                    OverlapSeconds = overlap,
                };
            })
            .ToArray();

    private static void AddDiarizationError(
        IList<M7DiarizationErrorSegment> errors,
        string errorType,
        TimelineSlice slice,
        IReadOnlyList<string> referenceSpeakers,
        IReadOnlyList<string> predictedSpeakers,
        IReadOnlyList<string> mappedPredictedSpeakers)
    {
        var orderedReference = referenceSpeakers.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        var orderedPredicted = predictedSpeakers.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        var orderedMapped = mappedPredictedSpeakers.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
        var previous = errors.LastOrDefault();
        if (previous is not null &&
            previous.ErrorType == errorType &&
            Math.Abs(previous.EndSeconds - slice.Start) < 0.000_001 &&
            slice.End - previous.StartSeconds <= 30 &&
            previous.ReferenceSpeakers.SequenceEqual(orderedReference, StringComparer.OrdinalIgnoreCase) &&
            previous.PredictedSpeakers.SequenceEqual(orderedPredicted, StringComparer.OrdinalIgnoreCase) &&
            previous.MappedPredictedSpeakers.SequenceEqual(orderedMapped, StringComparer.OrdinalIgnoreCase))
        {
            errors[^1] = previous with { EndSeconds = slice.End };
            return;
        }

        errors.Add(new M7DiarizationErrorSegment
        {
            Id = $"diarization-{errors.Count + 1:D5}",
            ErrorType = errorType,
            StartSeconds = slice.Start,
            EndSeconds = slice.End,
            ReferenceSpeakers = orderedReference,
            PredictedSpeakers = orderedPredicted,
            MappedPredictedSpeakers = orderedMapped,
        });
    }

    private static double Divide(double numerator, double denominator) => denominator <= 0 ? 0 : numerator / denominator;

    private static M7StageEvaluation Stage(params M7MetricResult[] metrics) => new()
    {
        Passed = metrics.All(metric => metric.Passed),
        Metrics = metrics,
    };

    private static M7MetricResult AtLeast(string name, double value, double limit, string? details = null) => new()
    {
        Name = name,
        Value = value,
        Limit = limit,
        Comparison = ">=",
        Passed = value >= limit,
        Details = details,
    };

    private static M7MetricResult AtMost(string name, double value, double limit, string? details = null) => new()
    {
        Name = name,
        Value = value,
        Limit = limit,
        Comparison = "<=",
        Passed = value <= limit,
        Details = details,
    };

    private static void ValidateLabels(M7ValidationCase validationCase, M7ReferenceLabels labels, ICollection<string> errors)
    {
        if (!string.Equals(validationCase.CaseId, labels.CaseId, StringComparison.Ordinal))
            errors.Add($"Label case ID '{labels.CaseId}' does not match manifest case ID '{validationCase.CaseId}'.");
        if (labels.DurationSeconds <= 0 || double.IsNaN(labels.DurationSeconds) || double.IsInfinity(labels.DurationSeconds))
            errors.Add("Reference duration must be a finite positive value.");
        if (string.IsNullOrWhiteSpace(labels.TargetSpeaker))
            errors.Add("Reference target speaker is required.");
        if (!string.Equals(labels.LabelScope, M7LabelScopes.FullSpeakers, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(labels.LabelScope, M7LabelScopes.TargetSpeaker, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(
                $"Unsupported label scope '{labels.LabelScope}'. Expected '{M7LabelScopes.FullSpeakers}' or " +
                $"'{M7LabelScopes.TargetSpeaker}'.");
        }
        if (IsEvaluationMode(validationCase.EvaluationMode, M7EvaluationModes.FullDiarization) &&
            !string.Equals(labels.LabelScope, M7LabelScopes.FullSpeakers, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("Full-diarization evaluation requires labels with scope 'full_speakers'.");
        }
        if (labels.SpeechIntervals.Count == 0)
            errors.Add("At least one reference speech interval is required.");
        if (IsEvaluationMode(validationCase.EvaluationMode, M7EvaluationModes.TargetExtraction) &&
            !labels.SpeakerTurns.Any(turn => IsTargetSpeaker(turn.Speaker, labels)))
        {
            errors.Add("Target-extraction evaluation requires at least one target-speaker reference turn.");
        }
        ValidateIntervals(labels.SpeechIntervals.Select(item => new Interval(item.StartSeconds, item.EndSeconds)), "speech interval", errors, labels.DurationSeconds);
        ValidateIntervals(labels.SpeakerTurns.Select(item => new Interval(item.StartSeconds, item.EndSeconds)), "speaker turn", errors, labels.DurationSeconds);
        ValidateIntervals(labels.TranscriptSegments.Select(item => new Interval(item.StartSeconds, item.EndSeconds)), "transcript segment", errors, labels.DurationSeconds);
        ValidateIntervals(labels.ExcludedIntervals.Select(item => new Interval(item.StartSeconds, item.EndSeconds)), "excluded interval", errors, labels.DurationSeconds);
        ValidateExcludedIntervals(labels, errors);
    }

    private static void ValidateExcludedIntervals(M7ReferenceLabels labels, ICollection<string> errors)
    {
        var exclusions = labels.ExcludedIntervals
            .Select(item => (Item: item, Interval: new Interval(item.StartSeconds, item.EndSeconds)))
            .ToArray();
        foreach (var exclusion in exclusions)
        {
            if (string.IsNullOrWhiteSpace(exclusion.Item.Id))
                errors.Add("Each excluded interval requires an ID.");
        }
        if (exclusions.Select(item => item.Item.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != exclusions.Length)
            errors.Add("Excluded interval IDs must be unique within a case.");

        var labeled = labels.SpeechIntervals.Select(item => new Interval(item.StartSeconds, item.EndSeconds))
            .Concat(labels.SpeakerTurns.Select(item => new Interval(item.StartSeconds, item.EndSeconds)))
            .Concat(labels.TranscriptSegments.Select(item => new Interval(item.StartSeconds, item.EndSeconds)));
        foreach (var exclusion in exclusions)
        {
            if (labeled.Any(item => Math.Min(item.End, exclusion.Interval.End) > Math.Max(item.Start, exclusion.Interval.Start)))
                errors.Add($"Excluded interval '{exclusion.Item.Id}' overlaps labeled reference content.");
        }
    }

    private static void ValidateIntervals(IEnumerable<Interval> values, string name, ICollection<string> errors, double duration)
    {
        var index = 0;
        foreach (var value in values)
        {
            if (value.Start < 0 || value.End <= value.Start || value.End > duration ||
                double.IsNaN(value.Start) || double.IsNaN(value.End) ||
                double.IsInfinity(value.Start) || double.IsInfinity(value.End))
            {
                errors.Add($"Invalid {name} at index {index}: [{value.Start}, {value.End}].");
            }
            index++;
        }
    }

    private static void ValidateProfile(M7ValidationProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ProfileId))
            throw new InvalidDataException("M7 profile ID is required.");
        if (profile.Version <= 0)
            throw new InvalidDataException("M7 profile version must be positive.");
        if (profile.IntervalIouMatchThreshold is <= 0 or > 1)
            throw new InvalidDataException("M7 interval IoU threshold must be greater than 0 and no greater than 1.");
        if (profile.SpeakerTimeToleranceSeconds < 0)
            throw new InvalidDataException("M7 speaker time tolerance cannot be negative.");
        ValidateRate(profile.Vad.SpeechRecallMin, "VAD speech recall minimum");
        ValidateRate(profile.Vad.SpeechPrecisionMin, "VAD speech precision minimum");
        ValidateRate(profile.Diarization.DerMax, "diarization DER maximum");
        ValidateRate(profile.SpeakerIdentification.PrecisionMin, "speaker-identification precision minimum");
        ValidateRate(profile.SpeakerIdentification.RecallMin, "speaker-identification recall minimum");
        ValidateRate(profile.Transcription.CharacterErrorRateMax, "transcription CER maximum");
        ValidateRate(
            profile.Transcription.TimeConstrainedCharacterErrorRateMax,
            "time-constrained transcription CER maximum");
        ValidateRate(profile.Transcription.EmptyTranscriptRateMax, "empty-transcript-rate maximum");
        ValidateRate(profile.TargetExtraction.ActivityPrecisionMin, "target-activity precision minimum");
        ValidateRate(profile.TargetExtraction.ActivityRecallMin, "target-activity recall minimum");
    }

    private static void ValidateRate(double value, string name)
    {
        if (value is < 0 or > 1 || double.IsNaN(value) || double.IsInfinity(value))
            throw new InvalidDataException($"The {name} must be between 0 and 1.");
    }

    private static bool IsEvaluationMode(string actual, string expected) =>
        string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

    private static async Task<T?> ReadRequiredJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<T>?> ReadArrayAsync<T>(
        string path,
        string name,
        ICollection<string> errors,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            errors.Add($"The {name} result was not found: {path}");
            return null;
        }
        try
        {
            await using var stream = File.OpenRead(path);
            var values = await JsonSerializer.DeserializeAsync<T[]>(
                stream,
                PersistedArtifactJsonOptions,
                cancellationToken).ConfigureAwait(false);
            if (values is null)
                errors.Add($"The {name} result did not contain a JSON array: {path}");
            return values;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            errors.Add($"The {name} result could not be read: {exception.Message}");
            return null;
        }
    }

    private static string ResolvePath(string root, string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));

    private static bool IsPathWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) &&
               !relative.Equals("..", StringComparison.Ordinal) &&
               !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
               !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static async Task<IReadOnlyDictionary<string, string>> ComputeArtifactHashesAsync(
        M7ResolvedArtifacts artifacts,
        CancellationToken cancellationToken)
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var artifact in artifacts.NamedPaths)
        {
            if (File.Exists(artifact.Value) && new FileInfo(artifact.Value).Length > 0)
                hashes[artifact.Key] = await ComputeSha256Async(artifact.Value, cancellationToken).ConfigureAwait(false);
        }
        return hashes;
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task WriteJsonAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteMarkdownReportAsync(
        string path,
        M7EvaluationReport report,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder()
            .AppendLine("# M7 Validation Report")
            .AppendLine()
            .AppendLine($"- Validation set: `{report.ValidationSetId}`")
            .AppendLine($"- Profile: `{report.ProfileId}` version `{report.ProfileVersion}`")
            .AppendLine($"- Evaluated: `{report.EvaluatedAt:O}`")
            .AppendLine($"- Result: **{(report.Passed ? "passed" : "failed")}**")
            .AppendLine()
            .AppendLine("| Case | Split / mode | Result | Errors |")
            .AppendLine("|---|---|---|---:|");
        foreach (var item in report.Cases)
        {
            builder.Append('|')
                .Append(item.CaseId).Append('|')
                .Append(item.Split).Append(" / ").Append(item.EvaluationMode).Append('|')
                .Append(item.Passed ? "passed" : "failed").Append('|')
                .Append(item.Errors.Count.ToString(CultureInfo.InvariantCulture)).AppendLine("|");
        }
        await File.WriteAllTextAsync(path, builder.ToString(), Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<Interval> ToIntervals(IEnumerable<SpeechInterval> values) =>
        values.Select(value => new Interval(value.StartSeconds, value.EndSeconds)).ToArray();

    private static IReadOnlyList<Interval> ToIntervals(IEnumerable<M7ExcludedInterval> values) =>
        values.Select(value => new Interval(value.StartSeconds, value.EndSeconds)).ToArray();

    private static IReadOnlyList<SpeechInterval> ClipSpeechIntervals(
        IEnumerable<SpeechInterval> values,
        IReadOnlyList<Interval> exclusions) =>
        values.SelectMany(value => Subtract(new Interval(value.StartSeconds, value.EndSeconds), exclusions)
                .Select(interval => value with { StartSeconds = interval.Start, EndSeconds = interval.End }))
            .ToArray();

    private static IReadOnlyList<SpeakerTurn> ClipSpeakerTurns(
        IEnumerable<SpeakerTurn> values,
        IReadOnlyList<Interval> exclusions) =>
        values.SelectMany(value => Subtract(new Interval(value.StartSeconds, value.EndSeconds), exclusions)
                .Select(interval => value with { StartSeconds = interval.Start, EndSeconds = interval.End }))
            .ToArray();

    private static IReadOnlyList<TranscriptSegment> ClipTranscriptSegments(
        IEnumerable<TranscriptSegment> values,
        IReadOnlyList<Interval> exclusions) =>
        values.SelectMany(value => Subtract(new Interval(value.StartSeconds, value.EndSeconds), exclusions)
                .Select(interval => value with { StartSeconds = interval.Start, EndSeconds = interval.End }))
            .ToArray();

    private static IReadOnlyList<LabeledInterval> ClipLabeledIntervals(
        IEnumerable<LabeledInterval> values,
        IReadOnlyList<Interval> exclusions) =>
        values.SelectMany(value => Subtract(new Interval(value.Start, value.End), exclusions)
                .Select(interval => new LabeledInterval(interval.Start, interval.End, value.Label)))
            .ToArray();

    private static IReadOnlyList<Interval> FindSpeakerOverlapIntervals(IReadOnlyList<LabeledInterval> reference)
    {
        var intervals = reference.Select(item => new Interval(item.Start, item.End)).ToArray();
        var overlaps = Timeline(intervals, Array.Empty<Interval>())
            .Where(slice => reference.Where(item => item.Contains(slice.Midpoint))
                .Select(item => item.Label)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Skip(1)
                .Any())
            .Select(slice => new Interval(slice.Start, slice.End));
        return MergeIntervals(overlaps);
    }

    private static IReadOnlyList<Interval> FindSpeakerBoundaryCollarIntervals(
        IReadOnlyList<LabeledInterval> reference,
        double toleranceSeconds,
        double durationSeconds)
    {
        if (toleranceSeconds <= 0)
            return Array.Empty<Interval>();
        return MergeIntervals(reference
            .SelectMany(item => new[] { item.Start, item.End })
            .Distinct()
            .Select(boundary => new Interval(
                Math.Max(0, boundary - toleranceSeconds),
                Math.Min(durationSeconds, boundary + toleranceSeconds)))
            .Where(interval => interval.End > interval.Start));
    }

    private static IReadOnlyList<Interval> Subtract(Interval value, IReadOnlyList<Interval> exclusions)
    {
        var remaining = new List<Interval> { value };
        foreach (var exclusion in exclusions)
        {
            var next = new List<Interval>();
            foreach (var interval in remaining)
            {
                if (exclusion.End <= interval.Start || exclusion.Start >= interval.End)
                {
                    next.Add(interval);
                    continue;
                }
                if (exclusion.Start > interval.Start)
                    next.Add(new Interval(interval.Start, Math.Min(exclusion.Start, interval.End)));
                if (exclusion.End < interval.End)
                    next.Add(new Interval(Math.Max(exclusion.End, interval.Start), interval.End));
            }
            remaining = next;
        }
        return remaining;
    }

    private static IReadOnlyList<Interval> MergeIntervals(IEnumerable<Interval> values)
    {
        var ordered = values.OrderBy(item => item.Start).ThenBy(item => item.End).ToArray();
        if (ordered.Length == 0)
            return Array.Empty<Interval>();
        var merged = new List<Interval>();
        var current = ordered[0];
        foreach (var interval in ordered.Skip(1))
        {
            if (interval.Start <= current.End)
            {
                current = new Interval(current.Start, Math.Max(current.End, interval.End));
                continue;
            }
            merged.Add(current);
            current = interval;
        }
        merged.Add(current);
        return merged;
    }

    private static double UnionDuration(IReadOnlyList<Interval> intervals)
    {
        if (intervals.Count == 0)
            return 0;
        var merged = intervals.OrderBy(item => item.Start).ThenBy(item => item.End).ToArray();
        var total = 0.0;
        var start = merged[0].Start;
        var end = merged[0].End;
        foreach (var interval in merged.Skip(1))
        {
            if (interval.Start <= end)
            {
                end = Math.Max(end, interval.End);
                continue;
            }
            total += end - start;
            start = interval.Start;
            end = interval.End;
        }
        return total + end - start;
    }

    private static double OverlapDuration(IReadOnlyList<Interval> left, IReadOnlyList<Interval> right) =>
        Timeline(left, right).Where(slice => left.Any(item => item.Contains(slice.Midpoint)) && right.Any(item => item.Contains(slice.Midpoint)))
            .Sum(slice => slice.Duration);

    private static IReadOnlyList<TimelineSlice> Timeline(
        IEnumerable<Interval> left,
        IEnumerable<Interval> right)
    {
        var points = left.Concat(right)
            .SelectMany(item => new[] { item.Start, item.End })
            .Distinct()
            .OrderBy(value => value)
            .ToArray();
        var slices = new List<TimelineSlice>();
        for (var index = 0; index + 1 < points.Length; index++)
        {
            if (points[index + 1] > points[index])
                slices.Add(new TimelineSlice(points[index], points[index + 1]));
        }
        return slices;
    }

    private static double IoU(double leftStart, double leftEnd, double rightStart, double rightEnd)
    {
        var intersection = Math.Max(0, Math.Min(leftEnd, rightEnd) - Math.Max(leftStart, rightStart));
        var union = Math.Max(leftEnd, rightEnd) - Math.Min(leftStart, rightStart);
        return union <= 0 ? 0 : intersection / union;
    }

    private static double TolerantIoU(
        double leftStart,
        double leftEnd,
        double rightStart,
        double rightEnd,
        double toleranceSeconds) =>
        Math.Max(
            IoU(leftStart, leftEnd, rightStart, rightEnd),
            IoU(
                Math.Max(0, leftStart - toleranceSeconds),
                leftEnd + toleranceSeconds,
                rightStart,
                rightEnd));

    private static double BoundaryTolerantIoU(
        double leftStart,
        double leftEnd,
        double rightStart,
        double rightEnd,
        double toleranceSeconds) =>
        Math.Abs(leftStart - rightStart) <= toleranceSeconds &&
        Math.Abs(leftEnd - rightEnd) <= toleranceSeconds
            ? 1
            : IoU(leftStart, leftEnd, rightStart, rightEnd);

    private static Dictionary<string, string> BuildSpeakerMapping(
        IReadOnlyList<LabeledInterval> reference,
        IReadOnlyList<LabeledInterval> actual)
    {
        var referenceSpeakers = reference.Select(item => item.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var actualSpeakers = actual.Select(item => item.Label)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (referenceSpeakers.Length == 0 || actualSpeakers.Length == 0)
            return mapping;

        var size = Math.Max(referenceSpeakers.Length, actualSpeakers.Length);
        var weights = new double[size, size];
        for (var actualIndex = 0; actualIndex < actualSpeakers.Length; actualIndex++)
        {
            for (var referenceIndex = 0; referenceIndex < referenceSpeakers.Length; referenceIndex++)
            {
                var actualSpeaker = actualSpeakers[actualIndex];
                var referenceSpeaker = referenceSpeakers[referenceIndex];
                weights[actualIndex, referenceIndex] = actual
                    .Where(item => string.Equals(item.Label, actualSpeaker, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(actualItem => reference
                        .Where(referenceItem => string.Equals(
                            referenceItem.Label,
                            referenceSpeaker,
                            StringComparison.OrdinalIgnoreCase))
                        .Select(referenceItem => Math.Max(
                            0,
                            Math.Min(actualItem.End, referenceItem.End) - Math.Max(actualItem.Start, referenceItem.Start))))
                    .Sum();
            }
        }

        var assignment = MaximumWeightAssignment(weights);
        for (var actualIndex = 0; actualIndex < actualSpeakers.Length; actualIndex++)
        {
            var referenceIndex = assignment[actualIndex];
            if (referenceIndex >= 0 &&
                referenceIndex < referenceSpeakers.Length &&
                weights[actualIndex, referenceIndex] > 0)
            {
                mapping[actualSpeakers[actualIndex]] = referenceSpeakers[referenceIndex];
            }
        }
        return mapping;
    }

    private static int[] MaximumWeightAssignment(double[,] weights)
    {
        var size = weights.GetLength(0);
        var maxWeight = 0.0;
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
                maxWeight = Math.Max(maxWeight, weights[row, column]);
        }

        var u = new double[size + 1];
        var v = new double[size + 1];
        var p = new int[size + 1];
        var way = new int[size + 1];
        for (var row = 1; row <= size; row++)
        {
            p[0] = row;
            var column0 = 0;
            var minimum = Enumerable.Repeat(double.PositiveInfinity, size + 1).ToArray();
            var used = new bool[size + 1];
            do
            {
                used[column0] = true;
                var row0 = p[column0];
                var delta = double.PositiveInfinity;
                var column1 = 0;
                for (var column = 1; column <= size; column++)
                {
                    if (used[column])
                        continue;
                    var cost = maxWeight - weights[row0 - 1, column - 1];
                    var current = cost - u[row0] - v[column];
                    if (current < minimum[column])
                    {
                        minimum[column] = current;
                        way[column] = column0;
                    }
                    if (minimum[column] < delta)
                    {
                        delta = minimum[column];
                        column1 = column;
                    }
                }
                for (var column = 0; column <= size; column++)
                {
                    if (used[column])
                    {
                        u[p[column]] += delta;
                        v[column] -= delta;
                    }
                    else
                    {
                        minimum[column] -= delta;
                    }
                }
                column0 = column1;
            }
            while (p[column0] != 0);

            do
            {
                var column1 = way[column0];
                p[column0] = p[column1];
                column0 = column1;
            }
            while (column0 != 0);
        }

        var assignment = Enumerable.Repeat(-1, size).ToArray();
        for (var column = 1; column <= size; column++)
        {
            if (p[column] > 0)
                assignment[p[column] - 1] = column - 1;
        }
        return assignment;
    }

    private static string NormalizeText(string text, M7TranscriptionRules rules)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormC))
        {
            if (rules.IgnoreWhitespace && char.IsWhiteSpace(character))
                continue;
            if (rules.IgnorePunctuation && char.IsPunctuation(character))
                continue;
            builder.Append(character);
        }
        return builder.ToString();
    }

    private static int LevenshteinDistance(string left, string right)
    {
        var previous = Enumerable.Range(0, right.Length + 1).ToArray();
        var current = new int[right.Length + 1];
        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                current[column] = Math.Min(
                    Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + (left[row - 1] == right[column - 1] ? 0 : 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    private readonly record struct Interval(double Start, double End)
    {
        public bool Contains(double point) => point >= Start && point < End;
    }

    private readonly record struct LabeledInterval(double Start, double End, string Label)
    {
        public bool Contains(double point) => point >= Start && point < End;
    }

    private readonly record struct TimelineSlice(double Start, double End)
    {
        public double Duration => End - Start;
        public double Midpoint => (Start + End) / 2;
    }

    private readonly record struct M7DiarizationEvaluation(
        M7StageEvaluation Stage,
        M7DiarizationDiagnostics Diagnostics);

    private readonly record struct M7TranscriptAssignments(
        IReadOnlyList<int>[] ByReference,
        IReadOnlySet<int> UsedPredictions);

    private readonly record struct M7ResolvedArtifacts(
        string ExtractedAudio,
        string Vad,
        string Diarization,
        string SpeakerMatches,
        string Transcription,
        string Database)
    {
        public IReadOnlyDictionary<string, string> NamedPaths => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["extracted_audio"] = ExtractedAudio,
            ["vad"] = Vad,
            ["diarization"] = Diarization,
            ["speaker_matches"] = SpeakerMatches,
            ["transcription"] = Transcription,
            ["database"] = Database,
        };
    }
}
