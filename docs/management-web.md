# VoiceFoundry Management Web Host

`VoiceFoundry.Web` is the first management UI milestone. It provides a read-only dashboard over the existing SQLite source and dataset catalogs.

## Run locally

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj
```

The development environment serves the pages without login. The database defaults to `App_Data\voicefoundry.db` beside the Web host output. Override it with `VoiceFoundry__DatabasePath` or the `VoiceFoundry:DatabasePath` configuration key.

## Production access

Outside Development, Razor pages require the management cookie. Configure the administrator password through an environment variable; do not commit it to JSON configuration:

```powershell
$env:VoiceFoundry__AdminPassword = "change-this-before-use"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj
```

`/health/live` and `/health/ready` remain anonymous for process and readiness probes. All catalog pages are protected in production.

## Current scope

- Dashboard summary
- Source catalog and read-only source details
- Exported dataset catalog
- Health and readiness endpoints
- Development bypass and production cookie authentication

Processing jobs, segment review, interval-only audio preview, and dataset export actions are intentionally not exposed until their durable application contracts are implemented.
