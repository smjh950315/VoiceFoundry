using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

public sealed class PipelineReadinessService : IPipelineReadinessService
{
    private readonly ISourceCatalog _sources;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly VoiceFoundryPipelineOptions _pipeline;
    private readonly VoiceFoundryDatasetExportOptions _export;
    private readonly PipelineJobDiarizationConfigurationFactory _configurationFactory;
    private readonly IDiarizationExecutionProfileReadinessService _diarizationReadiness;
    private readonly VoiceFoundryValidationOptions _validation;
    private readonly IReadOnlyList<IPipelineStageReadinessProbe> _providerProbes;

    public PipelineReadinessService(
        ISourceCatalog sources,
        IServiceScopeFactory scopeFactory,
        VoiceFoundryPipelineOptions pipeline,
        VoiceFoundryDatasetExportOptions export,
        PipelineJobDiarizationConfigurationFactory configurationFactory,
        IDiarizationExecutionProfileReadinessService diarizationReadiness,
        VoiceFoundryValidationOptions validation,
        IEnumerable<IPipelineStageReadinessProbe> providerProbes)
    {
        _sources = sources;
        _scopeFactory = scopeFactory;
        _pipeline = pipeline;
        _export = export;
        _configurationFactory = configurationFactory;
        _diarizationReadiness = diarizationReadiness;
        _validation = validation;
        _providerProbes = providerProbes.ToArray();
    }

    public async Task<PipelineReadinessReport> GetAsync(CancellationToken cancellationToken = default)
    {
        var databaseReady = await CheckDatabaseAsync(cancellationToken).ConfigureAwait(false);
        var pipelineOutputReady = Directory.Exists(_pipeline.OutputRoot);
        var datasetOutputReady = Directory.Exists(_export.OutputRoot) || Directory.Exists(Path.GetDirectoryName(_export.OutputRoot));
        var separationFilesReady = CheckSeparationFiles();
        var separationUsesOnnx = _pipeline.EnableSeparation &&
            string.Equals(_pipeline.SeparationBackend, "cyh_ort", StringComparison.OrdinalIgnoreCase);
        var separationProviderReadiness = separationUsesOnnx && separationFilesReady
            ? await CheckProviderAsync(PipelineStage.Separate, cancellationToken).ConfigureAwait(false)
            : null;
        var diarizationConfiguration = _configurationFactory.Create();
        var diarizationUsesOnnx = string.Equals(
            _pipeline.DiarizationBackend,
            "community1_onnx",
            StringComparison.OrdinalIgnoreCase);
        var diarizationProfiles = diarizationUsesOnnx
            ? await _diarizationReadiness.CheckAllAsync(cancellationToken).ConfigureAwait(false)
            : Array.Empty<DiarizationExecutionProfileReadiness>();
        var defaultDiarizationReadiness = diarizationProfiles.FirstOrDefault(profile =>
            string.Equals(profile.Id, diarizationConfiguration.ExecutionProfileId, StringComparison.OrdinalIgnoreCase));
        var speakerFilesReady = CheckSpeakerFiles();
        var speakerProviderReadiness = speakerFilesReady
            ? await CheckProviderAsync(PipelineStage.SpeakerIdentification, cancellationToken).ConfigureAwait(false)
            : null;
        var whisperFilesReady = CheckWhisperFiles();
        var transcriptionProviderReadiness = whisperFilesReady
            ? await CheckProviderAsync(PipelineStage.Transcribe, cancellationToken).ConfigureAwait(false)
            : null;
        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var stages = new[]
        {
            Check(PipelineStage.Extract, true, services.GetService<IAudioExtractor>() is not null, "FFmpeg extraction provider registered."),
            CheckSeparation(services, separationFilesReady, separationProviderReadiness),
            Check(PipelineStage.Vad, true, _pipeline.IsStageConfigured(PipelineStage.Vad) && services.GetService<IVadWorker>() is not null && CheckVadFiles(), VadMessage()),
            CheckDiarization(services, defaultDiarizationReadiness),
            Check(
                PipelineStage.SpeakerIdentification,
                true,
                _pipeline.IsStageConfigured(PipelineStage.SpeakerIdentification) &&
                    services.GetService<ISpeakerIdentificationWorker>() is not null &&
                    speakerFilesReady &&
                    speakerProviderReadiness?.Ready == true,
                speakerFilesReady
                    ? speakerProviderReadiness?.Message ?? "No speaker-identification provider readiness probe is registered."
                    : "ECAPA model, enrollment audio, target speaker, and provider are required."),
            CheckTranscription(services, whisperFilesReady, transcriptionProviderReadiness),
            Check(PipelineStage.Align, true, _pipeline.IsStageConfigured(PipelineStage.Align) && services.GetService<IWordAlignmentWorker>() is not null, "Proportional alignment provider registered."),
            Check(PipelineStage.Quality, true, _pipeline.IsStageConfigured(PipelineStage.Quality) && services.GetService<IQualityWorker>() is not null, "Rules quality provider registered."),
            new PipelineStageReadiness { Stage = PipelineStage.Review, Ready = services.GetService<VoiceFoundry.Application.Management.ISegmentManagementService>() is not null, Message = "Manual review and authorization workflow." },
            new PipelineStageReadiness { Stage = PipelineStage.Export, Ready = services.GetService<IExportWorker>() is not null && datasetOutputReady, Message = "Authorized WAV dataset export provider and output path." },
        };
        var requiredReady = stages.Where(stage => stage.RequiredForAutomaticRun).All(stage => stage.Ready);
        var validation = await M7ReportSummaryReader.ReadAsync(_validation.LatestM7ReportPath, cancellationToken).ConfigureAwait(false);
        return new PipelineReadinessReport
        {
            Ready = databaseReady && pipelineOutputReady && datasetOutputReady && requiredReady,
            MaximumAutomaticStage = _pipeline.MaximumAutomaticStage,
            DatabaseReady = databaseReady,
            PipelineOutputReady = pipelineOutputReady,
            DatasetOutputReady = datasetOutputReady,
            DiarizationConfiguration = diarizationConfiguration,
            DiarizationExecutionProfiles = diarizationProfiles,
            DiarizationValidation = validation,
            Stages = stages,
            CheckedAt = DateTimeOffset.UtcNow,
        };
    }

