using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoiceFoundry.Core.Models;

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

        var persistenceMetrics = EvaluatePersistence(profile, sourcePath, artifactPaths, errors);
        stages["persistence"] = persistenceMetrics;

        var vad = await ReadArrayAsync<SpeechInterval>(artifactPaths.Vad, "VAD", errors, cancellationToken).ConfigureAwait(false);
        var diarization = await ReadArrayAsync<SpeakerTurn>(artifactPaths.Diarization, "diarization", errors, cancellationToken).ConfigureAwait(false);
        var matches = await ReadArrayAsync<SpeakerMatch>(artifactPaths.SpeakerMatches, "speaker-match", errors, cancellationToken).ConfigureAwait(false);
        var transcription = await ReadArrayAsync<TranscriptSegment>(artifactPaths.Transcription, "transcription", errors, cancellationToken).ConfigureAwait(false);

        var exclusions = labels is null
            ? Array.Empty<Interval>()
            : MergeIntervals(labels.ExcludedIntervals.Select(item => new Interval(item.StartSeconds, item.EndSeconds)));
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
        if (labels is not null && vad is not null)
            stages["vad"] = EvaluateVad(labels, vad, profile.Vad);
        if (labels is not null && diarization is not null)
        {
            var evaluation = EvaluateDiarization(labels, diarization, profile);
            stages["diarization"] = evaluation.Stage;
            diarizationDiagnostics = evaluation.Diagnostics;
        }
        if (labels is not null && diarization is not null && matches is not null)
            stages["speaker_identification"] = EvaluateSpeakerIdentification(labels, diarization, matches, profile);
        if (labels is not null && transcription is not null)
        {
            stages["transcription"] = EvaluateTranscription(labels, transcription, profile);
            transcriptionComparisons = BuildTranscriptionComparisons(labels, transcription, diarization, profile);
        }

        var passed = errors.Count == 0 && stages.Values.All(stage => stage.Passed);
        return new M7CaseEvaluation
        {
            CaseId = validationCase.CaseId,
            Split = validationCase.Split,
            Passed = passed,
            RunDirectory = runDirectory,
            Errors = errors,
            Stages = stages,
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
        reference = ClipLabeledIntervals(reference, overlapExclusions);
        actual = ClipLabeledIntervals(actual, overlapExclusions);
        var referenceDuration = UnionDuration(reference.Select(item => new Interval(item.Start, item.End)).ToArray());
        var mapping = BuildSpeakerMapping(reference, actual);
        var missed = 0.0;
        var falseAlarm = 0.0;
        var confusion = 0.0;
        var errorSegments = new List<M7DiarizationErrorSegment>();
        foreach (var slice in Timeline(reference.Select(item => new Interval(item.Start, item.End)), actual.Select(item => new Interval(item.Start, item.End))))
        {
            var referenceSpeakers = reference.Where(item => item.Contains(slice.Midpoint)).Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var actualSpeakers = actual.Where(item => item.Contains(slice.Midpoint)).Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (referenceSpeakers.Length == 0)
            {
                if (actualSpeakers.Length > 0)
                {
                    falseAlarm += slice.Duration;
                    AddDiarizationError(errorSegments, "false_alarm", slice, referenceSpeakers, actualSpeakers, MapSpeakers(actualSpeakers, mapping));
                }
                continue;
            }
            if (actualSpeakers.Length == 0)
            {
                missed += slice.Duration;
                AddDiarizationError(errorSegments, "missed_speech", slice, referenceSpeakers, actualSpeakers, Array.Empty<string>());
                continue;
            }

            var referenceSpeaker = referenceSpeakers[0];
            var mappedSpeaker = mapping.TryGetValue(actualSpeakers[0], out var mapped) ? mapped : null;
            if (!string.Equals(referenceSpeaker, mappedSpeaker, StringComparison.OrdinalIgnoreCase))
            {
                confusion += slice.Duration;
                AddDiarizationError(errorSegments, "speaker_confusion", slice, referenceSpeakers, actualSpeakers, MapSpeakers(actualSpeakers, mapping));
            }
        }

        var der = referenceDuration == 0 ? 1 : (missed + falseAlarm + confusion) / referenceDuration;
        var referenceCount = reference.Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var actualCount = actual.Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count();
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
                ReferenceTimelineSeconds = referenceDuration,
                MissedSpeakerSeconds = missed,
                FalseAlarmSpeakerSeconds = falseAlarm,
                ConfusionSpeakerSeconds = confusion,
                MissedSpeakerRate = Divide(missed, referenceDuration),
                FalseAlarmSpeakerRate = Divide(falseAlarm, referenceDuration),
                ConfusionSpeakerRate = Divide(confusion, referenceDuration),
                ReferenceSpeakerCount = referenceCount,
                PredictedSpeakerCount = actualCount,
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
        var truePositive = 0;
        var falsePositive = 0;
        var falseNegative = 0;

        foreach (var reference in labels.SpeakerTurns)
        {
            var candidate = predictedTurns
                .Select(turn => (Turn: turn, Iou: IoU(reference.StartSeconds, reference.EndSeconds, turn.StartSeconds, turn.EndSeconds)))
                .OrderByDescending(item => item.Iou)
                .FirstOrDefault();
            SpeakerMatch? match = null;
            var hasPrediction = candidate.Turn is not null && candidate.Iou >= profile.IntervalIouMatchThreshold &&
                                matchById.TryGetValue(candidate.Turn.Id, out match);
            if (hasPrediction)
                usedMatchIds.Add(candidate.Turn!.Id);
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
        M7ReferenceLabels labels,
        IReadOnlyList<TranscriptSegment> predicted,
        M7ValidationProfile profile)
    {
        if (labels.TranscriptSegments.Count == 0)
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

        var totalDistance = 0;
        var totalReferenceCharacters = 0;
        var empty = 0;
        foreach (var reference in labels.TranscriptSegments)
        {
            var candidate = predicted
                .Select(segment => (Segment: segment, Iou: IoU(reference.StartSeconds, reference.EndSeconds, segment.StartSeconds, segment.EndSeconds)))
                .OrderByDescending(item => item.Iou)
                .FirstOrDefault();
            var predictedText = candidate.Segment is null || candidate.Iou < profile.IntervalIouMatchThreshold
                ? string.Empty
                : NormalizeText(candidate.Segment.Text, profile.Transcription);
            var referenceText = NormalizeText(reference.Text, profile.Transcription);
            if (predictedText.Length == 0)
                empty++;
            totalReferenceCharacters += referenceText.Length;
            totalDistance += LevenshteinDistance(referenceText, predictedText);
        }

        var cer = totalReferenceCharacters == 0 ? 1 : totalDistance / (double)totalReferenceCharacters;
        var emptyRate = empty / (double)labels.TranscriptSegments.Count;
        return Stage(
            AtMost("character_error_rate", cer, profile.Transcription.CharacterErrorRateMax),
            AtMost("empty_transcript_rate", emptyRate, profile.Transcription.EmptyTranscriptRateMax));
    }

    private static IReadOnlyList<M7TranscriptionComparison> BuildTranscriptionComparisons(
        M7ReferenceLabels labels,
        IReadOnlyList<TranscriptSegment> predicted,
        IReadOnlyList<SpeakerTurn>? predictedTurns,
        M7ValidationProfile profile)
    {
        var comparisons = new List<M7TranscriptionComparison>();
        var usedPredictions = new HashSet<int>();
        for (var referenceIndex = 0; referenceIndex < labels.TranscriptSegments.Count; referenceIndex++)
        {
            var reference = labels.TranscriptSegments[referenceIndex];
            var candidate = predicted
                .Select((segment, index) => (Segment: segment, Index: index, IoU: IoU(
                    reference.StartSeconds, reference.EndSeconds, segment.StartSeconds, segment.EndSeconds)))
                .OrderByDescending(item => item.IoU)
                .FirstOrDefault();
            var matched = candidate.Segment is not null && candidate.IoU >= profile.IntervalIouMatchThreshold;
            if (matched)
                usedPredictions.Add(candidate.Index);

            var start = matched ? Math.Min(reference.StartSeconds, candidate.Segment!.StartSeconds) : reference.StartSeconds;
            var end = matched ? Math.Max(reference.EndSeconds, candidate.Segment!.EndSeconds) : reference.EndSeconds;
            comparisons.Add(new M7TranscriptionComparison
            {
                Id = $"reference-{referenceIndex + 1:D5}",
                Status = matched ? "matched" : "missing_prediction",
                StartSeconds = start,
                EndSeconds = end,
                PredictedStartSeconds = matched ? candidate.Segment!.StartSeconds : null,
                PredictedEndSeconds = matched ? candidate.Segment!.EndSeconds : null,
                ReferenceStartSeconds = reference.StartSeconds,
                ReferenceEndSeconds = reference.EndSeconds,
                PredictedText = matched ? candidate.Segment!.Text : null,
                ReferenceText = reference.Text,
                PredictedSpeaker = matched && predictedTurns is not null
                    ? FindBestSpeaker(predictedTurns, candidate.Segment!.StartSeconds, candidate.Segment.EndSeconds)
                    : null,
                ReferenceSpeaker = FindBestSpeaker(labels.SpeakerTurns, reference.StartSeconds, reference.EndSeconds),
                IntervalIou = matched ? candidate.IoU : null,
            });
        }

        for (var predictedIndex = 0; predictedIndex < predicted.Count; predictedIndex++)
        {
            if (usedPredictions.Contains(predictedIndex))
                continue;
            var segment = predicted[predictedIndex];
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
        if (labels.SpeechIntervals.Count == 0)
            errors.Add("At least one reference speech interval is required.");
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
    }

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
            .AppendLine("| Case | Split | Result | Errors |")
            .AppendLine("|---|---|---|---:|");
        foreach (var item in report.Cases)
        {
            builder.Append('|')
                .Append(item.CaseId).Append('|')
                .Append(item.Split).Append('|')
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

    private static Dictionary<string, string> BuildSpeakerMapping(
        IReadOnlyList<LabeledInterval> reference,
        IReadOnlyList<LabeledInterval> actual)
    {
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var actualSpeaker in actual.Select(item => item.Label).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var best = reference
                .Select(referenceSpeaker =>
                {
                    var overlap = actual.Where(item => string.Equals(item.Label, actualSpeaker, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(actualItem => reference.Where(referenceItem =>
                            string.Equals(referenceItem.Label, referenceSpeaker.Label, StringComparison.OrdinalIgnoreCase))
                            .Select(referenceItem => Math.Max(0, Math.Min(actualItem.End, referenceItem.End) - Math.Max(actualItem.Start, referenceItem.Start))))
                        .Sum();
                    return (Speaker: referenceSpeaker.Label, Overlap: overlap);
                })
                .GroupBy(item => item.Speaker, StringComparer.OrdinalIgnoreCase)
                .Select(group => (Speaker: group.Key, Overlap: group.Sum(item => item.Overlap)))
                .OrderByDescending(item => item.Overlap)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(best.Speaker))
                mapping[actualSpeaker] = best.Speaker;
        }
        return mapping;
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

    private readonly record struct M7ResolvedArtifacts(
        string ExtractedAudio,
        string Vad,
        string Diarization,
        string SpeakerMatches,
        string Transcription,
        string Database);
}
