[CmdletBinding()]
param(
    [ValidateSet('M0', 'M1', 'M2', 'M2b', 'M3', 'M4', 'M5', 'M6', 'M7', 'M8', 'M9', 'All')]
    [string]$Milestone = 'All',

    [string]$ValidationRoot = '',

    [string]$M2bModelPath = '',

    [string]$M4SegmentationModelPath = '',

    [string]$M4EmbeddingModelPath = '',

    [string]$M5ModelPath = '',

    [string]$M6ModelDirectory = '',

    [string]$M7ManifestPath = '',

    [switch]$NoBuild,

    [switch]$Restore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($ValidationRoot)) {
    $ValidationRoot = Join-Path $repoRoot '.dotnet\milestones'
}
$ValidationRoot = [IO.Path]::GetFullPath($ValidationRoot)
$dotnetHome = Join-Path $repoRoot '.dotnet'
$solutionPath = Join-Path $repoRoot 'VoiceFoundry.sln'
$workflowProjectPath = Join-Path $repoRoot 'VoiceFoundry.Validation.Workflow\VoiceFoundry.Validation.Workflow.csproj'

New-Item -ItemType Directory -Force -Path $ValidationRoot | Out-Null
$env:DOTNET_CLI_HOME = $dotnetHome

function Resolve-RepositoryPath {
    param(
        [string]$ConfiguredPath,
        [Parameter(Mandatory)]
        [string]$DefaultRelativePath
    )

    $path = if ([string]::IsNullOrWhiteSpace($ConfiguredPath)) {
        $assetRoot = & (Join-Path $PSScriptRoot 'Get-VoiceFoundryAssetRoot.ps1')
        Join-Path $assetRoot $DefaultRelativePath
    }
    elseif ([IO.Path]::IsPathRooted($ConfiguredPath)) {
        $ConfiguredPath
    }
    else {
        Join-Path $repoRoot $ConfiguredPath
    }
    return [IO.Path]::GetFullPath($path)
}

function Invoke-Dotnet {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,

        [Parameter(Mandatory)]
        [string]$Description
    )

    Write-Host "`n== $Description ==" -ForegroundColor Cyan
    $previousErrorActionPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & dotnet @Arguments 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }
    foreach ($line in $output) {
        $lineText = [string]$line
        if ([string]::IsNullOrWhiteSpace($lineText) -or
            $lineText -match 'onnxruntime|Schema error:|System.Management.Automation.RemoteException') {
            continue
        }
        Write-Host $lineText
    }
    if ($exitCode -ne 0) {
        throw "$Description failed with exit code $exitCode."
    }
}

function Invoke-ValidationCommand {
    param(
        [Parameter(Mandatory)]
        [string]$Description,

        [Parameter(Mandatory)]
        [string[]]$CommandArguments
    )

    $arguments = @(
        'run',
        '--project', $workflowProjectPath,
        '--no-restore',
        '--no-build',
        '--'
    ) + $CommandArguments
    Invoke-Dotnet -Arguments $arguments -Description $Description
}

function Assert-PathExists {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "$Description was not produced: $Path"
    }
}

function Assert-AnyFile {
    param(
        [Parameter(Mandatory)]
        [string]$Directory,

        [Parameter(Mandatory)]
        [string]$Filter,

        [Parameter(Mandatory)]
        [string]$Description
    )

    $file = Get-ChildItem -LiteralPath $Directory -Filter $Filter -File -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if ($null -eq $file) {
        throw "$Description was not produced below $Directory"
    }
}

function Require-Model {
    param(
        [Parameter(Mandatory)]
        [string]$Path,

        [Parameter(Mandatory)]
        [string]$Description
    )

    Assert-PathExists -Path $Path -Description "$Description model"
}

function Get-MilestoneDirectory {
    param([Parameter(Mandatory)][string]$Name)

    $directory = Join-Path $ValidationRoot $Name
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    return $directory
}

function Test-M0 {
    $directory = Get-MilestoneDirectory 'M0'
    $database = Join-Path $directory 'catalog.sqlite'
    Invoke-ValidationCommand -Description 'M0 data catalog smoke' -CommandArguments @(
        '--data-smoke', $database
    )
    Assert-PathExists -Path $database -Description 'M0 SQLite database'
    Write-Host 'M0 passed: solution build and catalog persistence.' -ForegroundColor Green
}

function Test-M1 {
    $directory = Get-MilestoneDirectory 'M1'
    $database = Join-Path $directory 'extraction.sqlite'
    $workspace = Join-Path $directory 'workspace'
    Invoke-ValidationCommand -Description 'M1 extraction smoke' -CommandArguments @(
        '--extract-smoke', $database, $workspace
    )
    Assert-PathExists -Path $database -Description 'M1 SQLite database'
    Assert-AnyFile -Directory (Join-Path $workspace 'audio') -Filter '*.wav' -Description 'M1 extracted WAV'
    Write-Host 'M1 passed: source registration and FFmpeg extraction.' -ForegroundColor Green
}

