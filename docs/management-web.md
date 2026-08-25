# VoiceFoundry Management Web Host

`VoiceFoundry.Web` is the management host for source media, pipeline jobs, and dataset readiness.

## Run locally

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj
```

The development environment serves the pages without login. The database defaults to `App_Data\voicefoundry.db` beside the Web host output. Uploads are configured under `App_Data\uploads`, and pipeline artifacts under `App_Data\pipeline`, with a default 2 GiB request limit. Override them with `VoiceFoundry__DatabasePath` / `VoiceFoundry__UploadPath` / `VoiceFoundry__Pipeline__OutputPath` / `VoiceFoundry__MaxUploadBytes` or the corresponding `VoiceFoundry:DatabasePath` / `VoiceFoundry:UploadPath` / `VoiceFoundry:Pipeline:OutputPath` / `VoiceFoundry:MaxUploadBytes` configuration keys.

## Production access

Outside Development, Razor pages require the management cookie. Configure the administrator password through an environment variable; do not commit it to JSON configuration:

```powershell
$env:VoiceFoundry__AdminPassword = "change-this-before-use"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj
```

`/health/live` and `/health/ready` remain anonymous for process and readiness probes. All catalog pages are protected in production.

## Current scope

- Dashboard summary
- Source catalog and source details
- Source upload with validation, hashing, and catalog registration
- Durable pipeline queue with progress, job details, cancellation, per-stage reruns, and terminal-job history removal
- Exported dataset catalog
- Health and readiness endpoints
- Development bypass and production cookie authentication

The available Web profile is intentionally explicit: FFmpeg extraction, a configured VAD provider (`energy` by default or `silero_python`), and development single-speaker diarization. Select the provider with `VoiceFoundry:Processing:VadBackend`; Silero additionally requires `VoiceFoundry:Processing:SileroVadPython:ExecutablePath`. Each available stage can be rerun independently, and a completed stage job has a `Run next stage` action that consumes that job's persisted result metadata. VAD consumes the selected extraction result and diarization consumes the selected VAD result. Completed, failed, and cancelled job history can be removed; persisted stage metadata is retained. Queued and running jobs are protected. Separation, target-speaker identification, transcription, quality, review, and export remain visible as skipped stages until their model and review configuration is supplied to a host profile.
