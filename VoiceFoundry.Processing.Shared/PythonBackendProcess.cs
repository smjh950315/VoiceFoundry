using System.Diagnostics;
using System.Text.Json;

namespace VoiceFoundry.Processing.Shared.Python;

/// <summary>Runs a packaged Python backend and decodes its JSON result.</summary>
/// <summary>Runs a packaged processing executable and decodes its JSON result.</summary>
public static class PythonBackendProcess
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<T> RunJsonAsync<T>(
        string executablePath,
        string? workingDirectory,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("A Python backend executable path is required.", nameof(executablePath));
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("The Python backend executable was not found.", executablePath);
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The Python backend timeout must be positive.");

        var startInfo = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(executablePath),
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Path.GetDirectoryName(Path.GetFullPath(executablePath))!
                : Path.GetFullPath(workingDirectory),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException($"Could not start Python backend '{executablePath}'.");

        var standardOutputTask = process.StandardOutput.ReadToEndAsync();
        var standardErrorTask = process.StandardError.ReadToEndAsync();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                throw;
            throw new TimeoutException($"Python backend '{Path.GetFileName(executablePath)}' exceeded its {timeout.TotalSeconds:0.#} second timeout.");
        }

        var standardOutput = await standardOutputTask.ConfigureAwait(false);
        var standardError = await standardErrorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(standardError) ? standardOutput.Trim() : standardError.Trim();
            throw new InvalidOperationException(
                $"Python backend '{Path.GetFileName(executablePath)}' exited with code {process.ExitCode}: {detail}");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(standardOutput, JsonOptions)
                ?? throw new InvalidDataException("The Python backend returned an empty JSON result.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The Python backend returned invalid JSON: {standardOutput.Trim()}", exception);
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
