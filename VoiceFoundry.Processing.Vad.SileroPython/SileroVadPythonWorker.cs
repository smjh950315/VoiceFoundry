using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Processing.Shared.Python;

namespace VoiceFoundry.Processing.Vad.SileroPython;

/// <summary>Runs Silero VAD from the packaged Python backend.</summary>
public sealed class SileroVadPythonWorker : IVadWorker
{
    private readonly string _executablePath;
    private readonly string? _workingDirectory;
    private readonly TimeSpan _timeout;

    public SileroVadPythonWorker(
        string executablePath,
        string? workingDirectory = null,
        TimeSpan? timeout = null)
    {
        _executablePath = executablePath;
        _workingDirectory = workingDirectory;
        _timeout = timeout ?? TimeSpan.FromMinutes(30);
    }

    public string Name => "vad.silero.python";

    public PipelineStage Stage => PipelineStage.Vad;

    public async Task<WorkerResult<IReadOnlyList<SpeechInterval>>> RunAsync(
        VadArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            var intervals = await PythonBackendProcess.RunJsonAsync<PythonSpeechInterval[]>(
                _executablePath,
                _workingDirectory,
                BuildArguments(arguments),
                _timeout,
                cancellationToken).ConfigureAwait(false);

            var result = intervals.Select(interval => new SpeechInterval
            {
                Id = interval.Id,
                StartSeconds = interval.StartSeconds,
                EndSeconds = interval.EndSeconds,
                SpeechProbability = interval.SpeechProbability,
            }).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(arguments.OutputPath))!);
            await File.WriteAllTextAsync(
                arguments.OutputPath,
                System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
                cancellationToken).ConfigureAwait(false);
            return WorkerResult<IReadOnlyList<SpeechInterval>>.Completed(result, "Silero Python detected speech intervals.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<SpeechInterval>>.Failed(exception.Message, exception.GetType().Name);
        }
    }

    private static IEnumerable<string> BuildArguments(VadArguments arguments) => new[]
    {
        "--input", Path.GetFullPath(arguments.InputAudio.Path),
        "--output-path", Path.GetFullPath(arguments.OutputPath),
        "--sample-rate", arguments.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--threshold", arguments.Threshold.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--min-speech-duration-ms", arguments.MinSpeechDurationMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "--min-silence-duration-ms", arguments.MinSilenceDurationMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static void ValidateArguments(VadArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "silero_python", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The Silero Python worker requires backend 'silero_python', not '{arguments.Backend}'.");
        if (string.IsNullOrWhiteSpace(arguments.InputAudio.Path) || !File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The input audio artifact was not found.", arguments.InputAudio.Path);
        if (arguments.SampleRate is not (8_000 or 16_000) || arguments.Threshold is < 0 or > 1)
            throw new ArgumentException("The VAD sample rate and threshold are invalid.", nameof(arguments));
    }

    private sealed record PythonSpeechInterval
    {
        public required string Id { get; init; }
        public double StartSeconds { get; init; }
        public double EndSeconds { get; init; }
        public double? SpeechProbability { get; init; }
    }
}
