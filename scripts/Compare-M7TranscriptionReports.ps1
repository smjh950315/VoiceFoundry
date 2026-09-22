[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateCount(2, 32)]
    [string[]] $ReportPaths,

    [string[]] $VariantNames = @(),

    [string] $OutputPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-MetricValue {
    param($Case, [string] $Name)

    $stage = $Case.stages.transcription
    if ($null -eq $stage) {
        throw "Case '$($Case.case_id)' has no transcription stage."
    }
    $metrics = @($stage.metrics | Where-Object { [string]$_.name -eq $Name })
    if ($metrics.Count -ne 1 -or $null -eq $metrics[0].value) {
        throw "Case '$($Case.case_id)' does not contain exactly one numeric '$Name' metric."
    }
    return [double]$metrics[0].value
}

function Get-Mean {
    param([object[]] $Values)

    if ($Values.Count -eq 0) {
        throw 'Cannot average an empty metric collection.'
    }
    return [double](($Values | Measure-Object -Average).Average)
}

if ($VariantNames.Count -ne 0 -and $VariantNames.Count -ne $ReportPaths.Count) {
    throw 'VariantNames must be omitted or contain one name for every report.'
}
if ($VariantNames.Count -ne 0 -and (@($VariantNames | Sort-Object -Unique).Count -ne $VariantNames.Count)) {
    throw 'VariantNames must be unique.'
}

$variants = for ($index = 0; $index -lt $ReportPaths.Count; $index++) {
    $path = [IO.Path]::GetFullPath($ReportPaths[$index])
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "M7 report was not found: $path"
    }
    $report = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
    if ([int]$report.schema_version -lt 3) {
        throw "M7 transcription comparison requires report schema 3 or newer: $path"
    }
    [pscustomobject]@{
        Name = if ($VariantNames.Count -eq 0) { [IO.Path]::GetFileNameWithoutExtension($path) } else { $VariantNames[$index] }
        Path = $path
        Report = $report
    }
}

$baseline = $variants[0]
$baselineCalibration = @($baseline.Report.cases | Where-Object { [string]$_.split -eq 'calibration' })
if ($baselineCalibration.Count -eq 0) {
    throw 'At least one calibration case is required. Locked-test cases are never used for model selection.'
}
$baselineCaseIds = @($baselineCalibration | ForEach-Object { [string]$_.case_id } | Sort-Object)
$stableArtifactRoles = @('extracted_audio', 'vad', 'diarization', 'speaker_matches', 'database')

$summaries = foreach ($variant in $variants) {
    if ([string]$variant.Report.validation_set_id -ne [string]$baseline.Report.validation_set_id -or
        [string]$variant.Report.profile_id -ne [string]$baseline.Report.profile_id -or
        [int]$variant.Report.profile_version -ne [int]$baseline.Report.profile_version) {
        throw "Variant '$($variant.Name)' does not use the same validation set and profile as '$($baseline.Name)'."
    }
    $calibrationCases = @($variant.Report.cases | Where-Object { [string]$_.split -eq 'calibration' })
    $caseIds = @($calibrationCases | ForEach-Object { [string]$_.case_id } | Sort-Object)
    if ([string]::Join("`n", $caseIds) -ne [string]::Join("`n", $baselineCaseIds)) {
        throw "Variant '$($variant.Name)' does not contain the same calibration case IDs as '$($baseline.Name)'."
    }

    $perCase = foreach ($caseId in $baselineCaseIds) {
        $case = @($calibrationCases | Where-Object { [string]$_.case_id -eq $caseId })
        $baselineCase = @($baselineCalibration | Where-Object { [string]$_.case_id -eq $caseId })
        if ($case.Count -ne 1 -or $baselineCase.Count -ne 1) {
            throw "Calibration case '$caseId' must occur exactly once in every report."
        }
        foreach ($role in $stableArtifactRoles) {
            $candidateHash = [string]$case[0].artifact_sha256.$role
            $baselineHash = [string]$baselineCase[0].artifact_sha256.$role
            if ([string]::IsNullOrWhiteSpace($candidateHash) -or $candidateHash -ne $baselineHash) {
                throw "Variant '$($variant.Name)' changed upstream artifact '$role' for '$caseId'; this is not a transcription-only A/B comparison."
            }
        }
        [pscustomobject][ordered]@{
            case_id = $caseId
            character_error_rate = Get-MetricValue -Case $case[0] -Name 'character_error_rate'
            time_constrained_character_error_rate = Get-MetricValue -Case $case[0] -Name 'time_constrained_character_error_rate'
            empty_transcript_rate = Get-MetricValue -Case $case[0] -Name 'empty_transcript_rate'
        }
    }

    [pscustomobject][ordered]@{
        variant = $variant.Name
        report_path = $variant.Path
        calibration_case_count = $perCase.Count
        mean_character_error_rate = Get-Mean -Values @($perCase.character_error_rate)
        mean_time_constrained_character_error_rate = Get-Mean -Values @($perCase.time_constrained_character_error_rate)
        mean_empty_transcript_rate = Get-Mean -Values @($perCase.empty_transcript_rate)
        cases = @($perCase)
    }
}

$ranked = @($summaries | Sort-Object `
    @{ Expression = 'mean_time_constrained_character_error_rate'; Ascending = $true },
    @{ Expression = 'mean_character_error_rate'; Ascending = $true },
    @{ Expression = 'mean_empty_transcript_rate'; Ascending = $true },
    @{ Expression = 'variant'; Ascending = $true })
$recommended = $ranked[0]

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path (Split-Path -Parent $baseline.Path) 'transcription-ab-comparison.json'
}
$outputFullPath = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = Split-Path -Parent $outputFullPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}
$result = [ordered]@{
    schema_version = 1
    generated_at = [datetimeoffset]::UtcNow.ToString('O')
    validation_set_id = [string]$baseline.Report.validation_set_id
    profile_id = [string]$baseline.Report.profile_id
    profile_version = [int]$baseline.Report.profile_version
    selection_split = 'calibration'
    locked_test_used_for_selection = $false
    upstream_artifacts_required_identical = $stableArtifactRoles
    ranking = @('mean_time_constrained_character_error_rate', 'mean_character_error_rate', 'mean_empty_transcript_rate')
    recommended_variant = $recommended.variant
    variants = @($ranked)
}
$result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $outputFullPath -Encoding utf8

$ranked | Format-Table variant, calibration_case_count, mean_time_constrained_character_error_rate, mean_character_error_rate, mean_empty_transcript_rate -AutoSize
Write-Host "Recommended calibration variant: $($recommended.variant)" -ForegroundColor Green
Write-Host "Transcription A/B comparison: $outputFullPath"
