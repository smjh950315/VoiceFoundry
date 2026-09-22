[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $ManifestPath,

    [Parameter(Mandatory)]
    [string] $CaseId,

    [double[]] $Thresholds = @(),

    [string] $OutputPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-FromRoot {
    param([string] $Root, [string] $Path)

    return [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($Path)) { $Path } else { Join-Path $Root $Path }))
}

function Resolve-RequiredFile {
    param([string] $Path, [string] $Description)

    $resolved = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
        throw "$Description was not found: $resolved"
    }
    return $resolved
}

function Test-PathWithin {
    param([string] $Root, [string] $Path)

    $relative = [IO.Path]::GetRelativePath([IO.Path]::GetFullPath($Root), [IO.Path]::GetFullPath($Path))
    return -not [IO.Path]::IsPathRooted($relative) -and
        $relative -ne '..' -and
        -not $relative.StartsWith('..' + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal) -and
        -not $relative.StartsWith('..' + [IO.Path]::AltDirectorySeparatorChar, [StringComparison]::Ordinal)
}

function Merge-Intervals {
    param([object[]] $Intervals)

    $ordered = @($Intervals | Sort-Object start, end)
    if ($ordered.Count -eq 0) {
        return @()
    }
    $merged = [Collections.Generic.List[object]]::new()
    $start = [double]$ordered[0].start
    $end = [double]$ordered[0].end
    foreach ($interval in $ordered | Select-Object -Skip 1) {
        $nextStart = [double]$interval.start
        $nextEnd = [double]$interval.end
        if ($nextStart -le $end) {
            $end = [Math]::Max($end, $nextEnd)
            continue
        }
        $merged.Add([pscustomobject]@{ start = $start; end = $end })
        $start = $nextStart
        $end = $nextEnd
    }
    $merged.Add([pscustomobject]@{ start = $start; end = $end })
    return @($merged | ForEach-Object { $_ })
}

function Get-UnionDuration {
    param([object[]] $Intervals)

    $total = 0.0
    foreach ($interval in $Intervals) {
        $total += [double]$interval.end - [double]$interval.start
    }
    return $total
}

function Get-OverlapDuration {
    param([object[]] $Left, [object[]] $Right)

    $leftValues = @($Left | Where-Object { $null -ne $_ })
    $rightValues = @($Right | Where-Object { $null -ne $_ })
    $leftIndex = 0
    $rightIndex = 0
    $total = 0.0
    while ($leftIndex -lt $leftValues.Count -and $rightIndex -lt $rightValues.Count) {
        $left = $leftValues[$leftIndex]
        $right = $rightValues[$rightIndex]
        $total += [Math]::Max(0, [Math]::Min([double]$left.end, [double]$right.end) - [Math]::Max([double]$left.start, [double]$right.start))
        if ([double]$left.end -le [double]$right.end) {
            $leftIndex++
        }
        else {
            $rightIndex++
        }
    }
    return $total
}

$manifestFullPath = Resolve-RequiredFile -Path $ManifestPath -Description 'M7 manifest'
$manifestDirectory = Split-Path -Parent $manifestFullPath
$manifest = Get-Content -Raw -LiteralPath $manifestFullPath | ConvertFrom-Json
$cases = @($manifest.cases | Where-Object { [string]$_.case_id -eq $CaseId })
if ($cases.Count -ne 1) {
    throw "Expected exactly one manifest case named '$CaseId', but found $($cases.Count)."
}
$validationCase = $cases[0]
if (-not [string]::Equals([string]$validationCase.split, 'calibration', [StringComparison]::OrdinalIgnoreCase)) {
    throw "Speaker threshold calibration is allowed only for the calibration split; '$CaseId' is '$($validationCase.split)'."
}

$runDirectory = Resolve-FromRoot -Root $manifestDirectory -Path ([string]$validationCase.run_directory)
$labelPath = Resolve-RequiredFile `
    -Path (Resolve-FromRoot -Root $manifestDirectory -Path ([string]$validationCase.label_file)) `
    -Description 'M7 labels'
$profilePath = Resolve-RequiredFile `
    -Path (Resolve-FromRoot -Root $manifestDirectory -Path ([string]$manifest.profile)) `
    -Description 'M7 profile'
$diarizationPath = Resolve-RequiredFile `
    -Path (Resolve-FromRoot -Root $runDirectory -Path ([string]$validationCase.artifacts.diarization)) `
    -Description 'M7 diarization artifact'
$matchesPath = Resolve-RequiredFile `
    -Path (Resolve-FromRoot -Root $runDirectory -Path ([string]$validationCase.artifacts.speaker_matches)) `
    -Description 'M7 speaker-match artifact'
foreach ($artifact in @($diarizationPath, $matchesPath)) {
    if (-not (Test-PathWithin -Root $runDirectory -Path $artifact)) {
        throw "Speaker calibration requires coherent artifacts inside the case run directory: $artifact"
    }
}

