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
using VoiceFoundry.Processing.Diarization.SingleSpeaker;
using VoiceFoundry.Processing.Extraction.FFmpeg;
using VoiceFoundry.Processing.Vad.Energy;
using VoiceFoundry.Processing.Vad.SileroPython;

namespace VoiceFoundry.Web;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        #region Processing provider composition
        builder.Services.AddScoped<IAudioExtractor, FFmpegAudioExtractor>();
        RegisterVadWorker(builder.Services, builder.Configuration);
        builder.Services.AddScoped<IDiarizationWorker, SingleSpeakerDiarizationWorker>();
        #endregion

        builder.Services.AddVoiceFoundryManagement(builder.Configuration);
        builder.Services.Configure<FormOptions>(options =>
            options.MultipartBodyLengthLimit = VoiceFoundryUploadDefaults.ResolveMaxUploadBytes(builder.Configuration));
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
        app.MapGet("/health/ready", async (
            IManagementQueryService queryService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var overview = await queryService.GetOverviewAsync(cancellationToken);
                return Results.Ok(new
                {
                    status = "ready",
                    sourceCount = overview.Sources.Count,
                    datasetCount = overview.Datasets.Count,
                    database = "available",
                });
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
                return Results.Problem(
                    title: "VoiceFoundry management database is unavailable.",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).AllowAnonymous();

        app.MapRazorPages();
        await app.RunAsync();
    }

    internal static bool IsAuthenticationRequired(IWebHostEnvironment environment, IConfiguration configuration) =>
        !environment.IsDevelopment() ||
        bool.TryParse(configuration["VoiceFoundry:RequireAuthentication"], out var required) && required;

    internal static bool IsConfiguredPasswordValid(IConfiguration configuration, string password)
    {
        var configuredPassword = configuration["VoiceFoundry:AdminPassword"];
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

    private static void RegisterVadWorker(IServiceCollection services, IConfiguration configuration)
    {
        var backend = configuration["VoiceFoundry:Processing:VadBackend"] ?? "energy";
        switch (backend.Trim().ToLowerInvariant())
        {
            case "energy":
                services.AddScoped<IVadWorker, EnergyVadWorker>();
                return;

            case "silero_python":
            {
                var executablePath = configuration["VoiceFoundry:Processing:SileroVadPython:ExecutablePath"];
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    throw new InvalidOperationException(
                        "VoiceFoundry:Processing:SileroVadPython:ExecutablePath is required when VadBackend is 'silero_python'.");
                }

                var workingDirectory = configuration["VoiceFoundry:Processing:SileroVadPython:WorkingDirectory"];
                var timeoutSeconds = ParsePositiveInt(
                    configuration["VoiceFoundry:Processing:SileroVadPython:TimeoutSeconds"],
                    1800,
                    "Silero VAD timeout");
                services.AddScoped<IVadWorker>(_ => new SileroVadPythonWorker(
                    ResolveConfiguredPath(executablePath),
                    ResolveOptionalConfiguredPath(workingDirectory),
                    TimeSpan.FromSeconds(timeoutSeconds)));
                return;
            }

            default:
                throw new InvalidOperationException(
                    $"Unsupported Web VAD backend '{backend}'. Expected 'energy' or 'silero_python'.");
        }
    }

    private static string ResolveConfiguredPath(string path) =>
        Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));

    private static string? ResolveOptionalConfiguredPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : ResolveConfiguredPath(path);

    private static int ParsePositiveInt(string? value, int defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!int.TryParse(value, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"{name} must be a positive integer.");
        return parsed;
    }
}
