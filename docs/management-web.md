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

The Web and CLI hosts now use the same durable `AvailablePipelineExecutor`. It can execute and rerun every configured processing stage from extraction through quality, persists the exact upstream run ID at every boundary, and records backend/model/configuration/input/output provenance. The default Web profile deliberately stops automatic jobs after development single-speaker diarization, preserving the current no-model setup. Set `VoiceFoundry:Pipeline:MaximumAutomaticStage` to a later stage only after configuring its providers and all prerequisites.

Provider selection is explicit; the host never chooses an implementation by probing installed packages. Use `VoiceFoundry:Processing:VadBackend` (`energy` or `silero_python`), `VoiceFoundry:Processing:DiarizationBackend` (`single_speaker` or `community_onnx`), and optionally enable separation with `VoiceFoundry:Processing:EnableSeparation`. Continuing through quality additionally requires an ECAPA model, enrollment audio and target-speaker name, a Whisper model directory, the proportional alignment backend, and quality rules. Use absolute model and enrollment paths in shared host configuration.

Each available stage can be rerun independently, and a completed stage job exposes `Run next stage`. That action consumes the selected job's persisted result rather than silently switching to the newest result for the source. Completed, failed, and cancelled job history can be removed; persisted stage metadata is retained. Queued and running jobs are protected. Review and export remain skipped because their concrete workflow and authorization persistence are not implemented.

The CLI can run the same configured executor:

```powershell
dotnet run --project VoiceFoundry.App -- --run-pipeline <source-path> <database-path> <output-root> [configuration-path]
```
