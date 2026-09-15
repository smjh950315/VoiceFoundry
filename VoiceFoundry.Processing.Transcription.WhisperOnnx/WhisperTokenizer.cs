using System.Text;
using System.Text.Json;

namespace VoiceFoundry.Processing.Transcription.WhisperOnnx;

internal sealed class WhisperTokenizer
{
    private readonly Dictionary<int, string> _vocabulary;
    private readonly Dictionary<int, string> _languageTokens;
    private readonly int _taskToken;
    private readonly int _startToken;
    private readonly int _eosToken;
    private readonly int _noTimestampsToken;
    private readonly HashSet<int> _suppressedTokens;
    private readonly HashSet<int> _beginSuppressedTokens;
    private readonly Dictionary<char, byte> _byteDecoder;

    private WhisperTokenizer(
        Dictionary<int, string> vocabulary,
        Dictionary<int, string> languageTokens,
        int taskToken,
        int startToken,
        int eosToken,
        int noTimestampsToken,
        HashSet<int> suppressedTokens,
        HashSet<int> beginSuppressedTokens)
    {
        _vocabulary = vocabulary;
        _languageTokens = languageTokens;
        _taskToken = taskToken;
        _startToken = startToken;
        _eosToken = eosToken;
        _noTimestampsToken = noTimestampsToken;
        _suppressedTokens = suppressedTokens;
        _beginSuppressedTokens = beginSuppressedTokens;
        _byteDecoder = BuildByteDecoder();
    }

    public int EosToken => _eosToken;

    public IReadOnlySet<int> SuppressedTokens => _suppressedTokens;

    public IReadOnlySet<int> BeginSuppressedTokens => _beginSuppressedTokens;

    public static WhisperTokenizer Load(WhisperModelLayout layout)
    {
        using var vocabDocument = JsonDocument.Parse(File.ReadAllText(layout.VocabularyPath));
        var vocabulary = new Dictionary<int, string>();
        foreach (var item in vocabDocument.RootElement.EnumerateObject())
            vocabulary[item.Value.GetInt32()] = item.Name;

        using var generationDocument = JsonDocument.Parse(File.ReadAllText(layout.GenerationConfigPath));
        var generation = generationDocument.RootElement;
        var languageTokens = new Dictionary<int, string>();
        foreach (var item in generation.GetProperty("lang_to_id").EnumerateObject())
            languageTokens[item.Value.GetInt32()] = item.Name.Trim('<', '|', '>');

        var taskToken = generation.GetProperty("task_to_id").GetProperty("transcribe").GetInt32();
        var startToken = generation.GetProperty("decoder_start_token_id").GetInt32();
        var eosToken = generation.GetProperty("eos_token_id").GetInt32();
        var noTimestampsToken = generation.GetProperty("no_timestamps_token_id").GetInt32();
        var suppressed = new HashSet<int>();
        foreach (var item in generation.GetProperty("suppress_tokens").EnumerateArray())
            suppressed.Add(item.GetInt32());
        var beginSuppressed = new HashSet<int>();
        foreach (var item in generation.GetProperty("begin_suppress_tokens").EnumerateArray())
            beginSuppressed.Add(item.GetInt32());

        return new WhisperTokenizer(
            vocabulary,
            languageTokens,
            taskToken,
            startToken,
            eosToken,
            noTimestampsToken,
            suppressed,
            beginSuppressed);
    }

    public long[] CreatePrompt(string language)
    {
        if (string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Whisper language auto-detection is not implemented in M6; provide a language code.");

        var match = _languageTokens.FirstOrDefault(item =>
            string.Equals(item.Value, language.Trim().ToLowerInvariant(), StringComparison.OrdinalIgnoreCase));
        if (match.Key == 0 && !_languageTokens.ContainsKey(0))
            throw new ArgumentException($"The Whisper generation config has no language token for '{language}'.", nameof(language));

        return new[] { (long)_startToken, (long)match.Key, (long)_taskToken, (long)_noTimestampsToken };
    }

    public string Decode(IEnumerable<int> tokenIds)
    {
        var encoded = new StringBuilder();
        foreach (var tokenId in tokenIds)
        {
            if (!_vocabulary.TryGetValue(tokenId, out var token) || token.StartsWith("<|", StringComparison.Ordinal))
                continue;
            encoded.Append(token);
        }

        var bytes = new List<byte>(encoded.Length);
        foreach (var character in encoded.ToString())
        {
            if (_byteDecoder.TryGetValue(character, out var value))
                bytes.Add(value);
            else
                bytes.AddRange(Encoding.UTF8.GetBytes(new[] { character }));
        }

        return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
    }

    private static Dictionary<char, byte> BuildByteDecoder()
    {
        var byteEncoder = new Dictionary<byte, char>();
        var bytes = new List<int>();
        for (var value = '!'; value <= '~'; value++) bytes.Add(value);
        for (var value = '¡'; value <= '¬'; value++) bytes.Add(value);
        for (var value = '®'; value <= 'ÿ'; value++) bytes.Add(value);

        var characters = new List<int>(bytes);
        var extra = 0;
        for (var value = 0; value < 256; value++)
        {
            if (!bytes.Contains(value))
            {
                bytes.Add(value);
                characters.Add(256 + extra++);
            }
        }

        for (var index = 0; index < bytes.Count; index++)
            byteEncoder[(byte)bytes[index]] = (char)characters[index];

        return byteEncoder.ToDictionary(item => item.Value, item => item.Key);
    }
}
