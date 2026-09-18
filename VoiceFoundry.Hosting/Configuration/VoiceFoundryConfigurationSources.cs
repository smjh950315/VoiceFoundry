using Microsoft.Extensions.Configuration;

namespace VoiceFoundry.Hosting.Configuration;

/// <summary>Loads the portable VoiceFoundry baseline before host-specific overlays.</summary>
public static class VoiceFoundryConfigurationSources
{
    public const string BaseConfigurationRelativePath = "config/voicefoundry.base.json";

    public static IConfigurationBuilder AddVoiceFoundryBaseConfiguration(this IConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var path = FindBaseConfigurationPath();
        return builder.AddJsonFile(path, optional: false, reloadOnChange: false);
    }

    public static string FindBaseConfigurationPath()
    {
        var outputCandidate = Path.Combine(
            AppContext.BaseDirectory,
            BaseConfigurationRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(outputCandidate))
            return outputCandidate;

        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            var candidate = Path.Combine(
                directory.FullName,
                BaseConfigurationRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException(
            $"The portable VoiceFoundry base configuration '{BaseConfigurationRelativePath}' was not found.",
            outputCandidate);
    }
}
