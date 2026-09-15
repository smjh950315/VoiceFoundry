using System.Security.Cryptography;
using System.Text.Json;
using CyhOrtAdapter.Native;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Validates and snapshots the M4 settings that must remain stable for a queued job.</summary>
public sealed class PipelineJobDiarizationConfigurationFactory
{
    private readonly VoiceFoundryPipelineOptions _options;

    public PipelineJobDiarizationConfigurationFactory(VoiceFoundryPipelineOptions options) =>
        _options = options;

    public PipelineJobDiarizationConfiguration Create(PipelineJobDiarizationOptions? requested = null)
    {
        var threshold = requested?.EmbeddingDistanceThreshold ?? _options.DiarizationEmbeddingDistanceThreshold;
        var expected = requested is null ? _options.ExpectedSpeakerCount : requested.ExpectedSpeakerCount;
        var minimum = requested is null ? _options.MinimumSpeakerCount : requested.MinimumSpeakerCount;
        var maximum = requested is null ? _options.MaximumSpeakerCount : requested.MaximumSpeakerCount;
        Validate(threshold, expected, minimum, maximum);

        var providers = string.Equals(_options.DiarizationBackend, "community1_onnx", StringComparison.OrdinalIgnoreCase)
            ? new[]
            {
                ResolveProvider(OnnxSessionProfiles.DiarizationSegmentation),
                ResolveProvider(OnnxSessionProfiles.DiarizationEmbedding),
            }
            : Array.Empty<StageExecutionProvider>();
        var value = new PipelineJobDiarizationConfiguration
        {
            Backend = _options.DiarizationBackend,
            SegmentationModelPath = _options.DiarizationSegmentationModelPath,
            EmbeddingModelPath = _options.DiarizationEmbeddingModelPath,
            EmbeddingDistanceThreshold = threshold,
            ExpectedSpeakerCount = expected,
            MinimumSpeakerCount = minimum,
            MaximumSpeakerCount = maximum,
            ExecutionProviders = providers,
            ConfigurationHash = string.Empty,
        };
        return value with { ConfigurationHash = Hash(value) };
    }

    private StageExecutionProvider ResolveProvider(string role)
    {
        var provider = _options.OnnxSessionPolicy.Resolve(role);
        return new StageExecutionProvider
        {
            Role = role,
            Provider = provider.ProviderName,
            Device = provider.Device,
        };
    }

    private static void Validate(double threshold, int? expected, int? minimum, int? maximum)
    {
        if (double.IsNaN(threshold) || double.IsInfinity(threshold) || threshold is <= 0 or >= 2)
            throw new ArgumentOutOfRangeException(nameof(threshold), "M4 embedding-distance threshold must be greater than 0 and less than 2.");
        if (expected is <= 0 || minimum is <= 0 || maximum is <= 0)
            throw new ArgumentOutOfRangeException(nameof(expected), "Speaker-count values must be positive when supplied.");
        if (minimum is { } min && maximum is { } max && min > max)
            throw new ArgumentException("Minimum speaker count cannot exceed maximum speaker count.");
        if (expected is { } exact && minimum is { } lower && exact < lower)
            throw new ArgumentException("Expected speaker count cannot be lower than minimum speaker count.");
        if (expected is { } exactMaximum && maximum is { } upper && exactMaximum > upper)
            throw new ArgumentException("Expected speaker count cannot exceed maximum speaker count.");
    }

    private static string Hash(PipelineJobDiarizationConfiguration value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value with { ConfigurationHash = string.Empty });
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
