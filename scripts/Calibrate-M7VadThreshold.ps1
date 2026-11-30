[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$ManifestPath,

    [Parameter(Mandatory)]
    [string]$CaseId,

    [Parameter(Mandatory)]
    [string]$AudioPath,

    [ValidateSet('Energy', 'SileroPython')]
    [string]$Backend = 'Energy',

    [string]$VadExecutablePath = '',

    [double[]]$Thresholds = @(0.005, 0.01, 0.015, 0.02, 0.03, 0.05),

    [ValidateRange(0, [int]::MaxValue)]
    [int]$MinimumSpeechDurationMilliseconds = 250,

    [ValidateRange(0, [int]::MaxValue)]
    [int]$MinimumSilenceDurationMilliseconds = 150,

    [string]$OutputDirectory = '',

    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$appProjectPath = Join-Path $repoRoot 'VoiceFoundry.App\VoiceFoundry.App.csproj'
$workflowProjectPath = Join-Path $repoRoot 'VoiceFoundry.Validation.Workflow\VoiceFoundry.Validation.Workflow.csproj'
$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.dotnet'

function Resolve-RequiredFile {
    param([string]$Path, [string]$Description)

    $resolved = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
        throw "$Description was not found: $resolved"
    }
    return $resolved
}

function Resolve-RelativePath {
    param([string]$Root, [string]$Path)

    return [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($Path)) { $Path } else { Join-Path $Root $Path }))
}

function Invoke-VoiceFoundry {
    param([string]$ProjectPath, [string[]]$Arguments, [string]$LogPath, [int[]]$AcceptedExitCodes = @(0))

    $previousErrorActionPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & dotnet run --project $ProjectPath --no-build --no-restore -- @Arguments 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
    }
    $output | ForEach-Object { [string]$_ } | Set-Content -LiteralPath $LogPath -Encoding utf8
    if ($AcceptedExitCodes -notcontains $exitCode) {
        throw "VoiceFoundry exited with code $exitCode. See $LogPath"
    }
    return $exitCode
}

$manifestFullPath = Resolve-RequiredFile -Path $ManifestPath -Description 'M7 manifest'
$audioFullPath = Resolve-RequiredFile -Path $AudioPath -Description 'VAD calibration audio'
$vadExecutableFullPath = if ($Backend -eq 'SileroPython') {
    if ([string]::IsNullOrWhiteSpace($VadExecutablePath)) {
        throw 'SileroPython calibration requires -VadExecutablePath.'
    }
    Resolve-RequiredFile -Path $VadExecutablePath -Description 'Silero VAD executable'
}
else {
    $null
}
$manifestDirectory = Split-Path -Parent $manifestFullPath
$manifest = Get-Content -Raw -LiteralPath $manifestFullPath | ConvertFrom-Json
$matchingCases = @($manifest.cases | Where-Object { [string]$_.case_id -eq $CaseId })
if ($matchingCases.Count -ne 1) {
    throw "Expected exactly one manifest case named '$CaseId', but found $($matchingCases.Count)."
}
$validationCase = $matchingCases[0]
$runDirectory = Resolve-RelativePath -Root $manifestDirectory -Path ([string]$validationCase.run_directory)
$profilePath = Resolve-RequiredFile -Path (Resolve-RelativePath -Root $manifestDirectory -Path ([string]$manifest.profile)) -Description 'M7 profile'
$sourceAudioPath = Resolve-RequiredFile -Path (Resolve-RelativePath -Root $manifestDirectory -Path ([string]$validationCase.source_audio)) -Description 'M7 source audio'
$labelPath = Resolve-RequiredFile -Path (Resolve-RelativePath -Root $manifestDirectory -Path ([string]$validationCase.label_file)) -Description 'M7 labels'

$artifactPaths = [ordered]@{}
foreach ($property in $validationCase.artifacts.PSObject.Properties) {
    $artifactPaths[$property.Name] = Resolve-RequiredFile `
        -Path (Resolve-RelativePath -Root $runDirectory -Path ([string]$property.Value)) `
        -Description "M7 $($property.Name) artifact"
}
$enrollmentPaths = @($validationCase.enrollment_audio | ForEach-Object {
    Resolve-RequiredFile -Path (Resolve-RelativePath -Root $manifestDirectory -Path ([string]$_)) -Description 'M7 enrollment audio'
})

if ($Thresholds.Count -eq 0) {
    throw 'At least one VAD threshold is required.'
}
foreach ($threshold in $Thresholds) {
    if ($threshold -lt 0 -or $threshold -gt 1) {
        throw "VAD threshold must be between 0 and 1: $threshold"
    }
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot ('.dotnet\m7-vad-calibration\{0}-{1}' -f $CaseId, [datetimeoffset]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
}
$outputFullPath = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputFullPath) {
    throw "Calibration output already exists and will not be overwritten: $outputFullPath"
}
New-Item -ItemType Directory -Path $outputFullPath | Out-Null

if (-not $NoBuild) {
    foreach ($project in $appProjectPath, $workflowProjectPath) {
        & dotnet build $project --nologo -m:1 --no-restore -p:NuGetAudit=false
        if ($LASTEXITCODE -ne 0) {
            throw "$project build failed with exit code $LASTEXITCODE."
        }
    }
}

$audioOutputDirectory = Join-Path $outputFullPath 'audio'
New-Item -ItemType Directory -Path $audioOutputDirectory | Out-Null
$databasePath = Join-Path $outputFullPath 'vad-calibration.sqlite'
$results = @()

