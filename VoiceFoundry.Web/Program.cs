using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Configuration;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Web.Processing;
using VoiceFoundry.Processing.Alignment.Proportional;
using VoiceFoundry.Processing.Diarization.CommunityOnnx;
using VoiceFoundry.Processing.Diarization.SingleSpeaker;
using VoiceFoundry.Processing.Extraction.FFmpeg;
using VoiceFoundry.Processing.Export.Wav;
using VoiceFoundry.Processing.Quality.Rules;
using VoiceFoundry.Processing.Shared.Audio;
using VoiceFoundry.Processing.Separation.CyhOrt;
using VoiceFoundry.Processing.Separation.DemucsPython;
using VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;
using VoiceFoundry.Processing.Transcription.WhisperOnnx;
using VoiceFoundry.Processing.Vad.Energy;
using VoiceFoundry.Processing.Vad.SileroPython;

namespace VoiceFoundry.Web;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddVoiceFoundryBaseConfiguration();
        var configurationPath = GetVoiceFoundryConfigurationPath(args);
        if (configurationPath is not null)
            builder.Configuration.AddJsonFile(configurationPath, optional: false, reloadOnChange: false);
        builder.Configuration.AddEnvironmentVariables();
        builder.Configuration.AddCommandLine(args);
        var voiceFoundry = ResolvedVoiceFoundryConfiguration.Resolve(builder.Configuration);

        #region Processing provider composition
        builder.Services.AddScoped<IAudioExtractor, FFmpegAudioExtractor>();
        RegisterSeparationWorker(builder.Services, voiceFoundry.Pipeline);
        RegisterVadWorker(builder.Services, voiceFoundry.Pipeline);
        RegisterDiarizationWorker(builder.Services, voiceFoundry.Pipeline);
        builder.Services.AddScoped<ISpeakerIdentificationWorker, EcapaOnnxSpeakerIdentificationWorker>();
        builder.Services.AddScoped<ITranscriptionWorker, WhisperOnnxTranscriptionWorker>();
        builder.Services.AddScoped<IWordAlignmentWorker, ProportionalWordAlignmentWorker>();
        builder.Services.AddScoped<IQualityWorker, RulesQualityWorker>();
        builder.Services.AddScoped<IExportWorker, WavDatasetExportWorker>();
        RegisterOnnxReadinessProbes(builder.Services);
        #endregion

        builder.Services.AddVoiceFoundryManagement(voiceFoundry);
        builder.Services.Configure<FormOptions>(options =>
            options.MultipartBodyLengthLimit = voiceFoundry.Upload.MaxUploadBytes);
        builder.Services.AddRazorPages();
        builder.Services.AddHealthChecks();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.LoginPath = "/account/login";
                options.AccessDeniedPath = "/account/login";
                options.Cookie.Name = "VoiceFoundry.Management";
                options.SlidingExpiration = true;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
            });
        builder.Services.AddAuthorization(options =>
        {
            if (IsAuthenticationRequired(builder.Environment, builder.Configuration))
            {
                options.FallbackPolicy = new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .Build();
            }
        });

        var app = builder.Build();
        app.UseExceptionHandler("/error");
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
        }).AllowAnonymous();
        app.MapGet("/health/ready", async (IPipelineReadinessService readinessService, CancellationToken cancellationToken) =>
        {
            var report = await readinessService.GetAsync(cancellationToken);
            return Results.Json(report, statusCode: report.Ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous();

        app.MapGet("/segments/{sourceId}/{segmentId}/preview.wav", async (
            string sourceId,
            string segmentId,
            ISegmentCatalog segmentCatalog,
            CancellationToken cancellationToken) =>
        {
            var segment = await segmentCatalog.GetAsync(sourceId, segmentId, cancellationToken);
            if (segment is null)
                return Results.NotFound();
            try
            {
                var preview = await WaveSegmentClipper.CreateAsync(
                    segment.AudioPath!, segment.StartSeconds, segment.EndSeconds, 60, cancellationToken);
                return Results.File(preview, "audio/wav", enableRangeProcessing: false);
            }
            catch (FileNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InvalidDataException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            catch (IOException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        }).WithName("segment-preview");

        app.MapRazorPages();
        await app.RunAsync();
    }

    internal static bool IsAuthenticationRequired(IWebHostEnvironment environment, IConfiguration configuration) =>
        !environment.IsDevelopment() ||
        bool.TryParse(
            configuration["VoiceFoundry:RequireAuthentication"] ?? configuration["VoiceFoundry:Web:RequireAuthentication"],
            out var required) && required;

    internal static bool IsConfiguredPasswordValid(IConfiguration configuration, string password)
    {
        var configuredPassword = configuration["VoiceFoundry:AdminPassword"] ?? configuration["VoiceFoundry:Web:AdminPassword"];
        if (string.IsNullOrEmpty(configuredPassword) || string.IsNullOrEmpty(password))
            return false;

        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(configuredPassword));
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    internal static ClaimsPrincipal CreateAdministratorPrincipal(string userName) => new(
        new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Role, "Administrator"),
            },
            CookieAuthenticationDefaults.AuthenticationScheme));

    private static string? GetVoiceFoundryConfigurationPath(IReadOnlyList<string> args)
    {
        const string option = "--voicefoundry-config";
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument.StartsWith(option + "=", StringComparison.OrdinalIgnoreCase))
                return ResolveConfigurationPath(argument[(option.Length + 1)..]);
            if (string.Equals(argument, option, StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
                    throw new InvalidOperationException($"{option} requires a JSON file path.");
                return ResolveConfigurationPath(args[index + 1]);
            }
        }
        return null;
    }

    private static string ResolveConfigurationPath(string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);

        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            var candidate = Path.GetFullPath(path, directory.FullName);
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }
        return Path.GetFullPath(path, Directory.GetCurrentDirectory());
    }

    private static void RegisterOnnxReadinessProbes(IServiceCollection services)
    {
        services.AddSingleton<IPipelineStageReadinessProbe>(provider =>
        {
            var options = provider.GetRequiredService<VoiceFoundryPipelineOptions>();
            return new DemucsOnnxReadinessProbe(
                options.SeparationModelPath,
                provider.GetRequiredService<CyhOrtAdapter.Native.IOnnxSessionFactory>());
        });
        services.AddSingleton<IPipelineStageReadinessProbe>(provider =>
        {
            var options = provider.GetRequiredService<VoiceFoundryPipelineOptions>();
            return new CommunityOnnxReadinessProbe(
                options.DiarizationSegmentationModelPath,
                options.DiarizationEmbeddingModelPath,
                provider.GetRequiredService<CyhOrtAdapter.Native.IOnnxSessionFactory>());
        });
        services.AddSingleton<IPipelineStageReadinessProbe>(provider =>
        {
            var options = provider.GetRequiredService<VoiceFoundryPipelineOptions>();
            return new EcapaOnnxReadinessProbe(
                options.SpeakerIdentificationModelPath,
                provider.GetRequiredService<CyhOrtAdapter.Native.IOnnxSessionFactory>());
        });
        services.AddSingleton<IPipelineStageReadinessProbe>(provider =>
        {
            var options = provider.GetRequiredService<VoiceFoundryPipelineOptions>();
            return new WhisperOnnxReadinessProbe(
                options.TranscriptionModelPath,
                provider.GetRequiredService<CyhOrtAdapter.Native.IOnnxSessionFactory>());
        });
    }

    private static void RegisterVadWorker(IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        var backend = options.VadBackend;
        switch (backend.Trim().ToLowerInvariant())
        {
            case "energy":
                services.AddScoped<IVadWorker, EnergyVadWorker>();
                return;

            case "silero_python":
            {
                var executablePath = options.VadExecutablePath;
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    throw new InvalidOperationException(
                        "VoiceFoundry:Pipeline:Stages:Vad:SileroPython:ExecutablePath is required when the VAD backend is 'silero_python'.");
                }

                services.AddScoped<IVadWorker>(_ => new SileroVadPythonWorker(
                    executablePath,
                    options.VadWorkingDirectory,
                    TimeSpan.FromSeconds(options.VadTimeoutSeconds)));
                return;
            }

            default:
                throw new InvalidOperationException(
                    $"Unsupported Web VAD backend '{backend}'. Expected 'energy' or 'silero_python'.");
        }
    }

    private static void RegisterSeparationWorker(IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        if (!options.EnableSeparation)
            return;

        var backend = options.SeparationBackend;
        switch (backend.Trim().ToLowerInvariant())
        {
            case "cyh_ort":
                services.AddScoped<IVocalSeparator, DemucsVocalSeparator>();
                return;
            case "python":
            {
                var executablePath = options.SeparationExecutablePath;
                if (string.IsNullOrWhiteSpace(executablePath))
                    throw new InvalidOperationException("A separation executable path is required for the Python backend.");
                services.AddScoped<IVocalSeparator>(_ => new DemucsPythonVocalSeparator(
                    executablePath,
                    options.SeparationWorkingDirectory,
                    TimeSpan.FromSeconds(options.SeparationTimeoutSeconds)));
                return;
            }
            default:
                throw new InvalidOperationException($"Unsupported Web separation backend '{backend}'. Expected 'cyh_ort' or 'python'.");
        }
    }

    private static void RegisterDiarizationWorker(IServiceCollection services, VoiceFoundryPipelineOptions options)
    {
        services.AddScoped<IJobDiarizationWorkerFactory, WebJobDiarizationWorkerFactory>();
        services.AddSingleton<IDiarizationExecutionProfileReadinessService, WebDiarizationExecutionProfileReadinessService>();
        var backend = options.DiarizationBackend;
        switch (backend.Trim().ToLowerInvariant())
        {
            case "single_speaker":
                services.AddScoped<IDiarizationWorker, SingleSpeakerDiarizationWorker>();
                return;
            case "community1_onnx":
                services.AddScoped<IDiarizationWorker, CommunityOnnxDiarizationWorker>();
                return;
            default:
                throw new InvalidOperationException($"Unsupported Web diarization backend '{backend}'. Expected 'single_speaker' or 'community1_onnx'.");
        }
    }

}
