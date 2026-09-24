using CyhOrtAdapter.Native;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Runs the configured persisted pipeline and exact-input stage reruns.</summary>
public sealed class AvailablePipelineExecutor
{
    public const string Profile = "configured-m1-m9";

    private static readonly PipelineStage[] ProcessingStages =
    {
        PipelineStage.Extract,
        PipelineStage.Separate,
        PipelineStage.Vad,
        PipelineStage.Diarize,
        PipelineStage.SpeakerIdentification,
        PipelineStage.Transcribe,
        PipelineStage.Align,
        PipelineStage.Quality,
    };

    private readonly IAudioExtractionCatalog _audioExtractionCatalog;
    private readonly IAudioSeparationCatalog _audioSeparationCatalog;
    private readonly ISpeechIntervalCatalog _speechIntervalCatalog;
    private readonly ISpeakerTurnCatalog _speakerTurnCatalog;
    private readonly ISpeakerMatchCatalog _speakerMatchCatalog;
    private readonly ITranscriptCatalog _transcriptCatalog;
    private readonly IWordAlignmentCatalog _wordAlignmentCatalog;
    private readonly IQualityAssessmentCatalog _qualityAssessmentCatalog;
    private readonly ISegmentCatalog _segmentCatalog;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly VoiceFoundryPipelineOptions _options;

    public AvailablePipelineExecutor(
        IAudioExtractionCatalog audioExtractionCatalog,
        IAudioSeparationCatalog audioSeparationCatalog,
        ISpeechIntervalCatalog speechIntervalCatalog,
        ISpeakerTurnCatalog speakerTurnCatalog,
        ISpeakerMatchCatalog speakerMatchCatalog,
        ITranscriptCatalog transcriptCatalog,
        IWordAlignmentCatalog wordAlignmentCatalog,
        IQualityAssessmentCatalog qualityAssessmentCatalog,
        ISegmentCatalog segmentCatalog,
        IServiceScopeFactory scopeFactory,
        VoiceFoundryPipelineOptions options)
    {
        _audioExtractionCatalog = audioExtractionCatalog;
        _audioSeparationCatalog = audioSeparationCatalog;
        _speechIntervalCatalog = speechIntervalCatalog;
        _speakerTurnCatalog = speakerTurnCatalog;
        _speakerMatchCatalog = speakerMatchCatalog;
        _transcriptCatalog = transcriptCatalog;
        _wordAlignmentCatalog = wordAlignmentCatalog;
        _qualityAssessmentCatalog = qualityAssessmentCatalog;
        _segmentCatalog = segmentCatalog;
        _scopeFactory = scopeFactory;
        _options = options;
    }

    public PipelineStage? GetNextStage(PipelineStage stage) => _options.GetNextStage(stage);

    public PipelineStage? GetCompletedStageForContinuation(PipelineJobRecord job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Status != PipelineJobStatus.Completed || job.Result is null)
            return null;

