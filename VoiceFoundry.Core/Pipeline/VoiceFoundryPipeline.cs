using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Pipeline;

/// <summary>
/// Dependency-free sequential coordinator. Concrete workers are supplied by an adapter project.
/// </summary>
public sealed class VoiceFoundryPipeline : IVoiceFoundryPipeline
{
    private readonly IAudioExtractor _extractor;
    private readonly IVocalSeparator _separator;
    private readonly IVadWorker _vad;
    private readonly IDiarizationWorker _diarization;
    private readonly ISpeakerIdentificationWorker _speakerIdentification;
    private readonly ITranscriptionWorker _transcription;
    private readonly IWordAlignmentWorker _alignment;
    private readonly IQualityWorker _quality;
    private readonly IReviewWorker? _review;
    private readonly IExportWorker? _export;

    public VoiceFoundryPipeline(
        IAudioExtractor extractor,
        IVocalSeparator separator,
        IVadWorker vad,
        IDiarizationWorker diarization,
        ISpeakerIdentificationWorker speakerIdentification,
        ITranscriptionWorker transcription,
        IWordAlignmentWorker alignment,
        IQualityWorker quality,
        IReviewWorker? review = null,
        IExportWorker? export = null)
    {
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _separator = separator ?? throw new ArgumentNullException(nameof(separator));
        _vad = vad ?? throw new ArgumentNullException(nameof(vad));
        _diarization = diarization ?? throw new ArgumentNullException(nameof(diarization));
        _speakerIdentification = speakerIdentification ?? throw new ArgumentNullException(nameof(speakerIdentification));
        _transcription = transcription ?? throw new ArgumentNullException(nameof(transcription));
        _alignment = alignment ?? throw new ArgumentNullException(nameof(alignment));
        _quality = quality ?? throw new ArgumentNullException(nameof(quality));
        _review = review;
        _export = export;
    }

    public async Task<PipelineRunResult> RunAsync(
        PipelineRunRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        var runId = request.EffectiveRunId;
        var stageResults = new List<PipelineStageResult>();

        var extracted = await ExecuteAsync(
            _extractor,
            request.Extract with { RunId = runId, Source = request.Source },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!extracted.IsSuccessful || extracted.Output is null)
            return FailedRun(runId, request.Source, stageResults);

        var audio = extracted.Output;
        if (request.EnableSeparation)
        {
            var separated = await ExecuteAsync(
                _separator,
                request.Separate! with
                {
                    RunId = runId,
                    Source = request.Source,
                    InputAudio = audio,
                },
                stageResults,
                cancellationToken).ConfigureAwait(false);
            if (!separated.IsSuccessful || separated.Output is null)
                return FailedRun(runId, request.Source, stageResults);
            audio = separated.Output;
        }
        else
        {
            stageResults.Add(SkippedStage(PipelineStage.Separate, "Source separation disabled."));
        }

        var vad = await ExecuteAsync(
            _vad,
            request.Vad with { RunId = runId, Source = request.Source, InputAudio = audio },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!vad.IsSuccessful || vad.Output is null)
            return FailedRun(runId, request.Source, stageResults);

        var diarization = await ExecuteAsync(
            _diarization,
            request.Diarization with
            {
                RunId = runId,
                Source = request.Source,
                InputAudio = audio,
                SpeechIntervals = vad.Output,
            },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!diarization.IsSuccessful || diarization.Output is null)
            return FailedRun(runId, request.Source, stageResults);

        var speakerIdentification = await ExecuteAsync(
            _speakerIdentification,
            request.SpeakerIdentification with
            {
                RunId = runId,
                Source = request.Source,
                InputAudio = audio,
                SpeakerTurns = diarization.Output,
            },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!speakerIdentification.IsSuccessful || speakerIdentification.Output is null)
            return FailedRun(runId, request.Source, stageResults);

        var transcription = await ExecuteAsync(
            _transcription,
            request.Transcription with
            {
                RunId = runId,
                Source = request.Source,
                InputAudio = audio,
                SpeakerTurns = diarization.Output,
                SpeakerMatches = speakerIdentification.Output,
            },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!transcription.IsSuccessful || transcription.Output is null)
            return FailedRun(runId, request.Source, stageResults);

        var alignment = await ExecuteAsync(
            _alignment,
            request.Alignment with
            {
                RunId = runId,
                Source = request.Source,
                InputAudio = audio,
                Transcripts = transcription.Output,
            },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!alignment.IsSuccessful || alignment.Output is null)
            return FailedRun(runId, request.Source, stageResults);

        var segments = MergeSegments(
            request.Source,
            audio,
            alignment.Output,
            diarization.Output,
            speakerIdentification.Output);

        var quality = await ExecuteAsync(
            _quality,
            request.Quality with
            {
                RunId = runId,
                Source = request.Source,
                InputAudio = audio,
                Segments = segments,
            },
            stageResults,
            cancellationToken).ConfigureAwait(false);
        if (!quality.IsSuccessful || quality.Output is null)
            return FailedRun(runId, request.Source, stageResults, segments);
        segments = quality.Output;

        if (request.RunReview)
        {
            if (_review is null || request.Review is null)
                return BlockedRun(runId, request.Source, stageResults, segments, PipelineStage.Review, "Review is enabled but no review worker/arguments were supplied.");

            var review = await ExecuteAsync(
                _review,
                request.Review with { RunId = runId, Source = request.Source, Segments = segments },
                stageResults,
                cancellationToken).ConfigureAwait(false);
            if (!review.IsSuccessful || review.Output is null)
                return FailedRun(runId, request.Source, stageResults, segments);
            segments = review.Output;
        }
        else
        {
            stageResults.Add(SkippedStage(PipelineStage.Review, "Manual review disabled."));
        }

        ExportedDataset? exported = null;
        if (request.RunExport)
        {
            if (_export is null || request.Export is null)
                return BlockedRun(runId, request.Source, stageResults, segments, PipelineStage.Export, "Export is enabled but no export worker/arguments were supplied.");

            var export = await ExecuteAsync(
                _export,
                request.Export with { RunId = runId, Source = request.Source, Segments = segments },
                stageResults,
                cancellationToken).ConfigureAwait(false);
            if (!export.IsSuccessful || export.Output is null)
                return FailedRun(runId, request.Source, stageResults, segments);
            exported = export.Output;
        }
        else
        {
            stageResults.Add(SkippedStage(PipelineStage.Export, "Dataset export disabled."));
        }

        return new PipelineRunResult
        {
            RunId = runId,
            Source = request.Source,
            Status = WorkerStatus.Completed,
            Stages = stageResults,
            Segments = segments,
            Export = exported,
        };
    }

