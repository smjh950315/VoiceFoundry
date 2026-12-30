# VoiceFoundry Management Web Host

`VoiceFoundry.Web` is the management host for source media, pipeline jobs, and dataset readiness.

See the [configuration reference](configuration.md) for the complete key list,
source precedence, path rules, provider profiles, and copyable development and
Quality-stage examples.

## Run locally

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj `
  --launch-profile VoiceFoundry.Web.Local
```

The Local environment loads `VoiceFoundry.Web/appsettings.local.json`, serves
the pages without login, and exposes every supported structured Web setting in
one editable file. Its database, uploads, pipeline artifacts, and datasets are
isolated below `App_Data\local`, with a default 2 GiB request limit. Keep empty
model and executable paths until the related backend is selected, and never
commit passwords or other secrets.

## Production access

Outside Development and Local, Razor pages require the management cookie. Configure the administrator password through an environment variable; do not commit it to JSON configuration:

```powershell
$env:VoiceFoundry__Web__AdminPassword = "change-this-before-use"
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj
```

`/health/live` and `/health/ready` remain anonymous for process and readiness probes. Liveness only proves that the process responds. Readiness verifies the database, output paths, registered providers, and every model/executable/enrollment file required through `VoiceFoundry:Pipeline:MaximumAutomaticStage`. ONNX-backed stages additionally create each configured model-role session and validate its graph contract through the selected CPU/OpenVINO profile; model filenames, roles, and provider/device diagnostics are reported without exposing absolute deployment paths. It returns HTTP 503 with a stage report when that configured profile is incomplete or incompatible. The same report is visible on `/Readiness`. All catalog pages are protected in production.

## Current scope

- Dashboard summary
- Source catalog and source details
- Source upload with validation, hashing, and catalog registration
- Durable pipeline queue with progress, job details, cancellation, per-stage reruns, and terminal-job history removal
- Separate segment catalog with server-side filtering, sorting, paging, exact-interval audio preview, review, authorization, and enrollment controls
- Review center with separate entry points for local M7 error analysis and persisted segment approval
- Authorized idempotent WAV dataset export and exported-dataset catalog
- Representative-validation review with exact-interval playback, M4 error decomposition, and recognized/reference transcript comparison
- Browser-only subtitle role annotator for local video, UTF-8 SRT/WebVTT, and reusable JSON export
- Health and readiness endpoints
- Development/Local bypass and production cookie authentication

