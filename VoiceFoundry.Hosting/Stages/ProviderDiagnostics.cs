using VoiceFoundry.Core.Models;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;
using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.Hosting.Stages;

/// <summary>Exposes intermediate provider results for model-free regression checks.</summary>
internal static class ProviderDiagnostics
{
    internal static float[] ResampleLinear(float[] samples, int sourceRate, int targetRate) =>
        WaveAudioReader.ResampleLinear(samples, sourceRate, targetRate);

    internal static float[] ResampleSincHann(float[] samples, int sourceRate, int targetRate) =>
        WaveAudioReader.ResampleSincHann(samples, sourceRate, targetRate);

    internal static float[] ComputeKaldiFilterBank(float[] samples, int frameCount) =>
        KaldiFilterBank.Compute(samples, frameCount);

    internal static float[] SelectMaskedFeatureFrames(float[] features, int featureFrameCount, IReadOnlyList<bool> activity) =>
        CommunityOnnxDiarizationWorker.SelectMaskedFeatureFrames(features, featureFrameCount, activity);

    internal static IReadOnlyList<WorkerDiagnostic> AssessSpeakerCount(IReadOnlyList<SpeakerTurn> turns, DiarizationArguments arguments) =>
        CommunityOnnxDiarizationWorker.AssessSpeakerCount(turns, arguments);
}
