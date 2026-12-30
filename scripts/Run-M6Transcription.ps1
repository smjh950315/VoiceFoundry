[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$AudioPath,

    [Parameter(Mandatory)]
    [string]$SpeakerTurnsPath,

    [string]$OutputDirectory = '',

    [string]$ModelDirectory = '',

    [string]$Language = 'ja',

    [ValidateRange(1, 16)]
    [int]$BatchSize = 4,

    [ValidateRange(1, 4096)]
    [int]$MaxTokens = 128,

    [ValidateSet('Hybrid', 'Cpu', 'AllGpu')]
    [string]$ExecutionProfile = 'Hybrid',

    [switch]$NoBuild,

    [switch]$StatusOnly,

    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appProjectPath = Join-Path $repoRoot 'VoiceFoundry.App\VoiceFoundry.App.csproj'
$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.dotnet'

function Resolve-InputPath {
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
    return $resolved
}

function Get-CheckpointProgress {
    param(
        [Parameter(Mandatory)]
        [string]$CheckpointDirectory,

        [Parameter(Mandatory)]
        [int]$FallbackTotalTurnCount
    )

    $checkpoint = Get-ChildItem -LiteralPath $CheckpointDirectory -Filter '*.json' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1
    if ($null -eq $checkpoint) {
        return $null
    }

    try {
        $document = Get-Content -Raw -LiteralPath $checkpoint.FullName | ConvertFrom-Json
        $completed = if ($document.PSObject.Properties.Name -contains 'completedTurnCount') {
            [int]$document.completedTurnCount
        }
        else {
            [int]$document.segments.Count
        }
        $total = if ($document.PSObject.Properties.Name -contains 'totalTurnCount') {
            [int]$document.totalTurnCount
        }
        else {
            $FallbackTotalTurnCount
        }
        return [pscustomobject]@{
            Path = $checkpoint.FullName
            Identity = [string]$document.identity
            CompletedTurnCount = $completed
            TotalTurnCount = $total
            UpdatedAt = if ($document.PSObject.Properties.Name -contains 'updatedAt') { [datetimeoffset]$document.updatedAt } else { $checkpoint.LastWriteTimeUtc }
        }
    }
    catch {
        Write-Warning "Checkpoint could not be read: $($checkpoint.FullName): $($_.Exception.Message)"
        return $null
    }
}

function Write-RunState {
    param(
        [Parameter(Mandatory)]
        [string]$Status,

        [AllowNull()]
        [Nullable[int]]$ExitCode,

        [Parameter(Mandatory)]
        [datetimeoffset]$StartedAt,

        [Parameter(Mandatory)]
        [datetimeoffset]$FinishedAt,

        [AllowNull()]
        [string]$Message
    )

    $checkpoint = Get-CheckpointProgress -CheckpointDirectory $checkpointDirectory -FallbackTotalTurnCount $totalTurnCount
    $completed = if ($null -ne $checkpoint) {
        $checkpoint.CompletedTurnCount
    }
    elseif (Test-Path -LiteralPath $transcriptionPath -PathType Leaf) {
        $totalTurnCount
    }
    else {
        0
    }
    $progress = if ($totalTurnCount -eq 0) { 100.0 } else { [math]::Round(100.0 * $completed / $totalTurnCount, 2) }
    $state = [ordered]@{
        schemaVersion = 1
        status = $Status
        exitCode = $ExitCode
        startedAt = $StartedAt.ToString('O')
        finishedAt = $FinishedAt.ToString('O')
        message = $Message
        audioPath = $audioFullPath
        speakerTurnsPath = $turnsFullPath
        modelDirectory = $modelFullPath
        outputPath = $transcriptionPath
        configurationPath = $configurationPath
        executionProfile = $ExecutionProfile
        batchSize = $BatchSize
        maxTokens = $MaxTokens
        completedTurnCount = $completed
        totalTurnCount = $totalTurnCount
        progressPercent = $progress
        checkpointPath = if ($null -eq $checkpoint) { $null } else { $checkpoint.Path }
        checkpointIdentity = if ($null -eq $checkpoint) { $null } else { $checkpoint.Identity }
        checkpointUpdatedAt = if ($null -eq $checkpoint) { $null } else { $checkpoint.UpdatedAt.ToString('O') }
    }
    $state | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $statePath -Encoding utf8
    return [pscustomobject]$state
}

function Show-RunState {
    param([Parameter(Mandatory)]$State)

    $color = switch ($State.status) {
        'completed' { 'Green' }
        'running' { 'Cyan' }
        'interrupted' { 'Yellow' }
        default { 'Red' }
    }
    Write-Host ("M6 {0}: {1}/{2} turns ({3}%)" -f $State.status, $State.completedTurnCount, $State.totalTurnCount, $State.progressPercent) -ForegroundColor $color
    if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        Write-Host "State: $statePath"
    }
    else {
        Write-Host 'State: no run has been recorded yet.'
    }
    if (-not [string]::IsNullOrWhiteSpace([string]$State.checkpointPath)) {
        Write-Host "Checkpoint: $($State.checkpointPath)"
    }
}

