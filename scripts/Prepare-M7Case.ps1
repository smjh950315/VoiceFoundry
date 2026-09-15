[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ManifestPath,

    [Parameter(Mandatory)]
    [string]$CaseId,

    [Parameter(Mandatory)]
    [string]$OutputRunId,

    [Parameter(Mandatory)]
    [string]$ExtractedAudioPath,

    [Parameter(Mandatory)]
    [string]$VadPath,

    [Parameter(Mandatory)]
    [string]$DiarizationPath,

    [Parameter(Mandatory)]
    [string]$SpeakerMatchesPath,

    [Parameter(Mandatory)]
    [string]$TranscriptionPath,

    [Parameter(Mandatory)]
    [string]$DatabasePath,

    [string]$TranscriptionDatabasePath = '',

    [string]$TranscriptionConfigurationPath = '',

    [string]$TranscriptionStatePath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-RequiredFile {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    $resolved = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
        throw "$Description was not found: $resolved"
    }
    if ((Get-Item -LiteralPath $resolved).Length -eq 0) {
        throw "$Description was empty: $resolved"
    }
    return $resolved
}

function Read-JsonArray {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    try {
        $document = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
    }
    catch {
        throw "$Description is not valid JSON: $Path. $($_.Exception.Message)"
    }
    if ($null -eq $document -or $null -eq $document.Count) {
        throw "$Description must contain a JSON array: $Path"
    }
    return ,$document
}

function Copy-VerifiedArtifact {
    param(
        [Parameter(Mandatory)]
        [string]$Role,

        [Parameter(Mandatory)]
        [string]$Source,

        [Parameter(Mandatory)]
        [string]$Destination
    )

    $sourceHash = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash.ToLowerInvariant()
    Copy-Item -LiteralPath $Source -Destination $Destination
    $destinationHash = (Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sourceHash -ne $destinationHash) {
        throw "SHA-256 verification failed after copying $Role to $Destination"
    }
    return [pscustomobject][ordered]@{
        role = $Role
        source_path = $Source
        destination_path = $Destination
        length_bytes = (Get-Item -LiteralPath $Destination).Length
        sha256 = $destinationHash
    }
}

if ($OutputRunId -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$' -or $OutputRunId.Contains('..')) {
    throw 'OutputRunId may contain only letters, digits, period, underscore, and hyphen, and cannot contain "..".'
}

$manifestFullPath = Resolve-RequiredFile -Path $ManifestPath -Description 'M7 manifest'
$manifestDirectory = Split-Path -Parent $manifestFullPath
$manifest = Get-Content -Raw -LiteralPath $manifestFullPath | ConvertFrom-Json
$matchingCases = @($manifest.cases | Where-Object { [string]$_.case_id -eq $CaseId })
if ($matchingCases.Count -ne 1) {
    throw "Expected exactly one manifest case named '$CaseId', but found $($matchingCases.Count)."
}
$validationCase = $matchingCases[0]

$extractedAudioFullPath = Resolve-RequiredFile -Path $ExtractedAudioPath -Description 'Extracted audio'
$vadFullPath = Resolve-RequiredFile -Path $VadPath -Description 'VAD artifact'
$diarizationFullPath = Resolve-RequiredFile -Path $DiarizationPath -Description 'Diarization artifact'
$speakerMatchesFullPath = Resolve-RequiredFile -Path $SpeakerMatchesPath -Description 'Speaker-identification artifact'
$transcriptionFullPath = Resolve-RequiredFile -Path $TranscriptionPath -Description 'Transcription artifact'
$databaseFullPath = Resolve-RequiredFile -Path $DatabasePath -Description 'M1-M5 database'

$transcriptionDatabaseFullPath = if ([string]::IsNullOrWhiteSpace($TranscriptionDatabasePath)) {
    $null
}
else {
    Resolve-RequiredFile -Path $TranscriptionDatabasePath -Description 'M6 transcription database'
}
$transcriptionConfigurationFullPath = if ([string]::IsNullOrWhiteSpace($TranscriptionConfigurationPath)) {
    $null
}
else {
    Resolve-RequiredFile -Path $TranscriptionConfigurationPath -Description 'M6 configuration'
}
$transcriptionStateFullPath = if ([string]::IsNullOrWhiteSpace($TranscriptionStatePath)) {
    $null
}
else {
    Resolve-RequiredFile -Path $TranscriptionStatePath -Description 'M6 run state'
}

$vad = Read-JsonArray -Path $vadFullPath -Description 'VAD artifact'
$diarization = Read-JsonArray -Path $diarizationFullPath -Description 'Diarization artifact'
$speakerMatches = Read-JsonArray -Path $speakerMatchesFullPath -Description 'Speaker-identification artifact'
$transcription = Read-JsonArray -Path $transcriptionFullPath -Description 'Transcription artifact'

if ($diarization.Count -ne $transcription.Count) {
    throw "Diarization/transcription count mismatch: $($diarization.Count) versus $($transcription.Count)."
}

$timestampMismatchCount = 0
$emptyTranscriptCount = 0
for ($index = 0; $index -lt $diarization.Count; $index++) {
    $turn = $diarization[$index]
    $segment = $transcription[$index]
    if ([math]::Abs([double]$turn.startSeconds - [double]$segment.startSeconds) -gt 0.000001 -or
        [math]::Abs([double]$turn.endSeconds - [double]$segment.endSeconds) -gt 0.000001) {
        $timestampMismatchCount++
    }
    if ([string]::IsNullOrWhiteSpace([string]$segment.text)) {
        $emptyTranscriptCount++
    }
}
if ($timestampMismatchCount -ne 0) {
    throw "Diarization/transcription timestamp mismatch in $timestampMismatchCount segment(s)."
}