        var completedStages = job.Result.Stages
            .Where(stage => stage.Stage <= PipelineStage.Quality)
            .Where(stage => stage.Status == WorkerStatus.Completed)
            .Select(stage => stage.Stage)
            .ToArray();
        if (job.RequestedStage is { } requestedStage)
            return completedStages.Contains(requestedStage) ? requestedStage : null;
        return completedStages.Length == 0 ? null : completedStages.Max();
    }

    public bool IsStageConfigured(PipelineStage stage) => _options.IsStageConfigured(stage);

    public PipelineStage GetAutomaticCompletionStage() => _options.MaximumAutomaticStage;

    public Task<PipelineRunResult> ExecuteAsync(
        SourceMedia source,
        string runId,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(source, runId, reportStageAsync, null, cancellationToken);

    public async Task<PipelineRunResult> ExecuteAsync(
        SourceMedia source,
        string runId,
        Func<PipelineStage, Task> reportStageAsync,
        PipelineJobDiarizationConfiguration? diarizationConfiguration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(reportStageAsync);
        ValidateAutomaticProfile();

        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var stages = new List<PipelineStageResult>();

        var extraction = await RunExtractionAsync(source, runId, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(extraction.Stage);
        if (ShouldStopAfter(PipelineStage.Extract))
            return CompleteRun(runId, source, stages);

        var audio = extraction.Artifact;
        var audioInputRunId = extraction.Record.RunId;
        if (_options.EnableSeparation)
        {
            var separation = await RunSeparationAsync(source, runId, audioInputRunId, audio, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
            stages.Add(separation.Stage);
            audio = separation.Record.Output;
            audioInputRunId = separation.Record.RunId;
            if (ShouldStopAfter(PipelineStage.Separate))
                return CompleteRun(runId, source, stages);
        }
        else
        {
            stages.Add(SkippedStage(PipelineStage.Separate, "Source separation disabled by the configured profile."));
        }

        var vad = await RunVadAsync(source, runId, audioInputRunId, audio, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(vad.Stage);
        if (ShouldStopAfter(PipelineStage.Vad))
            return CompleteRun(runId, source, stages);

        var diarization = await RunDiarizationAsync(source, runId, vad.Record.RunId, audio, vad.Record.Intervals, services, reportStageAsync, diarizationConfiguration, cancellationToken).ConfigureAwait(false);
        stages.Add(diarization.Stage);
        if (ShouldStopAfter(PipelineStage.Diarize))
            return CompleteRun(runId, source, stages);

        var identification = await RunSpeakerIdentificationAsync(source, runId, diarization.Record.RunId, audio, diarization.Record.Turns, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(identification.Stage);
        if (ShouldStopAfter(PipelineStage.SpeakerIdentification))
            return CompleteRun(runId, source, stages);

        var transcription = await RunTranscriptionAsync(source, runId, identification.Record.RunId, audio, diarization.Record.Turns, identification.Record.Matches, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(transcription.Stage);
        if (ShouldStopAfter(PipelineStage.Transcribe))
            return CompleteRun(runId, source, stages);

        var alignment = await RunAlignmentAsync(source, runId, transcription.Record.RunId, audio, transcription.Record.Segments, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(alignment.Stage);
        if (ShouldStopAfter(PipelineStage.Align))
            return CompleteRun(runId, source, stages);

        var segments = MergeSegments(source, audio, alignment.Record.Segments, diarization.Record.Turns, identification.Record.Matches, runId);
        var quality = await RunQualityAsync(source, runId, alignment.Record.RunId, audio, segments, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(quality.Stage);
        return CompleteRun(runId, source, stages, quality.Record.Segments);
    }

    public Task<PipelineRunResult> ExecuteStageAsync(
        SourceMedia source,
        string runId,
        PipelineStage requestedStage,
        string? inputRunId,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken = default) =>
        ExecuteStageAsync(source, runId, requestedStage, inputRunId, reportStageAsync, null, cancellationToken);

    public async Task<PipelineRunResult> ExecuteStageAsync(
        SourceMedia source,
        string runId,
        PipelineStage requestedStage,
        string? inputRunId,
        Func<PipelineStage, Task> reportStageAsync,
        PipelineJobDiarizationConfiguration? diarizationConfiguration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(reportStageAsync);
        EnsureStageConfigured(requestedStage);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var stages = new List<PipelineStageResult>();
        IReadOnlyList<VoiceSegment> segments = Array.Empty<VoiceSegment>();

        switch (requestedStage)
        {
            case PipelineStage.Extract:
                stages.Add((await RunExtractionAsync(source, runId, services, reportStageAsync, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            case PipelineStage.Separate:
            {
                var extraction = await RequireExtractionAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                stages.Add((await RunSeparationAsync(source, runId, extraction.RunId, extraction.Artifact, services, reportStageAsync, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            }
            case PipelineStage.Vad:
            {
                var audio = await RequireAudioInputAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                stages.Add((await RunVadAsync(source, runId, inputRunId!, audio, services, reportStageAsync, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            }
            case PipelineStage.Diarize:
            {
                var vad = await RequireVadAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var audio = await RequireAudioInputAsync(source.Id, vad.InputRunId, cancellationToken).ConfigureAwait(false);
                stages.Add((await RunDiarizationAsync(source, runId, vad.RunId, audio, vad.Intervals, services, reportStageAsync, diarizationConfiguration, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            }
            case PipelineStage.SpeakerIdentification:
            {
                var diarization = await RequireDiarizationAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var audio = await ResolveDiarizationAudioAsync(source.Id, diarization, cancellationToken).ConfigureAwait(false);
                stages.Add((await RunSpeakerIdentificationAsync(source, runId, diarization.RunId, audio, diarization.Turns, services, reportStageAsync, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            }
            case PipelineStage.Transcribe:
            {
                var identification = await RequireIdentificationAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var diarization = await RequireDiarizationAsync(source.Id, identification.InputRunId, cancellationToken).ConfigureAwait(false);
                var audio = await ResolveDiarizationAudioAsync(source.Id, diarization, cancellationToken).ConfigureAwait(false);
                stages.Add((await RunTranscriptionAsync(source, runId, identification.RunId, audio, diarization.Turns, identification.Matches, services, reportStageAsync, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            }
            case PipelineStage.Align:
            {
                var transcription = await RequireTranscriptionAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var (_, _, audio) = await ResolveTranscriptionInputsAsync(source.Id, transcription, cancellationToken).ConfigureAwait(false);
                stages.Add((await RunAlignmentAsync(source, runId, transcription.RunId, audio, transcription.Segments, services, reportStageAsync, cancellationToken).ConfigureAwait(false)).Stage);
                break;
            }
            case PipelineStage.Quality:
            {
                var alignment = await RequireAlignmentAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var transcription = await RequireTranscriptionAsync(source.Id, alignment.InputRunId, cancellationToken).ConfigureAwait(false);
                var (identification, diarization, audio) = await ResolveTranscriptionInputsAsync(source.Id, transcription, cancellationToken).ConfigureAwait(false);
                var merged = MergeSegments(source, audio, alignment.Segments, diarization.Turns, identification.Matches, runId);
                var quality = await RunQualityAsync(source, runId, alignment.RunId, audio, merged, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
                stages.Add(quality.Stage);
                segments = quality.Record.Segments;
                break;
            }
            default:
                throw new InvalidOperationException($"Stage '{requestedStage}' is not available in the '{Profile}' management profile.");
        }

        return CompleteRun(runId, source, stages, segments);
    }

    public async Task<string?> ResolveLatestInputRunIdAsync(string sourceId, PipelineStage stage, CancellationToken cancellationToken)
    {
        EnsureStageConfigured(stage);
        var inputRunId = stage switch
        {
            PipelineStage.Extract => null,
            PipelineStage.Separate => (await _audioExtractionCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.Vad when _options.EnableSeparation => (await _audioSeparationCatalog.GetLatestBySourceAsync(sourceId, _options.SeparationTarget, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.Vad => (await _audioExtractionCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.Diarize => (await _speechIntervalCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.SpeakerIdentification => (await _speakerTurnCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.Transcribe => (await _speakerMatchCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.Align => (await _transcriptCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            PipelineStage.Quality => (await _wordAlignmentCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId,
            _ => throw new InvalidOperationException($"Stage '{stage}' is not available in the '{Profile}' management profile."),
        };
        if (stage != PipelineStage.Extract && string.IsNullOrWhiteSpace(inputRunId))
            throw new InvalidOperationException($"Run the configured upstream stage before running {stage}.");
        await ValidateStageInputAsync(sourceId, stage, inputRunId, cancellationToken).ConfigureAwait(false);
        return inputRunId;
    }

    public async Task ValidateStageInputAsync(string sourceId, PipelineStage stage, string? inputRunId, CancellationToken cancellationToken)
    {
        switch (stage)
        {
            case PipelineStage.Extract:
                return;
            case PipelineStage.Separate:
                await RequireExtractionAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                return;
            case PipelineStage.Vad:
                await RequireAudioInputAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                return;
            case PipelineStage.Diarize:
            {
                var vad = await RequireVadAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                await RequireAudioInputAsync(sourceId, vad.InputRunId, cancellationToken).ConfigureAwait(false);
                return;
            }
            case PipelineStage.SpeakerIdentification:
            {
                var diarization = await RequireDiarizationAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                await ResolveDiarizationAudioAsync(sourceId, diarization, cancellationToken).ConfigureAwait(false);
                return;
            }
            case PipelineStage.Transcribe:
            {
                var identification = await RequireIdentificationAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                var diarization = await RequireDiarizationAsync(sourceId, identification.InputRunId, cancellationToken).ConfigureAwait(false);
                await ResolveDiarizationAudioAsync(sourceId, diarization, cancellationToken).ConfigureAwait(false);
                return;
            }
            case PipelineStage.Align:
            {
                var transcription = await RequireTranscriptionAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                await ResolveTranscriptionInputsAsync(sourceId, transcription, cancellationToken).ConfigureAwait(false);
                return;
            }
            case PipelineStage.Quality:
            {
                var alignment = await RequireAlignmentAsync(sourceId, inputRunId, cancellationToken).ConfigureAwait(false);
                var transcription = await RequireTranscriptionAsync(sourceId, alignment.InputRunId, cancellationToken).ConfigureAwait(false);
                await ResolveTranscriptionInputsAsync(sourceId, transcription, cancellationToken).ConfigureAwait(false);
                return;
            }
            default:
                throw new InvalidOperationException($"Stage '{stage}' is not available in the '{Profile}' management profile.");
        }
    }

    public async Task<IReadOnlySet<PipelineStage>> GetAvailableStagesAsync(string sourceId, CancellationToken cancellationToken)
    {
        var available = new HashSet<PipelineStage>();
        foreach (var stage in ProcessingStages)
        {
            if (stage == PipelineStage.Separate && !_options.EnableSeparation)
                continue;
            if (!_options.IsStageConfigured(stage))
                continue;
            try
            {
                await ResolveLatestInputRunIdAsync(sourceId, stage, cancellationToken).ConfigureAwait(false);
                available.Add(stage);
            }
            catch (InvalidOperationException)
            {
            }
        }
        return available;
    }

    private async Task<(AudioExtractionRecord Record, AudioArtifact Artifact, PipelineStageResult Stage)> RunExtractionAsync(
        SourceMedia source, string runId, IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Extract).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var result = await services.GetRequiredService<IAudioExtractor>().RunAsync(new ExtractAudioArguments
        {
            RunId = runId, Source = source, OutputDirectory = Path.Combine(_options.OutputRoot, runId, "audio"), SampleRate = 44_100, Channels = 1,
        }, cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Extract, result, started, finished);
        EnsureCompleted(result, PipelineStage.Extract);
        var provenance = await CreateProvenanceAsync(
            "ffmpeg", null, source.Path, result.Output!.Path,
            new { SampleRate = 44_100, Channels = 1, Codec = "pcm_s16le" }, cancellationToken).ConfigureAwait(false);
        var artifact = result.Output with { ContentHash = provenance.OutputContentHash };
        var record = new AudioExtractionRecord
        {
            RunId = runId, SourceId = source.Id, Artifact = artifact, Provenance = provenance, CompletedAt = finished,
        };
        await _audioExtractionCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, artifact, stage);
    }

    private async Task<(AudioSeparationRecord Record, PipelineStageResult Stage)> RunSeparationAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Separate).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var result = await services.GetRequiredService<IVocalSeparator>().RunAsync(new SeparateAudioArguments
        {
            RunId = runId, Source = source, InputAudio = audio, OutputDirectory = Path.Combine(_options.OutputRoot, runId, "audio"),
            Backend = _options.SeparationBackend, Model = "htdemucs", ModelPath = _options.SeparationModelPath ?? string.Empty, Target = _options.SeparationTarget,
        }, cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Separate, result, started, finished);
        EnsureCompleted(result, PipelineStage.Separate);
        var executionProviders = string.Equals(_options.SeparationBackend, "cyh_ort", StringComparison.OrdinalIgnoreCase)
            ? GetOnnxExecutionProviders(OnnxSessionProfiles.Separation)
            : Array.Empty<StageExecutionProvider>();
        var provenance = await CreateProvenanceAsync(
            _options.SeparationBackend, "htdemucs", audio.Path, result.Output!.Path,
            new { _options.SeparationBackend, _options.SeparationModelPath, _options.SeparationTarget, ExecutionProviders = executionProviders },
            cancellationToken, executionProviders).ConfigureAwait(false);
        var artifact = result.Output with { ContentHash = provenance.OutputContentHash };
        var record = new AudioSeparationRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, Backend = _options.SeparationBackend,
            Model = "htdemucs", Target = _options.SeparationTarget, InputAudioPath = audio.Path, Output = artifact,
            Provenance = provenance, CompletedAt = finished,
        };
        await _audioSeparationCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<(SpeechDetectionRecord Record, PipelineStageResult Stage)> RunVadAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Vad).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "vad.json");
        var result = await services.GetRequiredService<IVadWorker>().RunAsync(new VadArguments
        {
            RunId = runId, Source = source, InputAudio = audio, OutputPath = outputPath,
            Backend = _options.VadBackend, SampleRate = _options.VadSampleRate, Threshold = _options.VadThreshold,
        }, cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Vad, result, started, finished);
        EnsureCompleted(result, PipelineStage.Vad);
        var provenance = await CreateProvenanceAsync(
            _options.VadBackend, null, audio.Path, outputPath,
            new { _options.VadBackend, _options.VadSampleRate, _options.VadThreshold }, cancellationToken).ConfigureAwait(false);
        var record = new SpeechDetectionRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, OutputPath = outputPath,
            Intervals = result.Output!, Provenance = provenance, CompletedAt = finished,
        };
        await _speechIntervalCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<(SpeakerDiarizationRecord Record, PipelineStageResult Stage)> RunDiarizationAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IReadOnlyList<SpeechInterval> intervals,
        IServiceProvider services, Func<PipelineStage, Task> reportStageAsync,
        PipelineJobDiarizationConfiguration? configuration, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Diarize).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "diarization.json");
        var backend = configuration?.Backend ?? _options.DiarizationBackend;
        var segmentationModelPath = configuration?.SegmentationModelPath ?? _options.DiarizationSegmentationModelPath;
        var embeddingModelPath = configuration?.EmbeddingModelPath ?? _options.DiarizationEmbeddingModelPath;
        var embeddingDistanceThreshold = configuration?.EmbeddingDistanceThreshold ?? _options.DiarizationEmbeddingDistanceThreshold;
        var expectedSpeakerCount = configuration is null ? _options.ExpectedSpeakerCount : configuration.ExpectedSpeakerCount;
        var minimumSpeakerCount = configuration is null ? _options.MinimumSpeakerCount : configuration.MinimumSpeakerCount;
        var maximumSpeakerCount = configuration is null ? _options.MaximumSpeakerCount : configuration.MaximumSpeakerCount;
        var community = string.Equals(backend, "community1_onnx", StringComparison.OrdinalIgnoreCase);
        var model = community ? "speaker-diarization-community-1-onnx" : "development.single_speaker";
        var currentExecutionProviders = community
            ? GetOnnxExecutionProviders(OnnxSessionProfiles.DiarizationSegmentation, OnnxSessionProfiles.DiarizationEmbedding)
            : Array.Empty<StageExecutionProvider>();
        var executionProviders = community && configuration?.ExecutionProviders.Count > 0
            ? configuration.ExecutionProviders
            : currentExecutionProviders;
        var worker = services.GetRequiredService<IJobDiarizationWorkerFactory>().Create(configuration);
        var result = await worker.RunAsync(new DiarizationArguments
        {
            RunId = runId, Source = source, InputAudio = audio, SpeechIntervals = intervals, OutputPath = outputPath,
            Backend = backend, Model = model,
            SegmentationModelPath = segmentationModelPath, EmbeddingModelPath = embeddingModelPath,
            EmbeddingDistanceThreshold = embeddingDistanceThreshold,
            ExpectedSpeakerCount = expectedSpeakerCount, MinimumSpeakerCount = minimumSpeakerCount, MaximumSpeakerCount = maximumSpeakerCount,
        }, cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Diarize, result, started, finished);
        EnsureCompleted(result, PipelineStage.Diarize);
        var provenance = await CreateProvenanceAsync(
            backend, model, audio.Path, outputPath,
            new
            {
                Backend = backend, SegmentationModelPath = segmentationModelPath,
                EmbeddingModelPath = embeddingModelPath, EmbeddingDistanceThreshold = embeddingDistanceThreshold,
                ExpectedSpeakerCount = expectedSpeakerCount, MinimumSpeakerCount = minimumSpeakerCount,
                MaximumSpeakerCount = maximumSpeakerCount, ExecutionProfileId = configuration?.ExecutionProfileId,
                ExecutionProviders = executionProviders,
            }, cancellationToken, executionProviders).ConfigureAwait(false);
        var record = new SpeakerDiarizationRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, Backend = backend,
            Model = model, InputAudioPath = audio.Path, OutputPath = outputPath, Turns = result.Output!,
            Provenance = provenance, CompletedAt = finished,
        };
        await _speakerTurnCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<(SpeakerIdentificationRecord Record, PipelineStageResult Stage)> RunSpeakerIdentificationAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IReadOnlyList<SpeakerTurn> turns,
        IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.SpeakerIdentification).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "speaker-identification.json");
        var processingTurns = SelectProcessingTurns(turns, out var durationDiagnostic);
        var enrollment = _options.EnrollmentAudioPaths.Select(path => new AudioArtifact { Path = path, SampleRate = 16_000, Channels = 1, Duration = TimeSpan.Zero }).ToArray();
        var result = processingTurns.Count == 0
            ? await WriteEmptyResultAsync<SpeakerMatch>(outputPath, cancellationToken).ConfigureAwait(false)
            : await services.GetRequiredService<ISpeakerIdentificationWorker>().RunAsync(new SpeakerIdentificationArguments
        {
            RunId = runId, Source = source, InputAudio = audio, SpeakerTurns = processingTurns, EnrollmentAudio = enrollment,
            TargetSpeaker = _options.TargetSpeaker!, OutputPath = outputPath, Backend = "speechbrain_onnx",
            Model = "spkrec-ecapa-voxceleb-onnx", ModelPath = _options.SpeakerIdentificationModelPath, Threshold = _options.SpeakerIdentificationThreshold,
            ScoringMode = _options.SpeakerIdentificationScoringMode,
            MinimumScoringDurationSeconds = _options.SpeakerIdentificationMinimumScoringDurationSeconds,
        }, cancellationToken).ConfigureAwait(false);
        result = WithDurationDiagnostic(result, durationDiagnostic);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.SpeakerIdentification, result, started, finished);
        EnsureCompleted(result, PipelineStage.SpeakerIdentification);
        var executionProviders = GetOnnxExecutionProviders(OnnxSessionProfiles.SpeakerIdentification);
        var provenance = await CreateProvenanceAsync(
            "speechbrain_onnx", "spkrec-ecapa-voxceleb-onnx", audio.Path, outputPath,
            new
            {
                _options.SpeakerIdentificationModelPath, _options.EnrollmentAudioPaths,
                _options.TargetSpeaker, _options.SpeakerIdentificationThreshold,
                _options.SpeakerIdentificationScoringMode,
                _options.SpeakerIdentificationMinimumScoringDurationSeconds,
                _options.QualityMinimumDurationSeconds,
                ExecutionProviders = executionProviders,
            }, cancellationToken, executionProviders).ConfigureAwait(false);
        var record = new SpeakerIdentificationRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, Backend = "speechbrain_onnx",
            Model = "spkrec-ecapa-voxceleb-onnx", InputAudioPath = audio.Path, EnrollmentAudioPaths = _options.EnrollmentAudioPaths,
            TargetSpeaker = _options.TargetSpeaker!, OutputPath = outputPath, Matches = result.Output!,
            Provenance = provenance, CompletedAt = finished,
        };
        await _speakerMatchCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<(TranscriptionRecord Record, PipelineStageResult Stage)> RunTranscriptionAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IReadOnlyList<SpeakerTurn> turns,
        IReadOnlyList<SpeakerMatch> matches, IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Transcribe).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "transcription.json");
        var processingTurns = SelectProcessingTurns(turns, out var durationDiagnostic);
        var processingTurnIds = processingTurns.Select(turn => turn.Id).ToHashSet(StringComparer.Ordinal);
        // An empty turn list means full-audio transcription to the standalone worker.
        var result = processingTurns.Count == 0
            ? await WriteEmptyResultAsync<TranscriptSegment>(outputPath, cancellationToken).ConfigureAwait(false)
            : await services.GetRequiredService<ITranscriptionWorker>().RunAsync(new TranscriptionArguments
        {
            RunId = runId, Source = source, InputAudio = audio, SpeakerTurns = processingTurns,
            SpeakerMatches = matches.Where(match => processingTurnIds.Contains(match.SegmentId)).ToArray(),
            OutputPath = outputPath, Backend = "whisper_onnx", Model = "whisper-large-v3-turbo",
            ModelPath = _options.TranscriptionModelPath, Language = _options.TranscriptionLanguage,
            BatchSize = _options.TranscriptionBatchSize, MaxTokens = _options.TranscriptionMaxTokens,
            CheckpointDirectory = _options.TranscriptionCheckpointDirectory, AlignWords = false,
        }, cancellationToken).ConfigureAwait(false);
        result = WithDurationDiagnostic(result, durationDiagnostic);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Transcribe, result, started, finished);
        EnsureCompleted(result, PipelineStage.Transcribe);
        var executionProviders = GetOnnxExecutionProviders(
            OnnxSessionProfiles.TranscriptionEncoder,
            OnnxSessionProfiles.TranscriptionDecoder);
        var provenance = await CreateProvenanceAsync(
            "whisper_onnx", "whisper-large-v3-turbo", audio.Path, outputPath,
            new
            {
                _options.TranscriptionModelPath, _options.TranscriptionLanguage, _options.TranscriptionBatchSize,
                _options.TranscriptionMaxTokens, _options.QualityMinimumDurationSeconds, ExecutionProviders = executionProviders,
            },
            cancellationToken, executionProviders).ConfigureAwait(false);
        var record = new TranscriptionRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, Backend = "whisper_onnx", Model = "whisper-large-v3-turbo",
            InputAudioPath = audio.Path, OutputPath = outputPath, Language = _options.TranscriptionLanguage,
            Segments = result.Output!, Provenance = provenance, CompletedAt = finished,
        };
        await _transcriptCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private IReadOnlyList<SpeakerTurn> SelectProcessingTurns(
        IReadOnlyList<SpeakerTurn> turns, out WorkerDiagnostic? diagnostic)
    {
        var minimum = _options.QualityMinimumDurationSeconds;
        if (!double.IsFinite(minimum) || minimum < 0)
            throw new InvalidOperationException("Quality minimum duration must be finite and non-negative.");

        var selected = new List<SpeakerTurn>(turns.Count);
        var skippedSeconds = 0.0;
        foreach (var turn in turns)
        {
            if (!double.IsFinite(turn.StartSeconds) || !double.IsFinite(turn.EndSeconds) ||
                turn.StartSeconds < 0 || turn.EndSeconds <= turn.StartSeconds)
                throw new InvalidDataException($"Speaker turn '{turn.Id}' has an invalid interval.");
            var duration = turn.EndSeconds - turn.StartSeconds;
            if (duration < minimum)
                skippedSeconds += duration;
            else
                selected.Add(turn);
        }

        var skippedCount = turns.Count - selected.Count;
        diagnostic = skippedCount == 0 ? null : new WorkerDiagnostic
        {
            Code = "duration_below_minimum",
            Message = FormattableString.Invariant(
                $"Skipped {skippedCount} of {turns.Count} speaker turn(s), totaling {skippedSeconds:0.###} seconds, below the {minimum:0.###}-second dataset minimum; {selected.Count} retained. Original diarization turns are preserved."),
        };
        return selected;
    }

    private static WorkerResult<T> WithDurationDiagnostic<T>(WorkerResult<T> result, WorkerDiagnostic? diagnostic) =>
        diagnostic is null ? result : result with { Diagnostics = result.Diagnostics.Append(diagnostic).ToArray() };

    private static async Task<WorkerResult<IReadOnlyList<T>>> WriteEmptyResultAsync<T>(
        string outputPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await File.WriteAllTextAsync(outputPath, "[]", cancellationToken).ConfigureAwait(false);
        return WorkerResult<IReadOnlyList<T>>.Completed(
            Array.Empty<T>(), "No eligible speaker turns; model processing was not invoked.");
    }

    private async Task<(WordAlignmentRecord Record, PipelineStageResult Stage)> RunAlignmentAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IReadOnlyList<TranscriptSegment> transcripts,
        IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Align).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "alignment.json");
        var result = await services.GetRequiredService<IWordAlignmentWorker>().RunAsync(new WordAlignmentArguments
        {
            RunId = runId, Source = source, InputAudio = audio, Transcripts = transcripts, OutputPath = outputPath, Backend = _options.AlignmentBackend,
        }, cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Align, result, started, finished);
        EnsureCompleted(result, PipelineStage.Align);
        var provenance = await CreateProvenanceAsync(
            _options.AlignmentBackend, null, audio.Path, outputPath,
            new { _options.AlignmentBackend, RequireNonEmptyTranscript = true }, cancellationToken).ConfigureAwait(false);
        var record = new WordAlignmentRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, Backend = _options.AlignmentBackend,
            InputAudioPath = audio.Path, OutputPath = outputPath, Segments = result.Output!,
            Provenance = provenance, CompletedAt = finished,
        };
        await _wordAlignmentCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<(QualityEvaluationRecord Record, PipelineStageResult Stage)> RunQualityAsync(
        SourceMedia source, string runId, string inputRunId, AudioArtifact audio, IReadOnlyList<VoiceSegment> segments,
        IServiceProvider services, Func<PipelineStage, Task> reportStageAsync, CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Quality).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "quality.json");
        var result = await services.GetRequiredService<IQualityWorker>().RunAsync(new QualityArguments
        {
            RunId = runId, Source = source, InputAudio = audio, Segments = segments, OutputPath = outputPath,
            MinimumDurationSeconds = _options.QualityMinimumDurationSeconds, MaximumDurationSeconds = _options.QualityMaximumDurationSeconds,
            MinimumSnrDb = _options.QualityMinimumSnrDb, RequireTranscript = _options.QualityRequireTranscript,
            RejectOverlap = _options.QualityRejectOverlap, RequireSpeakerMatch = _options.QualityRequireSpeakerMatch,
        }, cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Quality, result, started, finished);
        EnsureCompleted(result, PipelineStage.Quality);
        var provenance = await CreateProvenanceAsync(
            "rules", null, audio.Path, outputPath,
            new
            {
                _options.QualityMinimumDurationSeconds, _options.QualityMaximumDurationSeconds,
                _options.QualityMinimumSnrDb, _options.QualityRequireTranscript,
                _options.QualityRejectOverlap, _options.QualityRequireSpeakerMatch,
            }, cancellationToken).ConfigureAwait(false);
        var record = new QualityEvaluationRecord
        {
            RunId = runId, SourceId = source.Id, InputRunId = inputRunId, Backend = "rules",
            InputAudioPath = audio.Path, OutputPath = outputPath, Segments = result.Output!,
            Provenance = provenance, CompletedAt = finished,
        };
        await _qualityAssessmentCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        foreach (var segment in record.Segments)
            await _segmentCatalog.UpsertAsync(segment, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<AudioArtifact> RequireAudioInputAsync(string sourceId, string? runId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(runId))
            throw new InvalidOperationException("The exact upstream audio run is required.");
        var separation = await _audioSeparationCatalog.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (separation is not null && string.Equals(separation.SourceId, sourceId, StringComparison.Ordinal))
            return separation.Output;
        return (await RequireExtractionAsync(sourceId, runId, cancellationToken).ConfigureAwait(false)).Artifact;
    }

    private Task<AudioExtractionRecord> RequireExtractionAsync(string sourceId, string? runId, CancellationToken cancellationToken) =>
        RequireAsync(_audioExtractionCatalog.GetAsync, sourceId, runId, value => value.SourceId, "Extract", cancellationToken);

    private Task<SpeechDetectionRecord> RequireVadAsync(string sourceId, string? runId, CancellationToken cancellationToken) =>
        RequireAsync(_speechIntervalCatalog.GetAsync, sourceId, runId, value => value.SourceId, "Vad", cancellationToken);

    private Task<SpeakerDiarizationRecord> RequireDiarizationAsync(string sourceId, string? runId, CancellationToken cancellationToken) =>
        RequireAsync(_speakerTurnCatalog.GetAsync, sourceId, runId, value => value.SourceId, "Diarize", cancellationToken);

    private Task<SpeakerIdentificationRecord> RequireIdentificationAsync(string sourceId, string? runId, CancellationToken cancellationToken) =>
        RequireAsync(_speakerMatchCatalog.GetAsync, sourceId, runId, value => value.SourceId, "SpeakerIdentification", cancellationToken);

    private Task<TranscriptionRecord> RequireTranscriptionAsync(string sourceId, string? runId, CancellationToken cancellationToken) =>
        RequireAsync(_transcriptCatalog.GetAsync, sourceId, runId, value => value.SourceId, "Transcribe", cancellationToken);

    private Task<WordAlignmentRecord> RequireAlignmentAsync(string sourceId, string? runId, CancellationToken cancellationToken) =>
        RequireAsync(_wordAlignmentCatalog.GetAsync, sourceId, runId, value => value.SourceId, "Align", cancellationToken);

    private static async Task<T> RequireAsync<T>(
        Func<string, CancellationToken, Task<T?>> getter, string sourceId, string? runId,
        Func<T, string> sourceSelector, string stage, CancellationToken cancellationToken) where T : class
    {
        if (string.IsNullOrWhiteSpace(runId))
            throw new InvalidOperationException($"The exact {stage} run is required.");
        var value = await getter(runId, cancellationToken).ConfigureAwait(false);
        if (value is not null && string.Equals(sourceSelector(value), sourceId, StringComparison.Ordinal))
            return value;
        throw new InvalidOperationException($"The requested {stage} result '{runId}' is unavailable for this source.");
    }

    private async Task<AudioArtifact> ResolveDiarizationAudioAsync(string sourceId, SpeakerDiarizationRecord diarization, CancellationToken cancellationToken)
    {
        var vad = await RequireVadAsync(sourceId, diarization.InputRunId, cancellationToken).ConfigureAwait(false);
        return await RequireAudioInputAsync(sourceId, vad.InputRunId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(SpeakerIdentificationRecord Identification, SpeakerDiarizationRecord Diarization, AudioArtifact Audio)> ResolveTranscriptionInputsAsync(
        string sourceId, TranscriptionRecord transcription, CancellationToken cancellationToken)
    {
        var identification = await RequireIdentificationAsync(sourceId, transcription.InputRunId, cancellationToken).ConfigureAwait(false);
        var diarization = await RequireDiarizationAsync(sourceId, identification.InputRunId, cancellationToken).ConfigureAwait(false);
        var audio = await ResolveDiarizationAudioAsync(sourceId, diarization, cancellationToken).ConfigureAwait(false);
        return (identification, diarization, audio);
    }

    private void ValidateAutomaticProfile()
    {
        if (_options.MaximumAutomaticStage == PipelineStage.Separate && !_options.EnableSeparation)
            throw new InvalidOperationException("MaximumAutomaticStage cannot be Separate when source separation is disabled.");

        foreach (var stage in ProcessingStages.Where(stage => stage <= _options.MaximumAutomaticStage))
        {
            if (stage == PipelineStage.Separate && !_options.EnableSeparation)
                continue;
            EnsureStageConfigured(stage);
        }
    }

    private bool ShouldStopAfter(PipelineStage stage) => stage >= _options.MaximumAutomaticStage;

    private void EnsureStageConfigured(PipelineStage stage)
    {
        if (!_options.IsStageConfigured(stage))
            throw new InvalidOperationException($"Stage '{stage}' is not configured for the '{Profile}' management profile.");
    }

    private static PipelineRunResult CompleteRun(
        string runId, SourceMedia source, ICollection<PipelineStageResult> stages, IReadOnlyList<VoiceSegment>? segments = null)
    {
        foreach (var stage in Enum.GetValues<PipelineStage>())
        {
            if (stages.All(result => result.Stage != stage))
                stages.Add(SkippedStage(stage, "Not executed by this configured pipeline run."));
        }
        return new PipelineRunResult
        {
            RunId = runId, Source = source, Status = WorkerStatus.Completed,
            Stages = stages.OrderBy(result => result.Stage).ToArray(), Segments = segments ?? Array.Empty<VoiceSegment>(),
        };
    }

    private static IReadOnlyList<VoiceSegment> MergeSegments(
        SourceMedia source, AudioArtifact audio, IReadOnlyList<TranscriptSegment> transcripts,
        IReadOnlyList<SpeakerTurn> turns, IReadOnlyList<SpeakerMatch> matches, string runId)
    {
        return transcripts.Select(transcript =>
        {
            var turn = turns
                .Select(candidate => new
                {
                    Turn = candidate,
                    Overlap = Math.Max(0, Math.Min(transcript.EndSeconds, candidate.EndSeconds) - Math.Max(transcript.StartSeconds, candidate.StartSeconds)),
                })
                .Where(candidate => candidate.Overlap > 0)
                .OrderByDescending(candidate => candidate.Overlap)
                .Select(candidate => candidate.Turn)
                .FirstOrDefault();
            var match = turn is null ? null : matches.FirstOrDefault(candidate => candidate.SegmentId == turn.Id);
            return new VoiceSegment
            {
                Id = transcript.Id, SourceId = source.Id, PipelineRunId = runId, AudioPath = audio.Path,
                StartSeconds = transcript.StartSeconds, EndSeconds = transcript.EndSeconds,
                Speaker = turn?.Speaker, TargetSpeaker = match?.TargetSpeaker,
                SpeakerMatch = match?.IsMatch, SpeakerConfidence = match?.Confidence ?? turn?.Confidence,
                Text = transcript.Text, Words = transcript.Words,
                // Dropping a short overlapping turn must not make the retained audio appear clean.
                Quality = new QualityAssessment
                {
                    Overlap = turn?.Overlap == true || turns.Any(other => other.Id != turn?.Id &&
                        Math.Max(transcript.StartSeconds, other.StartSeconds) < Math.Min(transcript.EndSeconds, other.EndSeconds)),
                },
            };
        }).ToArray();
    }

    private static PipelineStageResult CreateStageResult<T>(PipelineStage stage, WorkerResult<T> result, DateTimeOffset startedAt, DateTimeOffset finishedAt) => new()
    {
        Stage = stage, Status = result.Status, Message = result.Message,
        StartedAt = startedAt, FinishedAt = finishedAt, Diagnostics = result.Diagnostics,
    };

    private static PipelineStageResult SkippedStage(PipelineStage stage, string message) => new()
    {
        Stage = stage, Status = WorkerStatus.Skipped, Message = message,
        StartedAt = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow,
    };

    private static void EnsureCompleted<T>(WorkerResult<T> result, PipelineStage stage)
    {
        if (result.Status == WorkerStatus.Completed && result.Output is not null)
            return;
        throw new InvalidOperationException($"Pipeline stage '{stage}' did not complete: {result.Message ?? result.Status.ToString()}.");
    }

    private IReadOnlyList<StageExecutionProvider> GetOnnxExecutionProviders(params string[] profiles) => profiles
        .Select(profile =>
        {
            var options = _options.OnnxSessionPolicy.Resolve(profile);
            return new StageExecutionProvider
            {
                Role = profile,
                Provider = options.ProviderName,
                Device = options.Device,
            };
        })
        .ToArray();

    private static async Task<StageProvenance> CreateProvenanceAsync(
        string backend,
        string? model,
        string? inputPath,
        string? outputPath,
        object configuration,
        CancellationToken cancellationToken,
        IReadOnlyList<StageExecutionProvider>? executionProviders = null)
    {
        return new StageProvenance
        {
            Backend = backend,
            Model = model,
            ConfigurationHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(configuration))).ToLowerInvariant(),
            InputContentHash = await HashFileAsync(inputPath, cancellationToken).ConfigureAwait(false),
            OutputContentHash = await HashFileAsync(outputPath, cancellationToken).ConfigureAwait(false),
            ExecutionProviders = executionProviders ?? Array.Empty<StageExecutionProvider>(),
        };
    }

    private static async Task<string?> HashFileAsync(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
