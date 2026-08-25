using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Processing.Shared.Python;

namespace VoiceFoundry.Processing.Separation.DemucsPython;

/// <summary>Runs the packaged Demucs Python backend as an external process.</summary>
public sealed class DemucsPythonVocalSeparator : IVocalSeparator
{
    private readonly string _executablePath;
    private readonly string? _workingDirectory;
    private readonly TimeSpan _timeout;

    public DemucsPythonVocalSeparator(
        string executablePath,
        string? workingDirectory = null,
        TimeSpan? timeout = null)
    {
        _executablePath = executablePath;
        _workingDirectory = workingDirectory;
        _timeout = timeout ?? TimeSpan.FromHours(2);
    }

    public string Name => "separation.demucs.python";

    public PipelineStage Stage => PipelineStage.Separate;

    public async Task<WorkerResult<AudioArtifact>> RunAsync(
        SeparateAudioArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            var outputPath = BuildOutputPath(arguments);
            var result = await PythonBackendProcess.RunJsonAsync<PythonAudioArtifact>(
                _executablePath,
                _workingDirectory,
                BuildArguments(arguments, outputPath),
                _timeout,
                cancellationToken).ConfigureAwait(false);

            if (!File.Exists(result.Path))
                throw new FileNotFoundException("The Demucs Python backend did not produce its output audio.", result.Path);

            return WorkerResult<AudioArtifact>.Completed(new AudioArtifact
            {
                Path = Path.GetFullPath(result.Path),
                SampleRate = result.SampleRate,
                Channels = result.Channels,
                Duration = TimeSpan.FromSeconds(result.DurationSeconds),
            }, "Demucs Python produced the requested vocal stem.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<AudioArtifact>.Failed(exception.Message, exception.GetType().Name);
        }
    }

    private static IEnumerable<string> BuildArguments(SeparateAudioArguments arguments, string outputPath)
    {
        var values = new List<string>
        {
            "--input", Path.GetFullPath(arguments.InputAudio.Path),
            "--output-path", outputPath,
            "--model", arguments.ModelPath,
            "--target", arguments.Target,
            "--device", arguments.Device,
            "--shifts", arguments.Shifts.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (arguments.SegmentSeconds is not null)
        {
            values.Add("--segment-seconds");
            values.Add(arguments.SegmentSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return values;
    }

    private static void ValidateArguments(SeparateAudioArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "python", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The Python Demucs worker requires backend 'python', not '{arguments.Backend}'.");
        if (string.IsNullOrWhiteSpace(arguments.InputAudio.Path) || !File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The input audio artifact was not found.", arguments.InputAudio.Path);
        if (string.IsNullOrWhiteSpace(arguments.OutputDirectory))
            throw new ArgumentException("An output directory is required.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.ModelPath))
            throw new ArgumentException("A Demucs model name is required for the Python backend.", nameof(arguments));
        if (arguments.Shifts < 0 || arguments.ExtraArguments.Count != 0)
            throw new NotSupportedException("The packaged Demucs backend accepts non-negative shifts and no untyped extra arguments.");
    }

    private static string BuildOutputPath(SeparateAudioArguments arguments)
    {
        var sourceName = Path.GetFileNameWithoutExtension(arguments.Source.FileName ?? arguments.Source.Path);
        sourceName = Sanitize(string.IsNullOrWhiteSpace(sourceName) ? "audio" : sourceName);
        var sourceId = Sanitize(string.IsNullOrWhiteSpace(arguments.Source.Id) ? "source" : arguments.Source.Id);
        var target = Sanitize(arguments.Target.Trim().ToLowerInvariant());
        return Path.Combine(Path.GetFullPath(arguments.OutputDirectory), $"{sourceName}_{sourceId}_{target}.wav");
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
    }

    private sealed record PythonAudioArtifact
    {
        public required string Path { get; init; }
        public int SampleRate { get; init; }
        public int Channels { get; init; }
        public double DurationSeconds { get; init; }
    }
}