$audioFullPath = Resolve-InputPath -Path $AudioPath -Description 'Input audio'
$turnsFullPath = Resolve-InputPath -Path $SpeakerTurnsPath -Description 'Speaker-turn JSON'
$modelFullPath = if ([string]::IsNullOrWhiteSpace($ModelDirectory)) {
    $assetRoot = & (Join-Path $PSScriptRoot 'Get-VoiceFoundryAssetRoot.ps1')
    Join-Path $assetRoot 'models\transcription\whisper-large-v3-turbo'
}
else {
    [IO.Path]::GetFullPath($ModelDirectory)
}
foreach ($requiredModelFile in @('onnx\encoder_model.onnx', 'onnx\decoder_model.onnx', 'vocab.json', 'generation_config.json')) {
    Resolve-InputPath -Path (Join-Path $modelFullPath $requiredModelFile) -Description 'Whisper model file' | Out-Null
}

$turns = Get-Content -Raw -LiteralPath $turnsFullPath | ConvertFrom-Json
$totalTurnCount = $turns.Count
if ($totalTurnCount -eq 0) {
    throw 'The speaker-turn JSON array is empty.'
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot '.dotnet\manual-m6'
}
$outputFullPath = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $outputFullPath | Out-Null
$checkpointDirectory = Join-Path $outputFullPath '.transcription-checkpoints'
New-Item -ItemType Directory -Force -Path $checkpointDirectory | Out-Null
$transcriptionPath = Join-Path $outputFullPath 'transcription.json'
$databasePath = Join-Path $outputFullPath 'm6.sqlite'
$configurationPath = Join-Path $outputFullPath 'm6-run-config.json'
$statePath = Join-Path $outputFullPath 'm6-run-state.json'

if ($StatusOnly) {
    $checkpoint = Get-CheckpointProgress -CheckpointDirectory $checkpointDirectory -FallbackTotalTurnCount $totalTurnCount
    $recordedState = if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json
    }
    else {
        $null
    }
    $status = if ($null -ne $checkpoint) {
        'interrupted'
    }
    elseif (Test-Path -LiteralPath $transcriptionPath -PathType Leaf) {
        'completed'
    }
    elseif ($null -ne $recordedState -and [string]$recordedState.status -eq 'running') {
        'interrupted'
    }
    else {
        'not-started'
    }
    $completed = if ($null -ne $checkpoint) { $checkpoint.CompletedTurnCount } elseif ($status -eq 'completed') { $totalTurnCount } else { 0 }
    $statusView = [pscustomobject]@{
        status = $status
        completedTurnCount = $completed
        totalTurnCount = $totalTurnCount
        progressPercent = if ($totalTurnCount -eq 0) { 100.0 } else { [math]::Round(100.0 * $completed / $totalTurnCount, 2) }
        checkpointPath = if ($null -eq $checkpoint) { $null } else { $checkpoint.Path }
    }
    Show-RunState -State $statusView
    return
}

