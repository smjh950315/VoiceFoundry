namespace VoiceFoundry.Hosting;

/// <summary>Resolved local storage settings for Web UI source uploads.</summary>
public sealed record VoiceFoundryUploadOptions(string UploadPath, long MaxUploadBytes);
