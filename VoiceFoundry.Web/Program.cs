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
using VoiceFoundry.Workers.Diarization;
using VoiceFoundry.Workers.FFmpeg;
using VoiceFoundry.Workers.Vad;

namespace VoiceFoundry.Web;

public static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        #region All worker implementations are registered here
        builder.Services.AddScoped<IAudioExtractor, FFmpegAudioExtractor>();
        builder.Services.AddScoped<IVadWorker, EnergyVadWorker>();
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
}
