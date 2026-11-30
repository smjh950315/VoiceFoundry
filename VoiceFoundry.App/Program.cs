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
            var result = await ExecutionCommands.TryRunAsync(args, cancellationToken)
                ?? await OfflineValidationCommands.TryRunAsync(args, cancellationToken);
            if (result.HasValue)
                return result.Value;

            Console.WriteLine("VoiceFoundry host commands:");
            Console.WriteLine("  --extract-audio <sourcePath> <outputDirectory> <databasePath>");
            Console.WriteLine("  --extract-smoke <databasePath> <workspaceDirectory>");
            Console.WriteLine("  --vad-audio <sourcePath> <outputDirectory> <databasePath> <vadOutputPath> [configPath]");
            Console.WriteLine("  --vad-smoke <databasePath> <workspaceDirectory> [configPath]");
            Console.WriteLine("  --separate-audio <sourcePath> <outputDirectory> <databasePath> <modelPath> [configPath]");
            Console.WriteLine("  --separate-smoke <databasePath> <workspaceDirectory> <modelPath> [configPath]");
            Console.WriteLine("  --diarize-smoke <databasePath> <workspaceDirectory> [configPath]");
            Console.WriteLine("  --diarize-onnx-smoke <databasePath> <workspaceDirectory> <segmentationModelPath> <embeddingModelPath> [configPath]");
            Console.WriteLine("  --diarize-onnx-audio <sourcePath> <outputDirectory> <databasePath> <segmentationModelPath> <embeddingModelPath> [configPath]");
            Console.WriteLine("  --identify-onnx-smoke <databasePath> <workspaceDirectory> <modelPath> [configPath]");
            Console.WriteLine("  --identify-onnx-audio <sourcePath> <outputDirectory> <databasePath> <modelPath> <enrollmentAudioPath> <speakerTurnsPath> <targetSpeaker> [configPath]");
            Console.WriteLine("  --transcribe-onnx-smoke <databasePath> <workspaceDirectory> <modelDirectory>");
            Console.WriteLine("  --transcribe-onnx-audio <sourcePath> <outputDirectory> <databasePath> <modelDirectory> <speakerTurnsPath> [language] [configurationPath]");
            Console.WriteLine("  --align-words <audioPath> <transcriptionJson> <outputPath>");
            Console.WriteLine("  --quality-rules <audioPath> <segmentsJson> <outputPath>");
            Console.WriteLine("  --inspect-onnx <modelPath> [cpu|openvino] [CPU|GPU]");
            Console.WriteLine("  --data-smoke <databasePath>");
            Console.WriteLine("  --m7-evaluate <manifestPath> [reportPath]");
            Console.WriteLine("  --run-pipeline <sourcePath> <databasePath> <outputRoot> [configurationPath]");
            Console.WriteLine("  --export-dataset <databasePath> <outputRoot> <datasetName>");
            Console.WriteLine("  --export-smoke <databasePath> <workspaceDirectory>");
            return 0;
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
