using Microsoft.Extensions.Configuration;

namespace VoiceFoundry.Hosting;

/// <summary>Safe defaults shared by upload configuration and multipart request limits.</summary>
public static class VoiceFoundryUploadDefaults
{
    public const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;

    public static readonly IReadOnlySet<string> AllowedExtensions = new HashSet<string>(
        new[] { ".aac", ".flac", ".m4a", ".mkv", ".mp3", ".mp4", ".ogg", ".wav", ".webm" },
        StringComparer.OrdinalIgnoreCase);

    public static long ResolveMaxUploadBytes(IConfiguration configuration)
    {
        var configured = configuration["VoiceFoundry:MaxUploadBytes"] ?? configuration["VoiceFoundry:Web:MaxUploadBytes"];
        if (string.IsNullOrWhiteSpace(configured))
            return MaxUploadBytes;
        if (!long.TryParse(configured, out var value) || value <= 0)
            throw new InvalidDataException("VoiceFoundry:Web:MaxUploadBytes must be a positive integer.");
        return value;
    }
}