    private PipelineStageReadiness Check(PipelineStage stage, bool processingStage, bool ready, string message) => new()
    {
        Stage = stage,
        RequiredForAutomaticRun = processingStage && stage <= _pipeline.MaximumAutomaticStage &&
            !(stage == PipelineStage.Separate && !_pipeline.EnableSeparation),
        Ready = ready,
        Message = ready ? message : $"Not ready: {message}",
    };

    private PipelineStageReadiness CheckSeparation(
        IServiceProvider services,
        bool filesReady,
        PipelineStageReadinessProbeResult? providerReadiness)
    {
        if (!_pipeline.EnableSeparation)
            return new PipelineStageReadiness { Stage = PipelineStage.Separate, Ready = true, Message = "Optional source separation is disabled." };

        var usesOnnx = string.Equals(_pipeline.SeparationBackend, "cyh_ort", StringComparison.OrdinalIgnoreCase);
        var providerReady = !usesOnnx || providerReadiness?.Ready == true;
        var message = !filesReady
            ? "Configured separation model/executable and provider are required."
            : usesOnnx
                ? providerReadiness?.Message ?? "No HT-Demucs ONNX readiness probe is registered."
                : "Configured Python separation executable and provider are ready.";
        return Check(PipelineStage.Separate, true,
            _pipeline.IsStageConfigured(PipelineStage.Separate) &&
                services.GetService<IVocalSeparator>() is not null &&
                filesReady &&
                providerReady,
            message);
    }

    private bool CheckSeparationFiles() => !_pipeline.EnableSeparation ||
        (string.Equals(_pipeline.SeparationBackend, "python", StringComparison.OrdinalIgnoreCase)
            ? File.Exists(_pipeline.SeparationExecutablePath)
            : File.Exists(_pipeline.SeparationModelPath));

    private bool CheckVadFiles() => !string.Equals(_pipeline.VadBackend, "silero_python", StringComparison.OrdinalIgnoreCase) || File.Exists(_pipeline.VadExecutablePath);

    private string VadMessage() => string.Equals(_pipeline.VadBackend, "silero_python", StringComparison.OrdinalIgnoreCase)
        ? "Silero executable and provider are required."
        : "Energy VAD provider registered.";

    private string DiarizationMessage() => string.Equals(_pipeline.DiarizationBackend, "community1_onnx", StringComparison.OrdinalIgnoreCase)
        ? "Community-1 segmentation/embedding models and provider are required."
        : "Single-speaker development provider registered.";

    private PipelineStageReadiness CheckDiarization(
        IServiceProvider services,
        DiarizationExecutionProfileReadiness? profileReadiness)
    {
        var usesOnnx = string.Equals(_pipeline.DiarizationBackend, "community1_onnx", StringComparison.OrdinalIgnoreCase);
        var providerReady = !usesOnnx || profileReadiness?.Ready == true;
        var message = usesOnnx
            ? profileReadiness?.Message ?? "The default M4 execution profile was not preflighted."
            : DiarizationMessage();
        return Check(
            PipelineStage.Diarize,
            true,
            _pipeline.IsStageConfigured(PipelineStage.Diarize) &&
                services.GetService<IDiarizationWorker>() is not null &&
                providerReady,
            message);
    }

    private bool CheckSpeakerFiles() => File.Exists(_pipeline.SpeakerIdentificationModelPath) && _pipeline.EnrollmentAudioPaths.All(File.Exists);

    private async ValueTask<PipelineStageReadinessProbeResult?> CheckProviderAsync(
        PipelineStage stage,
        CancellationToken cancellationToken)
    {
        var probes = _providerProbes.Where(probe => probe.Stage == stage).ToArray();
        if (probes.Length == 0)
            return null;

        var messages = new List<string>(probes.Length);
        foreach (var probe in probes)
        {
            var result = await probe.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (!result.Ready)
                return result;
            messages.Add(result.Message);
        }

        return new PipelineStageReadinessProbeResult(
            true,
            string.Join(" ", messages));
    }

    private bool CheckWhisperFiles()
    {
        if (string.IsNullOrWhiteSpace(_pipeline.TranscriptionModelPath))
            return false;
        var root = _pipeline.TranscriptionModelPath;
        return File.Exists(Path.Combine(root, "onnx", "encoder_model.onnx")) &&
            File.Exists(Path.Combine(root, "onnx", "decoder_model.onnx")) &&
            File.Exists(Path.Combine(root, "vocab.json")) &&
            File.Exists(Path.Combine(root, "generation_config.json"));
    }

    private PipelineStageReadiness CheckTranscription(
        IServiceProvider services,
        bool filesReady,
        PipelineStageReadinessProbeResult? providerReadiness)
    {
        var message = !filesReady
            ? "Whisper model directory and provider are required."
            : providerReadiness?.Message ?? "No Whisper ONNX readiness probe is registered.";
        return Check(
            PipelineStage.Transcribe,
            true,
            _pipeline.IsStageConfigured(PipelineStage.Transcribe) &&
                services.GetService<ITranscriptionWorker>() is not null &&
                filesReady &&
                providerReadiness?.Ready == true,
            message);
    }

    private async Task<bool> CheckDatabaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _sources.ListAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