if ((Test-Path -LiteralPath $transcriptionPath -PathType Leaf) -and -not $Force) {
    $existingState = Write-RunState -Status 'completed' -ExitCode 0 -StartedAt ([datetimeoffset]::UtcNow) -FinishedAt ([datetimeoffset]::UtcNow) -Message 'Existing completed output retained. Use -Force to run it again.'
    Show-RunState -State $existingState
    return
}

$encoder = switch ($ExecutionProfile) {
    'Cpu' { [ordered]@{ Provider = 'cpu' } }
    default { [ordered]@{ Provider = 'openvino'; Device = 'GPU' } }
}
$decoder = switch ($ExecutionProfile) {
    'AllGpu' { [ordered]@{ Provider = 'openvino'; Device = 'GPU' } }
    default { [ordered]@{ Provider = 'cpu' } }
}
$configuration = [ordered]@{
    VoiceFoundry = [ordered]@{
        Onnx = [ordered]@{
            Default = [ordered]@{ Provider = 'cpu' }
            Profiles = [ordered]@{
                TranscriptionEncoder = $encoder
                TranscriptionDecoder = $decoder
            }
        }
        Processing = [ordered]@{
            Transcription = [ordered]@{
                BatchSize = $BatchSize
                MaxTokens = $MaxTokens
            }
        }
    }
}
$configuration | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $configurationPath -Encoding utf8

Push-Location $repoRoot
$startedAt = [datetimeoffset]::UtcNow
$exitCode = $null
$status = 'running'
$message = 'Transcription started.'
try {
    $runningState = Write-RunState -Status $status -ExitCode $null -StartedAt $startedAt -FinishedAt $startedAt -Message $message
    Show-RunState -State $runningState

    if (-not $NoBuild) {
        & dotnet build $appProjectPath --nologo -m:1 --no-restore -p:NuGetAudit=false
        if ($LASTEXITCODE -ne 0) {
            throw "VoiceFoundry.App build failed with exit code $LASTEXITCODE."
        }
    }

    Write-Host "Press Ctrl+C to stop safely. Re-run the same command to resume." -ForegroundColor Cyan
    $arguments = @(
        'run', '--project', $appProjectPath, '--no-restore', '--no-build', '--',
        '--transcribe-onnx-audio',
        $audioFullPath,
        $outputFullPath,
        $databasePath,
        $modelFullPath,
        $turnsFullPath,
        $Language,
        $configurationPath
    )
    $previousErrorActionPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & dotnet @arguments
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }

    if ($exitCode -eq 0) {
        $status = 'completed'
        $message = 'Transcription completed and its checkpoint was removed.'
    }
    elseif ($exitCode -eq 130) {
        $status = 'interrupted'
        $message = 'Transcription was interrupted; the latest compatible checkpoint was retained.'
    }
    else {
        $status = 'failed'
        $message = "Transcription failed with exit code $exitCode; any written checkpoint was retained."
    }
}
catch {
    $status = if ($null -eq $exitCode) { 'failed' } else { $status }
    $message = $_.Exception.Message
    throw
}
finally {
    if ($status -eq 'running') {
        $status = 'interrupted'
        if ($null -eq $exitCode) {
            $exitCode = 130
        }
        $message = 'Transcription was interrupted; the latest compatible checkpoint was retained.'
    }
    $finishedAt = [datetimeoffset]::UtcNow
    $finalState = Write-RunState -Status $status -ExitCode $exitCode -StartedAt $startedAt -FinishedAt $finishedAt -Message $message
    Show-RunState -State $finalState
    Pop-Location
}

if ($exitCode -ne 0) {
    exit $exitCode
}
