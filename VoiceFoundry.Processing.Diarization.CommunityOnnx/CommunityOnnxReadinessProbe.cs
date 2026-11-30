using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Diarization.CommunityOnnx;

/// <summary>Validates both Community-1 ONNX graphs through their independently selected providers.</summary>
public sealed class CommunityOnnxReadinessProbe : IPipelineStageReadinessProbe
{
    private readonly OnnxModelContractProbe _segmentation;
    private readonly OnnxModelContractProbe _embedding;

    public CommunityOnnxReadinessProbe(
        string? segmentationModelPath,
        string? embeddingModelPath,
        IOnnxSessionFactory sessionFactory)
    {
        _segmentation = new OnnxModelContractProbe(
            "Community-1 segmentation ONNX",
            segmentationModelPath,
            OnnxSessionProfiles.DiarizationSegmentation,
            "VoiceFoundry.Readiness.DiarizationSegmentation",
            sessionFactory,
            CommunityOnnxDiarizationWorker.ValidateSegmentationModel);
        _embedding = new OnnxModelContractProbe(
            "Community-1 embedding ONNX",
            embeddingModelPath,
            OnnxSessionProfiles.DiarizationEmbedding,
            "VoiceFoundry.Readiness.DiarizationEmbedding",
            sessionFactory,
            CommunityOnnxDiarizationWorker.ValidateEmbeddingModel);
    }

    public PipelineStage Stage => PipelineStage.Diarize;

    public ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        var segmentation = _segmentation.Check(cancellationToken);
        if (!segmentation.Ready)
            return ValueTask.FromResult(new PipelineStageReadinessProbeResult(false, segmentation.Message));

        var embedding = _embedding.Check(cancellationToken);
        return ValueTask.FromResult(new PipelineStageReadinessProbeResult(
            embedding.Ready,
            embedding.Ready ? $"{segmentation.Message} {embedding.Message}" : embedding.Message));
    }
}