function Test-M2 {
    $directory = Get-MilestoneDirectory 'M2'
    $database = Join-Path $directory 'vad.sqlite'
    $workspace = Join-Path $directory 'workspace'
    Invoke-ValidationCommand -Description 'M2 VAD smoke' -CommandArguments @(
        '--vad-smoke', $database, $workspace
    )
    Assert-PathExists -Path (Join-Path $workspace 'vad.json') -Description 'M2 VAD JSON'
    Write-Host 'M2 passed: energy VAD and persisted speech intervals.' -ForegroundColor Green
}

function Test-M2b {
    $directory = Get-MilestoneDirectory 'M2b'
    $database = Join-Path $directory 'separation.sqlite'
    $workspace = Join-Path $directory 'workspace'
    $model = Resolve-RepositoryPath $M2bModelPath 'models\separation\htdemucs\htdemucs.onnx'
    Require-Model -Path $model -Description 'M2b HT-Demucs'
    Invoke-ValidationCommand -Description 'M2b separation smoke' -CommandArguments @(
        '--separate-smoke', $database, $workspace, $model
    )
    Assert-AnyFile -Directory $workspace -Filter '*.wav' -Description 'M2b separated WAV'
    Write-Host 'M2b passed: HT-Demucs ONNX vocal separation.' -ForegroundColor Green
}

function Test-M3 {
    $directory = Get-MilestoneDirectory 'M3'
    $database = Join-Path $directory 'diarization.sqlite'
    $workspace = Join-Path $directory 'workspace'
    Invoke-ValidationCommand -Description 'M3 diarization smoke' -CommandArguments @(
        '--diarize-smoke', $database, $workspace
    )
    Assert-PathExists -Path (Join-Path $workspace 'diarization.json') -Description 'M3 diarization JSON'
    Write-Host 'M3 passed: provider-neutral single-speaker diarization contract.' -ForegroundColor Green
}

function Test-M4 {
    $directory = Get-MilestoneDirectory 'M4'
    $database = Join-Path $directory 'community1.sqlite'
    $workspace = Join-Path $directory 'workspace'
    $configuration = Join-Path $directory 'host-options.json'
    $segmentationModel = Resolve-RepositoryPath $M4SegmentationModelPath 'models\diarization\community-1\segmentation-community-1.onnx'
    $embeddingModel = Resolve-RepositoryPath $M4EmbeddingModelPath 'models\diarization\community-1\embedding_model.onnx'
    Require-Model -Path $segmentationModel -Description 'M4 Community-1 segmentation'
    Require-Model -Path $embeddingModel -Description 'M4 Community-1 embedding'
    @{
        ExpectedSpeakerCount = $null
        MinimumSpeakerCount = $null
        MaximumSpeakerCount = $null
    } | ConvertTo-Json | Set-Content -LiteralPath $configuration -Encoding utf8
    Invoke-ValidationCommand -Description 'M4 Community-1 ONNX diarization smoke' -CommandArguments @(
        '--diarize-onnx-smoke', $database, $workspace, $segmentationModel, $embeddingModel, $configuration
    )
    Assert-PathExists -Path (Join-Path $workspace 'diarization.json') -Description 'M4 diarization JSON'
    Write-Host 'M4 passed: Community-1 ONNX model loading, segmentation inference, and persistence.' -ForegroundColor Green
}

function Test-M5 {
    $directory = Get-MilestoneDirectory 'M5'
    $database = Join-Path $directory 'identification.sqlite'
    $workspace = Join-Path $directory 'workspace'
    $model = Resolve-RepositoryPath $M5ModelPath 'models\speaker-identification\ecapa\ecapa-speaker-v1.onnx'
    Require-Model -Path $model -Description 'M5 ECAPA two-input'
    Invoke-ValidationCommand -Description 'M5 ECAPA ONNX identification smoke' -CommandArguments @(
        '--identify-onnx-smoke', $database, $workspace, $model
    )
    Assert-PathExists -Path (Join-Path $workspace 'speaker-matches.json') -Description 'M5 speaker-match JSON'

    $clusterWorkspace = Join-Path $directory 'cluster-workspace'
    $clusterDatabase = Join-Path $directory 'cluster-identification.sqlite'
    $clusterConfiguration = Join-Path $directory 'cluster-config.json'
    [ordered]@{
        SpeakerIdentificationScoringMode = 'cluster_mean'
        SpeakerIdentificationMinimumScoringDurationSeconds = 1.0
    } | ConvertTo-Json | Set-Content -LiteralPath $clusterConfiguration -Encoding utf8
    Invoke-ValidationCommand -Description 'M5 ECAPA ONNX cluster-mean identification smoke' -CommandArguments @(
        '--identify-onnx-smoke', $clusterDatabase, $clusterWorkspace, $model, $clusterConfiguration
    )
    Assert-PathExists -Path (Join-Path $clusterWorkspace 'speaker-matches.json') -Description 'M5 cluster-mean speaker-match JSON'
    Write-Host 'M5 passed: ECAPA ONNX turn and cluster-mean scoring plus speaker-match persistence.' -ForegroundColor Green
}

