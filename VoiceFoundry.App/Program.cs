using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Hosting;
using VoiceFoundry.App.Commands;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };
        var cancellationToken = shutdown.Token;

        try
        {
            await using var services = new ServiceCollection()
                .AddVoiceFoundryStandaloneStages()
                .AddScoped<ExecutionCommands>()
                .BuildServiceProvider();
            await using var scope = services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<ExecutionCommands>().TryRunAsync(args, cancellationToken);
            if (result.HasValue)
                return result.Value;

            Console.WriteLine("VoiceFoundry pipeline execution commands:");
            Console.WriteLine("  --extract-audio <sourcePath> <outputDirectory> <databasePath>");
            Console.WriteLine("  --vad-audio <sourcePath> <outputDirectory> <databasePath> <vadOutputPath> [configPath]");
            Console.WriteLine("  --separate-audio <sourcePath> <outputDirectory> <databasePath> <modelPath> [configPath]");
            Console.WriteLine("  --diarize-onnx-audio <sourcePath> <outputDirectory> <databasePath> <segmentationModelPath> <embeddingModelPath> [configPath]");
            Console.WriteLine("  --identify-onnx-audio <sourcePath> <outputDirectory> <databasePath> <modelPath> <enrollmentAudioPath> <speakerTurnsPath> <targetSpeaker> [configPath]");
            Console.WriteLine("  --transcribe-onnx-audio <sourcePath> <outputDirectory> <databasePath> <modelDirectory> <speakerTurnsPath> [language] [configurationPath]");
            Console.WriteLine("  --align-words <audioPath> <transcriptionJson> <outputPath>");
            Console.WriteLine("  --quality-rules <audioPath> <segmentsJson> <outputPath>");
            Console.WriteLine("  --run-pipeline <sourcePath> <databasePath> <outputRoot> [configurationPath]");
            Console.WriteLine("  --export-dataset <databasePath> <outputRoot> <datasetName>");
            if (args.Length == 0 || args is ["--help"] or ["-h"])
                return 0;
            Console.Error.WriteLine("Unknown command or invalid arguments. Use VoiceFoundry.Validation.Workflow for offline validation.");
            return 2;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("VoiceFoundry operation cancelled.");
            return 130;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
