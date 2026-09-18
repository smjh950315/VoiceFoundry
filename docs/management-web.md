# VoiceFoundry Management Web Host

`VoiceFoundry.Web` is the management host for source media, pipeline jobs, and dataset readiness.

See the [configuration reference](configuration.md) for the complete key list,
source precedence, path rules, provider profiles, and copyable development and
Quality-stage examples.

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

`/health/live` and `/health/ready` remain anonymous for process and readiness probes. Liveness only proves that the process responds. Readiness verifies the database, output paths, registered providers, and every model/executable/enrollment file required through `VoiceFoundry:Pipeline:MaximumAutomaticStage`. ONNX-backed stages additionally create each configured model-role session and validate its graph contract through the selected CPU/OpenVINO profile; model filenames, roles, and provider/device diagnostics are reported without exposing absolute deployment paths. It returns HTTP 503 with a stage report when that configured profile is incomplete or incompatible. The same report is visible on `/Readiness`. All catalog pages are protected in production.

## Current scope

- Dashboard summary
- Source catalog and source details
- Source upload with validation, hashing, and catalog registration
- Durable pipeline queue with progress, job details, cancellation, per-stage reruns, and terminal-job history removal
- Separate segment catalog with server-side filtering, sorting, paging, exact-interval audio preview, review, authorization, and enrollment controls
- Authorized idempotent WAV dataset export and exported-dataset catalog
- Representative-validation review with exact-interval playback, M4 error decomposition, and recognized/reference transcript comparison
- Health and readiness endpoints
- Development bypass and production cookie authentication

The Web and CLI hosts now use the same durable `AvailablePipelineExecutor`. It can execute and rerun every configured processing stage from extraction through quality, persists the exact upstream run ID at every boundary, and records backend/model/configuration/input/output provenance. The copyable development profile stops automatic jobs after development single-speaker diarization and disables optional separation so it requires no model. Set `VoiceFoundry:Pipeline:MaximumAutomaticStage` to a later stage only after configuring its providers and all prerequisites.

Load a complete local or deployment profile from one JSON file with `--voicefoundry-config`. Environment variables and explicit command-line configuration keys retain higher precedence than values in that file:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config .dotnet\representative-validation\voicefoundry.representative.local.json
```

Provider selection is explicit; the host never chooses an implementation by probing installed packages. Use `VoiceFoundry:Processing:VadBackend` (`energy` or `silero_python`), `VoiceFoundry:Processing:DiarizationBackend` (`single_speaker` or `community1_onnx`), and optionally enable separation with `VoiceFoundry:Processing:EnableSeparation`. Continuing through quality additionally requires a compatible ECAPA model, enrollment audio and target-speaker name, a Whisper model directory, the proportional alignment backend, and quality rules. Use absolute model and enrollment paths in shared host configuration, and use the verified sources and ECAPA tensor contract in the [local model guide](../models/README.md). The readiness endpoint loads ECAPA metadata once per model file revision and rejects graphs whose input or embedding-output contract is incompatible.

Each available stage can be rerun independently, and a completed stage job exposes `Run next stage`. That action consumes the selected job's persisted result rather than silently switching to the newest result for the source. Completed, failed, and cancelled job history can be removed. Related segment deletion is an explicit, unchecked-by-default option and matches only segments whose origin job/run ID is the deleted job; the job and segment rows are removed atomically. Persisted stage metadata, processing artifacts, source media, and already exported datasets are retained. Queued and running jobs are protected.

Sources can be removed from the management catalog from either the source list or source details page. By default, related segments, processing metadata, source media, generated artifacts, and exported datasets are retained. An explicit, unchecked-by-default option atomically removes the source's segments, stage-run metadata, and terminal job history with the source catalog entry. Source media, generated artifacts, and exported datasets are always retained, and any queued or running job blocks source removal.

Quality-stage output is materialized in the segment catalog with the pipeline execution ID that produced it; for Web-managed processing this is the durable job ID. Schema version 2 backfills existing segments from their latest matching persisted Quality record. The Segments page displays that origin, links it when matching job history still exists, and supports a full or partial job-ID filter. A direct CLI run or deleted job history retains the execution ID without presenting a dead job link. Records that cannot be matched to Quality provenance remain readable as `Legacy segment` until Quality is rerun. Review and authorization remain independent decisions with reviewer identity, notes/reason, and timestamps. Enrollment selection is allowed only when authorization is `Authorized`, quality is accepted, review is `Approved`, and the target-speaker match is true. The UI reports the actual first unmet gate and automatically clears an existing enrollment selection if a later decision makes the segment ineligible. Preview requests return a newly framed WAV containing only the stored segment interval; the full source artifact is never served by the preview endpoint.

The Segments page provides a no-reload listening queue for manual review. One shared player follows the selected row, optional notes are preserved, and `Approved`, `NeedsRevision`, or `Rejected` decisions are saved asynchronously before the visible review and enrollment-gate states are updated. Keyboard controls are `Space` for play/pause, `A`/`V`/`R` for the three review decisions, and `J`/`K` for next/previous. Automatic advance can be disabled. `Remove` deletes only the current catalog segment by default; an unchecked-by-default option expands the confirmed removal to every segment from the same source. The affected queue rows disappear without a page reload. Authorization intentionally remains a separate explicit action under `Manage`; a listening decision never grants permission to use the audio.

The separate Validation page reads only the report configured through `VoiceFoundry:Validation:LatestM7ReportPath`. M7 report schema version 2 supplies the exact evaluated audio path, M4 missed-speech/false-alarm/speaker-confusion intervals, speaker mappings, and matched or unmatched M6 transcript comparisons. Each row displays its start/end time and plays a newly clipped WAV; transcription rows show recognized text beside validation text when reference labels exist. The preview handler resolves case and item IDs from the configured report instead of accepting an arbitrary filesystem path. Rerun `--m7-evaluate` when an older report does not contain review evidence.

For a local review session, pass the report as an ordinary ASP.NET configuration override:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --VoiceFoundry:Validation:LatestM7ReportPath=<m7-report.json>
```

The Datasets page exports the current enrollment selections to `VoiceFoundry:Export:OutputPath`. A dataset name identifies one immutable request path: retrying identical inputs verifies and reuses the existing manifest and audio hashes, while different inputs at the same name are rejected instead of overwritten. Export uses a private staging directory and publishes it atomically only after every interval and manifest has been written. The manifest records source/segment IDs, source-relative intervals, text, target speaker, input/output hashes, configuration hash, run ID, requester, and creation time.

The CLI can run the same configured executor:

```powershell
dotnet run --project VoiceFoundry.App -- --run-pipeline <source-path> <database-path> <output-root> [configuration-path]
```