$runsDirectory = if ([string]::IsNullOrWhiteSpace([string]$manifest.runs_directory)) {
    'runs'
}
else {
    [string]$manifest.runs_directory
}
$caseRunRoot = [IO.Path]::GetFullPath((Join-Path $manifestDirectory (Join-Path $runsDirectory $CaseId)))
$destinationRoot = [IO.Path]::GetFullPath((Join-Path $caseRunRoot $OutputRunId))
$caseRunPrefix = $caseRunRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $destinationRoot.StartsWith($caseRunPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Destination must stay below the case run directory: $caseRunRoot"
}
if (Test-Path -LiteralPath $destinationRoot) {
    throw "The destination run already exists and will not be overwritten: $destinationRoot"
}

$audioDirectory = Join-Path $destinationRoot 'audio'
$stagesDirectory = Join-Path $destinationRoot 'stages'
$provenanceDirectory = Join-Path $destinationRoot 'provenance'
New-Item -ItemType Directory -Path $audioDirectory, $stagesDirectory, $provenanceDirectory | Out-Null

$copiedArtifacts = @()
$copiedArtifacts += Copy-VerifiedArtifact -Role 'extracted_audio' -Source $extractedAudioFullPath -Destination (Join-Path $audioDirectory 'extracted.wav')
$copiedArtifacts += Copy-VerifiedArtifact -Role 'vad' -Source $vadFullPath -Destination (Join-Path $stagesDirectory 'vad.json')
$copiedArtifacts += Copy-VerifiedArtifact -Role 'diarization' -Source $diarizationFullPath -Destination (Join-Path $stagesDirectory 'diarization.json')
$copiedArtifacts += Copy-VerifiedArtifact -Role 'speaker_identification' -Source $speakerMatchesFullPath -Destination (Join-Path $stagesDirectory 'speaker-identification.json')
$copiedArtifacts += Copy-VerifiedArtifact -Role 'transcription' -Source $transcriptionFullPath -Destination (Join-Path $stagesDirectory 'transcription.json')
$copiedArtifacts += Copy-VerifiedArtifact -Role 'm1_m5_database' -Source $databaseFullPath -Destination (Join-Path $destinationRoot 'database.sqlite')
if ($null -ne $transcriptionDatabaseFullPath) {
    $copiedArtifacts += Copy-VerifiedArtifact -Role 'm6_database' -Source $transcriptionDatabaseFullPath -Destination (Join-Path $provenanceDirectory 'm6.sqlite')
}
if ($null -ne $transcriptionConfigurationFullPath) {
    $copiedArtifacts += Copy-VerifiedArtifact -Role 'm6_configuration' -Source $transcriptionConfigurationFullPath -Destination (Join-Path $provenanceDirectory 'm6-run-config.json')
}
if ($null -ne $transcriptionStateFullPath) {
    $copiedArtifacts += Copy-VerifiedArtifact -Role 'm6_state' -Source $transcriptionStateFullPath -Destination (Join-Path $provenanceDirectory 'm6-run-state.json')
}

$assembly = [ordered]@{
    schema_version = 1
    case_id = $CaseId
    output_run_id = $OutputRunId
    assembled_at = [datetimeoffset]::UtcNow.ToString('O')
    provisional = $true
    warning = 'This bundle combines M1-M5 artifacts from one run with M6 artifacts from a separate run. It is suitable for calibration diagnostics, not proof of one end-to-end durable run.'
    validation = [ordered]@{
        vad_count = $vad.Count
        diarization_count = $diarization.Count
        speaker_match_count = $speakerMatches.Count
        transcription_count = $transcription.Count
        transcription_empty_count = $emptyTranscriptCount
        diarization_transcription_timestamp_mismatch_count = $timestampMismatchCount
    }
    artifacts = $copiedArtifacts
}
$assemblyPath = Join-Path $destinationRoot 'assembly.json'
$assembly | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $assemblyPath -Encoding utf8

$relativeRunDirectory = (Join-Path (Join-Path $runsDirectory $CaseId) $OutputRunId).Replace('\', '/')
$validationCase.run_directory = $relativeRunDirectory
$validationCase.artifacts.extracted_audio = 'audio/extracted.wav'
$validationCase.artifacts.vad = 'stages/vad.json'
$validationCase.artifacts.diarization = 'stages/diarization.json'
$validationCase.artifacts.speaker_matches = 'stages/speaker-identification.json'
$validationCase.artifacts.transcription = 'stages/transcription.json'
$validationCase.artifacts.database = 'database.sqlite'

$backupName = 'manifest.before-{0}.json' -f ([datetimeoffset]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
$backupPath = Join-Path $manifestDirectory $backupName
Copy-Item -LiteralPath $manifestFullPath -Destination $backupPath
$temporaryManifestPath = "$manifestFullPath.tmp"
$manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $temporaryManifestPath -Encoding utf8
Move-Item -LiteralPath $temporaryManifestPath -Destination $manifestFullPath -Force

Write-Host "Prepared provisional M7 run: $destinationRoot" -ForegroundColor Green
Write-Host "Manifest updated: $manifestFullPath"
Write-Host "Previous manifest: $backupPath"
Write-Host "Assembly provenance: $assemblyPath"
Write-Host ("Artifact counts: VAD={0}, diarization={1}, speaker matches={2}, transcription={3}, empty transcripts={4}" -f `
    $vad.Count, $diarization.Count, $speakerMatches.Count, $transcription.Count, $emptyTranscriptCount)