The **字幕標註** page lets an operator open a local video and UTF-8 SRT or
WebVTT subtitle file, seek to each cue, add role labels, and assign one role per
cue. Export downloads a versioned JSON file with the media filenames, role IDs
and names, and each cue's source-relative start/end seconds, text, and assigned
role ID (`null` when unassigned). The same JSON can be imported to resume work;
the video must be selected again. The browser does not upload these files or
write annotations into the segment catalog or M7 validation data. Browser
playback depends on its supported video codecs; MP4 or WebM is recommended.
The **覆核中心** links to two independent workspaces: M7 error analysis and
persisted segment approval. The separate **M7 覆核** page can import a local M7 schema-v3 report or a
previously exported review JSON directly; subtitles or an annotation JSON are
optional, read-only context. A local video is needed only for playback, and
must be reselected after reopening review JSON. Its M4 diarization error intervals
and timed M6 transcript differences form a paged review queue: each item shows
the exact start/end time, reference and prediction, matching subtitle cues,
and a focused evidence and decision panel beside a compact queue. Selecting a
queue item does not start playback; its play action is constrained to the
selected error interval, independent of the optional subtitle list. M4 items
also offer a context-play
action covering 1.5 seconds on either side (clamped to the media bounds), with
the original error interval highlighted separately. The queue can be sorted by
error duration without changing its exported order or M7 scoring. M4 entries
under the configurable duration threshold (0.1 seconds by default) are hidden
from the view, not removed from the report or DER; set the threshold to zero
to show them. An M4 speaker-confusion card can play a containing M6 reference
segment and record an explicit human confirmation that its entire interval
contains only the named speaker. Only fully contained confusion errors with
the same reference speaker can then be hidden by the separate, reversible
M6-coverage filter. Missed speech and false alarms are never hidden by this
evidence, because speaker identity does not establish speech presence at every
instant. The review JSON stores the M6 confirmation with its source comparison
ID and interval; the CSV records the covering M6 IDs. Neither changes the M4
decision or DER. If two speakers overlap but end at different times, mark the
whole M6 interval `overlap_needs_isolation`, record their end times in the M6
note, and leave the M4 confusion visible. A later single-speaker tail is not
evidence that the whole M6 interval was single-speaker. The page can export
only these marked intervals and notes as an isolated-speaker review worklist;
it does not synthesize per-speaker audio, make a separation-based judgment, or
change scoring. The audio-isolation review workflow still requires separately
supplied or generated per-speaker
tracks. Older review JSON without full M6 comparisons still imports,
but has no speaker-confirmation candidates; re-import the source M7 report to
create them. If a short interval remains inaudible or ambiguous in context,
choose the M4-only
`uncertain_short` decision (and optionally note why); it is not an exclusion
from scoring. Review decisions and notes can
be exported as a separate JSON file and re-imported later; exact timepoints can
also be exported as CSV. Neither import changes speaker labels automatically,
and no report, annotation, or media is uploaded to the server. M5 aggregate
speaker-identification metrics do not currently provide per-error intervals to
this queue.
M6 text differences additionally offer a human-confirmed cross-cue boundary
decision, including missing/unexpected predictions whose words occur in an
adjacent segment. Matched text differences also offer same-reading,
same-meaning orthography, work-specific proper-noun spelling, and
punctuation/format-only decisions. Reviewers should note the related cue/M6
items for boundary differences, or the canonical spelling for proper nouns.
These are review categories, not automatic changes to the M7 CER or reference
labels.

The Web and CLI hosts now use the same durable `AvailablePipelineExecutor`. It can execute and rerun every configured processing stage from extraction through quality, persists the exact upstream run ID at every boundary, and records backend/model/configuration/input/output provenance. The copyable development profile stops automatic jobs after development single-speaker diarization and disables optional separation so it requires no model. Set `VoiceFoundry:Pipeline:MaximumAutomaticStage` to a later stage only after configuring its providers and all prerequisites.

