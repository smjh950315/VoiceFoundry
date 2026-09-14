using CyhOrtAdapter.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;

/// <summary>Validates the configured ECAPA graph contract without running speaker identification.</summary>
public sealed class EcapaOnnxReadinessProbe : IPipelineStageReadinessProbe
{
    private readonly string? _modelPath;
    private readonly IOnnxSessionFactory _sessionFactory;
    private readonly object _sync = new();
    private long _cachedLength = -1;
    private DateTime _cachedLastWriteUtc;
    private PipelineStageReadinessProbeResult? _cachedResult;

    public EcapaOnnxReadinessProbe(string? modelPath)
        : this(modelPath, new ConfiguredOnnxSessionFactory(OnnxSessionPolicy.CpuOnly))
    {
    }

    public EcapaOnnxReadinessProbe(
        string? modelPath,
        IOnnxSessionFactory sessionFactory)
    {
        _modelPath = string.IsNullOrWhiteSpace(modelPath) ? null : Path.GetFullPath(modelPath);
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
    }

    public PipelineStage Stage => PipelineStage.SpeakerIdentification;

    public ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_modelPath is null || !File.Exists(_modelPath))
        {
            return ValueTask.FromResult(new PipelineStageReadinessProbeResult(
                false,
                "The configured ECAPA ONNX model was not found."));
        }

        long fileLength;
        DateTime lastWriteUtc;
        try
        {
            var file = new FileInfo(_modelPath);
            fileLength = file.Length;
            lastWriteUtc = file.LastWriteTimeUtc;
        }
        catch (Exception exception)
        {
            return ValueTask.FromResult(new PipelineStageReadinessProbeResult(
                false,
                $"The configured ECAPA ONNX model cannot be inspected: {exception.Message}"));
        }

        lock (_sync)
        {
            if (_cachedResult is not null &&
                _cachedLength == fileLength &&
                _cachedLastWriteUtc == lastWriteUtc)
            {
                return ValueTask.FromResult(_cachedResult);
            }

            try
            {
                using var session = _sessionFactory.Create(
                    _modelPath,
                    OnnxSessionProfiles.SpeakerIdentification,
                    "VoiceFoundry.Readiness");
                EcapaOnnxSpeakerIdentificationWorker.ValidateModel(session);
                var executionProvider = session.ExecutionProvider.Device is null
                    ? session.ExecutionProvider.ProviderName
                    : $"{session.ExecutionProvider.ProviderName}/{session.ExecutionProvider.Device}";
                _cachedResult = new PipelineStageReadinessProbeResult(
                    true,
                    $"ECAPA ONNX input and embedding-output contract validated with {executionProvider}.");
            }
            catch (Exception exception)
            {
                _cachedResult = new PipelineStageReadinessProbeResult(
                    false,
                    $"The configured ECAPA ONNX model is incompatible: {exception.Message}");
            }

            _cachedLength = fileLength;
            _cachedLastWriteUtc = lastWriteUtc;
            return ValueTask.FromResult(_cachedResult);
        }
    }
}