$labels = Get-Content -Raw -LiteralPath $labelPath | ConvertFrom-Json
$profile = Get-Content -Raw -LiteralPath $profilePath | ConvertFrom-Json
$turns = @(Get-Content -Raw -LiteralPath $diarizationPath | ConvertFrom-Json)
$matches = @(Get-Content -Raw -LiteralPath $matchesPath | ConvertFrom-Json)
$targetSpeaker = [string]$labels.target_speaker
$reference = Merge-Intervals -Intervals @($labels.speaker_turns |
    Where-Object { [string]::Equals([string]$_.speaker, $targetSpeaker, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { [pscustomobject]@{ start = [double]$_.start_seconds; end = [double]$_.end_seconds } })
if ($reference.Count -eq 0) {
    throw "No target-speaker reference turns were found for '$targetSpeaker'."
}

$turnById = @{}
foreach ($turn in $turns) {
    $turnById[[string]$turn.id] = $turn
}
$scoredTurns = @($matches | ForEach-Object {
    $segmentId = [string]$_.segmentId
    if ($turnById.ContainsKey($segmentId)) {
        $turn = $turnById[$segmentId]
        [pscustomobject]@{
            segment_id = $segmentId
            start = [double]$turn.startSeconds
            end = [double]$turn.endSeconds
            confidence = [double]$_.confidence
        }
    }
})
if ($scoredTurns.Count -eq 0) {
    throw 'No speaker-match confidence could be joined to a diarization turn.'
}

if ($Thresholds.Count -eq 0) {
    $Thresholds = @(0..80 | ForEach-Object { -1.0 + $_ * 0.025 })
}
$referenceDuration = Get-UnionDuration -Intervals $reference
$targetRulesProperty = $profile.PSObject.Properties['target_extraction']
$precisionMinimum = if ($null -ne $targetRulesProperty) { [double]$targetRulesProperty.Value.activity_precision_min } else { 0.90 }
$recallMinimum = if ($null -ne $targetRulesProperty) { [double]$targetRulesProperty.Value.activity_recall_min } else { 0.85 }
$results = foreach ($threshold in ($Thresholds | Sort-Object -Unique)) {
    if ($threshold -lt -1 -or $threshold -gt 1) {
        throw "Speaker threshold must be between -1 and 1: $threshold"
    }
    $selected = @($scoredTurns | Where-Object { $_.confidence -ge $threshold })
    $predicted = Merge-Intervals -Intervals @($selected |
        ForEach-Object { [pscustomobject]@{ start = $_.start; end = $_.end } })
    $predictedDuration = Get-UnionDuration -Intervals $predicted
    $overlap = Get-OverlapDuration -Left $reference -Right $predicted
    $precision = if ($predictedDuration -eq 0) { 0.0 } else { $overlap / $predictedDuration }
    $recall = $overlap / $referenceDuration
    $f1 = if ($precision + $recall -eq 0) { 0.0 } else { 2 * $precision * $recall / ($precision + $recall) }
    [pscustomobject][ordered]@{
        threshold = [double]$threshold
        target_activity_precision = $precision
        target_activity_recall = $recall
        target_activity_f1 = $f1
        selected_turn_count = $selected.Count
        selected_interval_count = @($predicted).Count
        passed = $precision -ge $precisionMinimum -and $recall -ge $recallMinimum
    }
}

$best = $results |
    Sort-Object -Property @{ Expression = 'passed'; Descending = $true }, @{ Expression = 'target_activity_f1'; Descending = $true }, @{ Expression = 'target_activity_precision'; Descending = $true } |
    Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $runDirectory 'speaker-threshold-calibration.json'
}
$outputFullPath = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = Split-Path -Parent $outputFullPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}
$summary = [ordered]@{
    schema_version = 1
    case_id = $CaseId
    split = [string]$validationCase.split
    generated_at = [datetimeoffset]::UtcNow.ToString('O')
    source_manifest = $manifestFullPath
    label_file = $labelPath
    diarization_artifact = $diarizationPath
    speaker_matches_artifact = $matchesPath
    target_speaker = $targetSpeaker
    acceptance = [ordered]@{
        target_activity_precision_min = $precisionMinimum
        target_activity_recall_min = $recallMinimum
    }
    recommendation_policy = 'Prefer a threshold that passes both target-activity limits; otherwise report the highest-F1 candidate without changing runtime defaults.'
    recommended_threshold = $best.threshold
    recommendation_passed = $best.passed
    results = @($results)
}
$summary | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outputFullPath -Encoding utf8

$results | Sort-Object threshold | Format-Table threshold, target_activity_precision, target_activity_recall, target_activity_f1, selected_turn_count, passed -AutoSize
Write-Host "Speaker threshold calibration: $outputFullPath" -ForegroundColor Green
if (-not $best.passed) {
    Write-Warning "No tested threshold passed both target-activity limits. The highest-F1 threshold was $($best.threshold); runtime defaults were not changed."
}
