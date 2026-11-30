[CmdletBinding()]
param(
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'

function Write-M7Json {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] $Value
    )

    ConvertTo-Json -InputObject $Value -Depth 20 | Set-Content -LiteralPath $Path -Encoding utf8
}

function Invoke-M7Cli {
    param(
        [Parameter(Mandatory)] [string] $ManifestPath,
        [Parameter(Mandatory)] [string] $ReportPath
    )

    $workflowDll = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.Validation.Workflow\bin\Debug\net8.0\VoiceFoundry.Validation.Workflow.dll')).Path
    & dotnet $workflowDll --m7-evaluate $ManifestPath $ReportPath | ForEach-Object { Write-Host $_ }
    return $LASTEXITCODE
}

$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("VoiceFoundry-M7-" + [guid]::NewGuid().ToString('N'))
try {
    if (-not $NoBuild) {
        $workflowProject = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.Validation.Workflow\VoiceFoundry.Validation.Workflow.csproj')).Path
        & dotnet build $workflowProject --nologo -m:1 --no-restore
        if ($LASTEXITCODE -ne 0) {
            throw 'The workflow validator must build before the M7 fixture can run.'
        }
    }

    $null = New-Item -ItemType Directory -Path $fixtureRoot -Force
    foreach ($directory in @('audio', 'enrollment', 'labels', 'profiles', 'runs\case-001', 'reports')) {
        $null = New-Item -ItemType Directory -Path (Join-Path $fixtureRoot $directory) -Force
    }

    [System.IO.File]::WriteAllBytes((Join-Path $fixtureRoot 'audio\case-001.wav'), [byte[]](1, 2, 3, 4))
    [System.IO.File]::WriteAllBytes((Join-Path $fixtureRoot 'enrollment\target.wav'), [byte[]](5, 6, 7, 8))
    [System.IO.File]::WriteAllBytes((Join-Path $fixtureRoot 'runs\case-001\extracted.wav'), [byte[]](9, 10, 11, 12))
    [System.IO.File]::WriteAllBytes((Join-Path $fixtureRoot 'runs\case-001\database.sqlite'), [byte[]](13, 14, 15, 16))

    $interval = [pscustomobject]@{ id = 'speech-001'; start_seconds = 1.0; end_seconds = 3.0 }
    $turn = [pscustomobject]@{ id = 'turn-001'; start_seconds = 1.0; end_seconds = 3.0; speaker = 'target'; overlap = $false }
    $overlapTurn = [pscustomobject]@{ id = 'turn-overlap'; start_seconds = 2.0; end_seconds = 2.5; speaker = 'other'; overlap = $true }
    $transcript = [pscustomobject]@{ id = 'turn-001'; start_seconds = 1.0; end_seconds = 3.0; text = 'hello' }
    $persistedInterval = [pscustomobject]@{ id = 'speech-001'; startSeconds = 1.0; endSeconds = 3.0; speechProbability = 1.0 }
    $persistedTurn = [pscustomobject]@{ id = 'turn-001'; startSeconds = 1.0; endSeconds = 3.0; speaker = 'target'; overlap = $false }
    $persistedTranscripts = @(
        [pscustomobject]@{ id = 'turn-001-a'; startSeconds = 1.0; endSeconds = 2.0; text = 'he' },
        [pscustomobject]@{ id = 'turn-001-b'; startSeconds = 2.0; endSeconds = 3.0; text = 'llo' }
    )
    $excludedInterval = [pscustomobject]@{ id = 'opening'; start_seconds = 3.0; end_seconds = 4.0; reason = 'Unlabeled opening theme' }
    $excludedSpeech = [pscustomobject]@{ id = 'speech-opening'; startSeconds = 3.2; endSeconds = 3.8; speechProbability = 1.0 }
    $excludedTurn = [pscustomobject]@{ id = 'turn-opening'; startSeconds = 3.2; endSeconds = 3.8; speaker = 'singer'; overlap = $false }
    $excludedTranscript = [pscustomobject]@{ id = 'turn-opening'; startSeconds = 3.2; endSeconds = 3.8; text = 'theme song' }

    Write-M7Json (Join-Path $fixtureRoot 'labels\case-001.json') ([pscustomobject]@{
        schema_version = 1
        case_id = 'case-001'
        duration_seconds = 4.0
        target_speaker = 'target'
        label_scope = 'full_speakers'
        excluded_intervals = @($excludedInterval)
        speech_intervals = @($interval)
        speaker_turns = @($overlapTurn, $turn)
        transcript_segments = @($transcript)
    })

    Write-M7Json (Join-Path $fixtureRoot 'profiles\m7-profile.json') ([pscustomobject]@{
        schema_version = 1
        profile_id = 'm7-test'
        version = 1
        interval_iou_match_threshold = 0.5
        speaker_time_tolerance_seconds = 0.25
        vad = [pscustomobject]@{ speech_recall_min = 1.0; speech_precision_min = 1.0 }
        diarization = [pscustomobject]@{ der_max = 0.0; speaker_count_must_match = $true; exclude_overlapping_speech = $true }
        speaker_identification = [pscustomobject]@{ precision_min = 1.0; recall_min = 1.0 }
        transcription = [pscustomobject]@{ character_error_rate_max = 0.0; time_constrained_character_error_rate_max = 0.0; empty_transcript_rate_max = 0.0; ignore_whitespace = $true; ignore_punctuation = $false }
        persistence = [pscustomobject]@{ require_source_audio = $true; require_extracted_audio = $true; require_database = $true }
        target_extraction = [pscustomobject]@{ activity_precision_min = 1.0; activity_recall_min = 1.0 }
        artifact_lineage = [pscustomobject]@{ require_single_run = $true; hash_artifacts = $true }
    })

    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\vad.json') @($persistedInterval, $excludedSpeech)
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\diarization.json') @($persistedTurn, $excludedTurn)
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\speaker-matches.json') @(
        [pscustomobject]@{ segmentId = 'turn-001'; targetSpeaker = 'target'; isMatch = $true; confidence = 1.0 },
        [pscustomobject]@{ segmentId = 'turn-opening'; targetSpeaker = 'target'; isMatch = $true; confidence = 1.0 }
    )
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\transcription.json') @($persistedTranscripts[0], $persistedTranscripts[1], $excludedTranscript)

    $manifest = [pscustomobject]@{
        schema_version = 1
        validation_set_id = 'm7-test-set'
        profile = 'profiles/m7-profile.json'
        runs_directory = 'runs'
        reports_directory = 'reports'
        cases = @([pscustomobject]@{
            case_id = 'case-001'
            split = 'locked-test'
            source_audio = 'audio/case-001.wav'
            label_file = 'labels/case-001.json'
            evaluation_mode = 'full_diarization'
            language = 'en'
            enrollment_audio = @('enrollment/target.wav')
        })
    }
    $manifestPath = Join-Path $fixtureRoot 'manifest.json'
    Write-M7Json $manifestPath $manifest

    $passReport = Join-Path $fixtureRoot 'reports\pass.json'
    $passExitCode = Invoke-M7Cli $manifestPath $passReport
    if ($passExitCode -ne 0) {
        if (Test-Path -LiteralPath $passReport) {
            $passReportObject = Get-Content -Raw -LiteralPath $passReport | ConvertFrom-Json
            $passReportObject.cases[0].errors | ForEach-Object { Write-Host "M7 fixture error: $_" }
            $passReportObject.cases[0].stages.PSObject.Properties | ForEach-Object {
                $stageName = $_.Name
                $_.Value.metrics | Where-Object { -not $_.passed } | ForEach-Object {
                    Write-Host "M7 fixture metric: $stageName/$($_.name) value=$($_.value) limit=$($_.limit)"
                }
            }
        }
        throw 'The matching M7 fixture was expected to pass.'
    }
    if (-not (Test-Path -LiteralPath $passReport)) {
        throw 'The passing M7 report was not written.'
    }
    $passReportObject = Get-Content -Raw -LiteralPath $passReport | ConvertFrom-Json
    if ($passReportObject.schema_version -ne 3) {
        throw 'The M7 report was expected to use schema version 3.'
    }
    if ($passReportObject.cases[0].review.diarization.error_segments.Count -ne 0) {
        throw 'The matching M7 fixture was not expected to contain diarization errors.'
    }
    if ($passReportObject.cases[0].review.diarization.matched_speaker_count -ne 1 -or
        @($passReportObject.cases[0].review.diarization.unmatched_reference_speakers).Count -ne 0 -or
        @($passReportObject.cases[0].review.diarization.unmatched_predicted_speakers).Count -ne 0) {
        throw 'The matching M7 fixture was expected to match its only scored speaker.'
    }
    if ($passReportObject.cases[0].review.excluded_intervals.Count -ne 1 -or
        $passReportObject.cases[0].review.diarization.excluded_timeline_seconds -ne 1.0) {
        throw 'The M7 report did not preserve the excluded interval evidence.'
    }
    if ($passReportObject.cases[0].review.diarization.excluded_overlap_timeline_seconds -ne 0.5) {
        throw 'The M7 report did not preserve the excluded overlapping-speech duration.'
    }
    $passComparison = $passReportObject.cases[0].review.transcription_comparisons[0]
    if ($passComparison.status -ne 'matched' -or $passComparison.predicted_text -ne 'hello' -or $passComparison.reference_text -ne 'hello') {
        throw 'The M7 report did not preserve the matched recognized/reference text pair.'
    }
    if (@($passReportObject.cases[0].artifact_sha256.PSObject.Properties).Count -ne 6) {
        throw 'The M7 report did not hash all six persisted run artifacts.'
    }
    $lineageMetric = $passReportObject.cases[0].stages.persistence.metrics | Where-Object name -eq 'single_run_artifact_lineage'
    if (-not $lineageMetric.passed) {
        throw 'The matching M7 fixture was expected to satisfy single-run lineage.'
    }

    # Equal speaker counts do not prove that the same speakers were recovered.
    Copy-Item -LiteralPath (Join-Path $fixtureRoot 'runs\case-001') -Destination (Join-Path $fixtureRoot 'runs\coverage') -Recurse
    $coverageLabels = Get-Content -Raw -LiteralPath (Join-Path $fixtureRoot 'labels\case-001.json') | ConvertFrom-Json
    $coverageLabels.speaker_turns = @(
        [pscustomobject]@{ id = 'reference-target'; start_seconds = 1.0; end_seconds = 2.0; speaker = 'target'; overlap = $false },
        [pscustomobject]@{ id = 'reference-other'; start_seconds = 2.0; end_seconds = 3.0; speaker = 'other'; overlap = $false }
    )
    Write-M7Json (Join-Path $fixtureRoot 'labels\case-001-coverage.json') $coverageLabels
    Write-M7Json (Join-Path $fixtureRoot 'runs\coverage\diarization.json') @(
        [pscustomobject]@{ id = 'predicted-target'; startSeconds = 1.0; endSeconds = 2.0; speaker = 'target'; overlap = $false },
        [pscustomobject]@{ id = 'predicted-phantom'; startSeconds = 0.1; endSeconds = 0.9; speaker = 'phantom'; overlap = $false }
    )
    Write-M7Json (Join-Path $fixtureRoot 'runs\coverage\speaker-matches.json') @(
        [pscustomobject]@{ segmentId = 'predicted-target'; targetSpeaker = 'target'; isMatch = $true; confidence = 1.0 },
        [pscustomobject]@{ segmentId = 'predicted-phantom'; targetSpeaker = 'target'; isMatch = $false; confidence = 0.0 }
    )
    $coverageManifest = $manifest | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $coverageManifest.validation_set_id = 'm7-speaker-coverage-diagnostic'
    $coverageManifest.cases[0].label_file = 'labels/case-001-coverage.json'
    $coverageManifest.cases[0] | Add-Member -NotePropertyName run_directory -NotePropertyValue 'runs/coverage'
    $coverageManifestPath = Join-Path $fixtureRoot 'coverage-manifest.json'
    Write-M7Json $coverageManifestPath $coverageManifest
    $coverageReport = Join-Path $fixtureRoot 'reports\coverage.json'
    if ((Invoke-M7Cli $coverageManifestPath $coverageReport) -eq 0) {
        throw 'The unmatched-speaker fixture was expected to fail DER despite equal speaker counts.'
    }
    $coverageCase = (Get-Content -Raw -LiteralPath $coverageReport | ConvertFrom-Json).cases[0]
    $coverageCountMetric = $coverageCase.stages.diarization.metrics | Where-Object name -eq 'speaker_count_matches'
    $coverageReview = $coverageCase.review.diarization
    if (-not $coverageCountMetric.passed -or
        $coverageReview.reference_speaker_count -ne 2 -or
        $coverageReview.predicted_speaker_count -ne 2 -or
        $coverageReview.matched_speaker_count -ne 1 -or
        (@($coverageReview.unmatched_reference_speakers) -join ',') -ne 'other' -or
        (@($coverageReview.unmatched_predicted_speakers) -join ',') -ne 'phantom') {
        throw 'The M7 review must expose unmatched identities even when speaker counts agree.'
    }

    $calibrationReportA = Join-Path $fixtureRoot 'reports\calibration-a.json'
    $calibrationReportB = Join-Path $fixtureRoot 'reports\calibration-b.json'
    $calibrationObject = $passReportObject | ConvertTo-Json -Depth 30 | ConvertFrom-Json
    $calibrationObject.cases[0].split = 'calibration'
    Write-M7Json $calibrationReportA $calibrationObject
    Write-M7Json $calibrationReportB $calibrationObject
    $comparisonReport = Join-Path $fixtureRoot 'reports\transcription-ab.json'
    & (Join-Path $PSScriptRoot 'Compare-M7TranscriptionReports.ps1') `
        -ReportPaths @($calibrationReportA, $calibrationReportB) `
        -VariantNames @('baseline', 'duplicate') `
        -OutputPath $comparisonReport
    $comparisonReportObject = Get-Content -Raw -LiteralPath $comparisonReport | ConvertFrom-Json
    if ($comparisonReportObject.recommended_variant -ne 'baseline' -or
        $comparisonReportObject.locked_test_used_for_selection -ne $false -or
        $comparisonReportObject.variants.Count -ne 2) {
        throw 'The M7 transcription A/B comparison did not preserve calibration-only deterministic ranking.'
    }

    $null = New-Item -ItemType Directory -Path (Join-Path $fixtureRoot 'runs\foreign') -Force
    Write-M7Json (Join-Path $fixtureRoot 'runs\foreign\vad.json') @($persistedInterval)
    $lineageManifest = $manifest | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $lineageManifest.validation_set_id = 'm7-lineage-negative'
    $lineageManifest.cases[0] | Add-Member -NotePropertyName artifacts -NotePropertyValue ([pscustomobject]@{
        vad = '..\foreign\vad.json'
    })
    $lineageManifestPath = Join-Path $fixtureRoot 'lineage-manifest.json'
    Write-M7Json $lineageManifestPath $lineageManifest
    $lineageReport = Join-Path $fixtureRoot 'reports\lineage-fail.json'
    if ((Invoke-M7Cli $lineageManifestPath $lineageReport) -eq 0) {
        throw 'The cross-run artifact fixture was expected to fail.'
    }
    $lineageReportObject = Get-Content -Raw -LiteralPath $lineageReport | ConvertFrom-Json
    if (-not ($lineageReportObject.cases[0].errors -match 'outside the run directory')) {
        throw 'The M7 report did not explain the cross-run artifact lineage failure.'
    }

    $oneToOneLabels = Get-Content -Raw -LiteralPath (Join-Path $fixtureRoot 'labels\case-001.json') | ConvertFrom-Json
    $oneToOneLabels.speaker_turns = @($oneToOneLabels.speaker_turns) + @([pscustomobject]@{
        id = 'turn-duplicate-reference'
        start_seconds = 1.0
        end_seconds = 3.0
        speaker = 'target'
        overlap = $false
    })
    Write-M7Json (Join-Path $fixtureRoot 'labels\case-001-one-to-one.json') $oneToOneLabels
    $oneToOneManifest = $manifest | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $oneToOneManifest.validation_set_id = 'm7-speaker-one-to-one-negative'
    $oneToOneManifest.cases[0].label_file = 'labels/case-001-one-to-one.json'
    $oneToOneManifestPath = Join-Path $fixtureRoot 'one-to-one-manifest.json'
    Write-M7Json $oneToOneManifestPath $oneToOneManifest
    $oneToOneReport = Join-Path $fixtureRoot 'reports\one-to-one-fail.json'
    if ((Invoke-M7Cli $oneToOneManifestPath $oneToOneReport) -eq 0) {
        throw 'One predicted turn was incorrectly allowed to satisfy two reference speaker-identification turns.'
    }
    $oneToOneReportObject = Get-Content -Raw -LiteralPath $oneToOneReport | ConvertFrom-Json
    $oneToOneRecall = $oneToOneReportObject.cases[0].stages.speaker_identification.metrics |
        Where-Object name -eq 'speaker_match_recall'
    if ([math]::Abs([double]$oneToOneRecall.value - 0.5) -gt 0.000001) {
        throw 'Speaker-identification reference/prediction pairing was expected to be one-to-one.'
    }

    Write-M7Json (Join-Path $fixtureRoot 'labels\case-001-target.json') ([pscustomobject]@{
        schema_version = 1
        case_id = 'case-001'
        duration_seconds = 4.0
        target_speaker = 'target'
        label_scope = 'target_speaker'
        excluded_intervals = @($excludedInterval)
        speech_intervals = @($interval)
        speaker_turns = @($turn)
        transcript_segments = @($transcript)
    })
    $targetManifest = $manifest | ConvertTo-Json -Depth 20 | ConvertFrom-Json
    $targetManifest.validation_set_id = 'm7-target-extraction'
    $targetManifest.cases[0].evaluation_mode = 'target_extraction'
    $targetManifest.cases[0].label_file = 'labels/case-001-target.json'
    $targetManifestPath = Join-Path $fixtureRoot 'target-manifest.json'
    Write-M7Json $targetManifestPath $targetManifest
    $targetReport = Join-Path $fixtureRoot 'reports\target-pass.json'
    if ((Invoke-M7Cli $targetManifestPath $targetReport) -ne 0) {
        throw 'The coherent target-extraction fixture was expected to pass.'
    }
    $targetReportObject = Get-Content -Raw -LiteralPath $targetReport | ConvertFrom-Json
    if (-not $targetReportObject.cases[0].stages.target_extraction.passed -or
        $null -ne $targetReportObject.cases[0].stages.vad) {
        throw 'Target-extraction mode did not use the dedicated target-activity stage.'
    }

    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\diarization.json') @([pscustomobject]@{
        id = 'turn-001'
        startSeconds = 0.0
        endSeconds = 1.4
        speaker = 'target'
        overlap = $false
    })
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\transcription.json') @([pscustomobject]@{
        id = 'turn-001'
        startSeconds = 0.0
        endSeconds = 0.5
        text = 'world'
    })

    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\speaker-matches.json') @([pscustomobject]@{
        segmentId = 'turn-001'
        targetSpeaker = 'target'
        isMatch = $false
        confidence = 0.1
    })
    $failReport = Join-Path $fixtureRoot 'reports\fail.json'
    if ((Invoke-M7Cli $manifestPath $failReport) -eq 0) {
        throw 'The corrupted M7 fixture was expected to fail.'
    }
    if (-not (Test-Path -LiteralPath $failReport)) {
        throw 'The failing M7 report was not written.'
    }
    $failReportObject = Get-Content -Raw -LiteralPath $failReport | ConvertFrom-Json
    $errorTypes = @($failReportObject.cases[0].review.diarization.error_segments | ForEach-Object { $_.error_type })
    if ('missed_speech' -notin $errorTypes -or 'false_alarm' -notin $errorTypes) {
        throw 'The M7 diagnostics did not decompose the shifted turn into missed-speech and false-alarm intervals.'
    }
    $comparisonStatuses = @($failReportObject.cases[0].review.transcription_comparisons | ForEach-Object { $_.status })
    if ('missing_prediction' -notin $comparisonStatuses -or 'unexpected_prediction' -notin $comparisonStatuses) {
        throw 'The M7 review evidence did not preserve unmatched reference and recognized transcript intervals.'
    }

    Write-Host 'M7 validation fixture passed: exclusions, aggregate gates, identity diagnostics, error decomposition, and listenable transcript comparisons are persisted.'
    $global:LASTEXITCODE = 0
}
finally {
    if (Test-Path -LiteralPath $fixtureRoot) {
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
    }
}