Load an additional local or deployment overlay from one JSON file with
`--voicefoundry-config`. It is merged over the active appsettings profile;
environment variables and explicit command-line configuration keys retain
higher precedence:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --voicefoundry-config config\local\voicefoundry.assets.json
```

See [local assets](local-assets.md) for private overlay setup and storage scope.

Provider selection is explicit; the host never chooses an implementation by probing installed packages. Use `VoiceFoundry:Pipeline:Stages:Vad:Backend` (`energy` or `silero_python`), `VoiceFoundry:Pipeline:Stages:Diarization:Backend` (`single_speaker` or `community1_onnx`), and `VoiceFoundry:Pipeline:Stages:Separation:Enabled` for optional separation. Continuing through quality additionally requires a compatible ECAPA model, enrollment audio and target-speaker name, a Whisper model directory, the proportional alignment backend, and quality rules. Use absolute model and enrollment paths in shared host configuration, and use the verified sources and ECAPA tensor contract in the [local model guide](../models/README.md). The readiness endpoint loads ECAPA metadata once per model file revision and rejects graphs whose input or embedding-output contract is incompatible.

Each available stage can be rerun independently, and a completed stage job exposes `Run next stage`. That action consumes the selected job's persisted result rather than silently switching to the newest result for the source. Completed, failed, and cancelled job history can be removed. Related segment deletion is an explicit, unchecked-by-default option and matches only segments whose origin job/run ID is the deleted job; the job and segment rows are removed atomically. Persisted stage metadata, processing artifacts, source media, and already exported datasets are retained. Queued and running jobs are protected.

Sources can be removed from the management catalog from either the source list or source details page. By default, related segments, processing metadata, source media, generated artifacts, and exported datasets are retained. An explicit, unchecked-by-default option atomically removes the source's segments, stage-run metadata, and terminal job history with the source catalog entry. Source media, generated artifacts, and exported datasets are always retained, and any queued or running job blocks source removal.

Quality-stage output is materialized in the segment catalog with the pipeline execution ID that produced it; for Web-managed processing this is the durable job ID. Schema version 2 backfills existing segments from their latest matching persisted Quality record. The Segments page displays that origin, links it when matching job history still exists, and supports a full or partial job-ID filter. A direct CLI run or deleted job history retains the execution ID without presenting a dead job link. Records that cannot be matched to Quality provenance remain readable as `Legacy segment` until Quality is rerun. Review and authorization remain independent decisions with reviewer identity, notes/reason, and timestamps. Enrollment selection is allowed only when authorization is `Authorized`, quality is accepted, review is `Approved`, and the target-speaker match is true. The UI reports the actual first unmet gate and automatically clears an existing enrollment selection if a later decision makes the segment ineligible. Preview requests return a newly framed WAV containing only the stored segment interval; the full source artifact is never served by the preview endpoint.

SQLite schema version 3 saves each completed quality run and its managed segments in one transaction. Reruns retain human decisions when the source and segment IDs, input audio hash, interval, transcript, word timings, and speaker labels match. If the new quality result makes a selected segment ineligible, enrollment is cleared. When reviewed material changes, or a legacy row has no verifiable audio hash, the previous segment and its decisions are archived in `segment_decision_history`. The replacement starts with review and authorization pending. Deleting a segment also deletes its archived decisions.

A retry using the same quality run ID must keep the same source and include every managed segment still attributed to that run. A retry that omits one rolls back, preserving the original run and its decisions. Word confidence can change while review and enrollment carry forward when the reviewed words and timings stay the same and the segment remains eligible.

The Segments page provides a no-reload listening queue for manual review. The review center opens it directly with a pending or needs-revision filter. A focused panel shows the selected segment's full transcript, exact interval, speakers, quality, authorization, enrollment gate, and shared audio player beside a compact queue. Optional notes are submitted with `Approved`, `NeedsRevision`, or `Rejected`; the visible review and gate states update only after the server saves the decision. Keyboard controls are `Space` for play/pause, `A`/`V`/`R` for the three review decisions, and `J`/`K` for next/previous. Automatic advance can be disabled. `Remove` is under the separate segment-management disclosure and deletes only the current catalog segment by default; an unchecked-by-default option expands the confirmed removal to every segment from the same source. The affected queue rows disappear without a page reload. Authorization intentionally remains a separate explicit action under `Manage`; a listening decision never grants permission to use the audio. Browser draft recovery and cross-page next-pending navigation are planned follow-up work.

The separate Validation page reads only the report configured through `VoiceFoundry:Validation:LatestM7ReportPath`. M7 report schema version 3 supplies the evaluation mode, hashes of the exact evaluated artifacts, evaluated audio path, collar-aware M4 missed-speech/false-alarm/speaker-confusion intervals, one-to-one speaker mappings, and aggregated matched or unmatched M6 transcript comparisons. Each row displays its start/end time and plays a newly clipped WAV; transcription rows show recognized text beside validation text when reference labels exist. The preview handler resolves case and item IDs from the configured report instead of accepting an arbitrary filesystem path. Rerun `--m7-evaluate` when an older report does not contain review evidence.

For a local review session, pass the report as an ordinary ASP.NET configuration override:

```powershell
dotnet run --project VoiceFoundry.Web\VoiceFoundry.Web.csproj -- `
  --VoiceFoundry:Validation:LatestM7ReportPath=<m7-report.json>
```

The Datasets page exports the current enrollment selections to `VoiceFoundry:Storage:DatasetOutputPath`. A dataset name identifies one immutable request path: retrying identical inputs verifies and reuses the existing manifest and audio hashes, while different inputs at the same name are rejected instead of overwritten. Export uses a private staging directory and publishes it atomically only after every interval and manifest has been written. The manifest records source/segment IDs, source-relative intervals, text, target speaker, input/output hashes, configuration hash, run ID, requester, and creation time.

The CLI can run the same configured executor:

```powershell
dotnet run --project VoiceFoundry.App -- --run-pipeline <source-path> <database-path> <output-root> [configuration-path]
```
