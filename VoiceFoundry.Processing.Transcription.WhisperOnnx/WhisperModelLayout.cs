namespace VoiceFoundry.Processing.Transcription.WhisperOnnx;

internal sealed record WhisperModelLayout(
    string RootDirectory,
    string EncoderPath,
    string DecoderPath,
    string VocabularyPath,
    string GenerationConfigPath)
{
    public static WhisperModelLayout Resolve(string modelPath)
    {
        var root = Path.GetFullPath(modelPath);
        if (File.Exists(root))
            root = Directory.GetParent(root)?.FullName ?? throw new DirectoryNotFoundException(root);

        var onnx = Path.Combine(root, "onnx");
        var layout = new WhisperModelLayout(
            root,
            Path.Combine(onnx, "encoder_model.onnx"),
            Path.Combine(onnx, "decoder_model.onnx"),
            Path.Combine(root, "vocab.json"),
            Path.Combine(root, "generation_config.json"));

        foreach (var path in new[]
        {
            layout.EncoderPath,
            layout.DecoderPath,
            layout.VocabularyPath,
            layout.GenerationConfigPath,
        })
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("The Whisper model bundle is missing a required file.", path);
        }

        return layout;
    }
}