foreach ($threshold in $Thresholds) {
    $thresholdText = $threshold.ToString('0.################', [Globalization.CultureInfo]::InvariantCulture)
    $thresholdDirectory = Join-Path $outputFullPath ('threshold-' + $thresholdText.Replace('.', '_'))
    New-Item -ItemType Directory -Path $thresholdDirectory | Out-Null
    $configurationPath = Join-Path $thresholdDirectory 'host-options.json'
    $hostOptions = [ordered]@{
        VadBackend = if ($Backend -eq 'SileroPython') { 'silero_python' } else { 'energy' }
        VadThreshold = $threshold
        VadMinimumSpeechDurationMilliseconds = $MinimumSpeechDurationMilliseconds
        VadMinimumSilenceDurationMilliseconds = $MinimumSilenceDurationMilliseconds
    }
    if ($Backend -eq 'SileroPython') {
        $hostOptions.SileroVadPython = [ordered]@{
            ExecutablePath = $vadExecutableFullPath
            TimeoutSeconds = 1800
        }
    }
    $hostOptions | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $configurationPath -Encoding utf8

    $vadPath = Join-Path $thresholdDirectory 'vad.json'
    Invoke-VoiceFoundry -ProjectPath $appProjectPath -Arguments @(
        '--vad-audio', $audioFullPath, $audioOutputDirectory, $databasePath, $vadPath, $configurationPath
    ) -LogPath (Join-Path $thresholdDirectory 'vad.log') | Out-Null

    $sweepManifestPath = Join-Path $thresholdDirectory 'manifest.json'
    $reportPath = Join-Path $thresholdDirectory 'm7-report.json'
    [ordered]@{
        schema_version = 1
        validation_set_id = ([string]$manifest.validation_set_id + '-vad-sweep')
        profile = $profilePath
        reports_directory = 'reports'
        cases = @([ordered]@{
            case_id = [string]$validationCase.case_id
            split = [string]$validationCase.split
            source_audio = $sourceAudioPath
            label_file = $labelPath
            language = [string]$validationCase.language
            run_directory = $runDirectory
            artifacts = [ordered]@{
                extracted_audio = $artifactPaths.extracted_audio
                vad = $vadPath
                diarization = $artifactPaths.diarization
                speaker_matches = $artifactPaths.speaker_matches
                transcription = $artifactPaths.transcription
                database = $artifactPaths.database
            }
            enrollment_audio = $enrollmentPaths
        })
    } | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $sweepManifestPath -Encoding utf8

    Invoke-VoiceFoundry -ProjectPath $workflowProjectPath -Arguments @('--m7-evaluate', $sweepManifestPath, $reportPath) `
        -LogPath (Join-Path $thresholdDirectory 'm7.log') -AcceptedExitCodes @(0, 1) | Out-Null
    if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) {
        throw "M7 did not produce a report for threshold $thresholdText."
    }

    $report = Get-Content -Raw -LiteralPath $reportPath | ConvertFrom-Json
    $vadStage = $report.cases[0].stages.vad
    $recall = [double](($vadStage.metrics | Where-Object { $_.name -eq 'speech_recall' }).value)
    $precision = [double](($vadStage.metrics | Where-Object { $_.name -eq 'speech_precision' }).value)
    $f1 = if ($recall + $precision -eq 0) { 0 } else { 2 * $recall * $precision / ($recall + $precision) }
    $intervals = Get-Content -Raw -LiteralPath $vadPath | ConvertFrom-Json
    $results += [pscustomobject][ordered]@{
        threshold = $threshold
        interval_count = $intervals.Count
        speech_recall = $recall
        speech_precision = $precision
        f1 = $f1
        passed = [bool]$vadStage.passed
        report_path = $reportPath
    }
}

$best = $results | Sort-Object -Property @{ Expression = 'passed'; Descending = $true }, @{ Expression = 'f1'; Descending = $true } | Select-Object -First 1
$summary = [ordered]@{
    schema_version = 1
    case_id = $CaseId
    generated_at = [datetimeoffset]::UtcNow.ToString('O')
    backend = $Backend
    audio_path = $audioFullPath
    source_manifest = $manifestFullPath
    minimum_speech_duration_milliseconds = $MinimumSpeechDurationMilliseconds
    minimum_silence_duration_milliseconds = $MinimumSilenceDurationMilliseconds
    recommendation_policy = 'Prefer a threshold that passes both M7 VAD limits; otherwise report the highest-F1 candidate without changing runtime defaults.'
    recommended_threshold = $best.threshold
    recommendation_passed = $best.passed
    results = $results
}
$summaryPath = Join-Path $outputFullPath 'vad-threshold-calibration.json'
$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $summaryPath -Encoding utf8

$results | ForEach-Object {
    [pscustomobject]@{
        threshold = $_.threshold.ToString('0.################', [Globalization.CultureInfo]::InvariantCulture)
        interval_count = $_.interval_count
        speech_recall = $_.speech_recall.ToString('0.0000', [Globalization.CultureInfo]::InvariantCulture)
        speech_precision = $_.speech_precision.ToString('0.0000', [Globalization.CultureInfo]::InvariantCulture)
        f1 = $_.f1.ToString('0.0000', [Globalization.CultureInfo]::InvariantCulture)
        passed = $_.passed
    }
} | Format-Table threshold, interval_count, speech_recall, speech_precision, f1, passed -AutoSize
Write-Host "Calibration summary: $summaryPath" -ForegroundColor Green
if (-not $best.passed) {
    Write-Warning "No tested threshold passed both M7 VAD limits. The highest-F1 candidate was $($best.threshold); runtime defaults were not changed."
}