function Test-M6 {
    $directory = Get-MilestoneDirectory 'M6'
    $database = Join-Path $directory 'transcription.sqlite'
    $workspace = Join-Path $directory 'workspace'
    $modelDirectory = Resolve-RepositoryPath $M6ModelDirectory 'models\transcription\whisper-large-v3-turbo'
    Require-Model -Path (Join-Path $modelDirectory 'onnx\encoder_model.onnx') -Description 'M6 Whisper encoder'
    Require-Model -Path (Join-Path $modelDirectory 'onnx\decoder_model.onnx') -Description 'M6 Whisper decoder'
    Require-Model -Path (Join-Path $modelDirectory 'vocab.json') -Description 'M6 Whisper vocabulary'
    Require-Model -Path (Join-Path $modelDirectory 'generation_config.json') -Description 'M6 Whisper generation config'
    Invoke-ValidationCommand -Description 'M6 Whisper ONNX transcription smoke' -CommandArguments @(
        '--transcribe-onnx-smoke', $database, $workspace, $modelDirectory
    )
    Assert-PathExists -Path (Join-Path $workspace 'transcription.json') -Description 'M6 transcription JSON'
    Write-Host 'M6 passed: Whisper ONNX decoding and transcript persistence.' -ForegroundColor Green
}

function Test-M7 {
    if ([string]::IsNullOrWhiteSpace($M7ManifestPath)) {
        throw 'M7 requires -M7ManifestPath because validation audio, labels, and completed M1-M6 artifacts are user-provided.'
    }

    $manifestPath = [IO.Path]::GetFullPath($M7ManifestPath)
    Assert-PathExists -Path $manifestPath -Description 'M7 validation manifest'
    $manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
    $manifestDirectory = Split-Path -Parent $manifestPath
    $reportsDirectory = if ([string]::IsNullOrWhiteSpace([string]$manifest.reports_directory)) {
        'reports'
    }
    else {
        [string]$manifest.reports_directory
    }
    $reportPath = Join-Path $manifestDirectory (Join-Path $reportsDirectory 'm7-report.json')

    Invoke-ValidationCommand -Description 'M7 validation evaluation' -CommandArguments @(
        '--m7-evaluate', $manifestPath
    )
    Assert-PathExists -Path $reportPath -Description 'M7 JSON report'
    Write-Host "M7 passed: validation report written to $reportPath." -ForegroundColor Green
}

function Test-M8 {
    & (Join-Path $PSScriptRoot 'Test-M8Alignment.ps1')
}

function Test-M9 {
    & (Join-Path $PSScriptRoot 'Test-M9QualityRules.ps1')
}

Push-Location $repoRoot
try {
    if (-not $NoBuild) {
        if ($Restore) {
            Invoke-Dotnet -Arguments @('restore', $solutionPath, '--force', '--no-cache', '-m:1') -Description 'Restore VoiceFoundry solution'
        }
        Invoke-Dotnet -Arguments @('build', $solutionPath, '--nologo', '-m:1', '--no-restore') -Description 'Build VoiceFoundry solution'
    }

    $tests = [ordered]@{
        M0 = ${function:Test-M0}
        M1 = ${function:Test-M1}
        M2 = ${function:Test-M2}
        M2b = ${function:Test-M2b}
        M3 = ${function:Test-M3}
        M4 = ${function:Test-M4}
        M5 = ${function:Test-M5}
        M6 = ${function:Test-M6}
        M7 = ${function:Test-M7}
        M8 = ${function:Test-M8}
        M9 = ${function:Test-M9}
    }
    $selected = if ($Milestone -eq 'All') {
        @($tests.Keys | Where-Object { $_ -ne 'M7' })
    }
    else {
        @($Milestone)
    }

    foreach ($name in $selected) {
        & $tests[$name]
    }

    Write-Host "`nVoiceFoundry $Milestone test run passed." -ForegroundColor Green
}
finally {
    Pop-Location
}