    private static async Task<WorkerResult<TOutput>> ExecuteAsync<TArguments, TOutput>(
        IVoiceFoundryWorker<TArguments, TOutput> worker,
        TArguments arguments,
        ICollection<PipelineStageResult> stageResults,
        CancellationToken cancellationToken)
        where TArguments : WorkerArguments
    {
        var startedAt = DateTimeOffset.UtcNow;
        WorkerResult<TOutput> result;
        try
        {
            result = await worker.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            result = WorkerResult<TOutput>.Failed($"{worker.Name} failed: {exception.Message}", exception.GetType().Name);
        }

        stageResults.Add(new PipelineStageResult
        {
            Stage = worker.Stage,
            Status = result.Status,
            Message = result.Message,
            StartedAt = startedAt,
            FinishedAt = DateTimeOffset.UtcNow,
            Diagnostics = result.Diagnostics,
        });
        return result;
    }

    private static IReadOnlyList<VoiceSegment> MergeSegments(
        SourceMedia source,
        AudioArtifact audio,
        IReadOnlyList<TranscriptSegment> transcripts,
        IReadOnlyList<SpeakerTurn> turns,
        IReadOnlyList<SpeakerMatch> matches)
    {
        var result = new List<VoiceSegment>(transcripts.Count);
        foreach (var transcript in transcripts)
        {
            var turn = FindBestOverlap(turns, transcript.StartSeconds, transcript.EndSeconds);
            var match = turn is null
                ? null
                : matches.FirstOrDefault(candidate => candidate.SegmentId == turn.Id);
            result.Add(new VoiceSegment
            {
                Id = transcript.Id,
                SourceId = source.Id,
                AudioPath = audio.Path,
                StartSeconds = transcript.StartSeconds,
                EndSeconds = transcript.EndSeconds,
                Speaker = turn?.Speaker,
                TargetSpeaker = match?.TargetSpeaker,
                SpeakerMatch = match?.IsMatch,
                SpeakerConfidence = match?.Confidence ?? turn?.Confidence,
                Text = transcript.Text,
                Words = transcript.Words,
            });
        }
        return result;
    }

    private static SpeakerTurn? FindBestOverlap(
        IReadOnlyList<SpeakerTurn> turns,
        double startSeconds,
        double endSeconds)
    {
        SpeakerTurn? best = null;
        var bestOverlap = 0.0;
        foreach (var turn in turns)
        {
            var overlap = Math.Max(0.0, Math.Min(endSeconds, turn.EndSeconds) - Math.Max(startSeconds, turn.StartSeconds));
            if (overlap > bestOverlap)
            {
                best = turn;
                bestOverlap = overlap;
            }
        }
        return best;
    }

    private static void ValidateRequest(PipelineRunRequest request)
    {
        if (request.EnableSeparation && request.Separate is null)
            throw new ArgumentException("Separation is enabled but no separation arguments were supplied.", nameof(request));
        if (request.RunExport && request.Export is null)
            throw new ArgumentException("Export is enabled but no export arguments were supplied.", nameof(request));
        if (request.Source.Id.Length == 0 || request.Source.Path.Length == 0)
            throw new ArgumentException("Source ID and path are required.", nameof(request));
    }

    private static PipelineRunResult FailedRun(
        string runId,
        SourceMedia source,
        IReadOnlyList<PipelineStageResult> stages,
        IReadOnlyList<VoiceSegment>? segments = null) => new()
        {
            RunId = runId,
            Source = source,
            Status = stages.Any(stage => stage.Status == WorkerStatus.Blocked)
                ? WorkerStatus.Blocked
                : WorkerStatus.Failed,
            Stages = stages.ToArray(),
            Segments = segments ?? Array.Empty<VoiceSegment>(),
        };

    private static PipelineRunResult BlockedRun(
        string runId,
        SourceMedia source,
        ICollection<PipelineStageResult> stages,
        IReadOnlyList<VoiceSegment> segments,
        PipelineStage stage,
        string message)
    {
        stages.Add(new PipelineStageResult
        {
            Stage = stage,
            Status = WorkerStatus.Blocked,
            Message = message,
            StartedAt = DateTimeOffset.UtcNow,
            FinishedAt = DateTimeOffset.UtcNow,
        });
        return FailedRun(runId, source, stages.ToArray(), segments);
    }

    private static PipelineStageResult SkippedStage(PipelineStage stage, string message) => new()
    {
        Stage = stage,
        Status = WorkerStatus.Skipped,
        Message = message,
        StartedAt = DateTimeOffset.UtcNow,
        FinishedAt = DateTimeOffset.UtcNow,
    };
}
