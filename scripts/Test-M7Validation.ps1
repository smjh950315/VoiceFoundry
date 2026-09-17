[CmdletBinding()]
param()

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

    $appDll = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.App\bin\Debug\net8.0\VoiceFoundry.App.dll')).Path
    & dotnet $appDll --m7-evaluate $ManifestPath $ReportPath | ForEach-Object { Write-Host $_ }
    return $LASTEXITCODE
}

$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("VoiceFoundry-M7-" + [guid]::NewGuid().ToString('N'))
try {
    $appProject = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.App\VoiceFoundry.App.csproj')).Path
    & dotnet build $appProject --nologo -m:1 --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw 'The App host must build before the M7 fixture can run.'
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
    $persistedTranscript = [pscustomobject]@{ id = 'turn-001'; startSeconds = 1.0; endSeconds = 3.0; text = 'hello' }
    $excludedInterval = [pscustomobject]@{ id = 'opening'; start_seconds = 3.0; end_seconds = 4.0; reason = 'Unlabeled opening theme' }
    $excludedSpeech = [pscustomobject]@{ id = 'speech-opening'; startSeconds = 3.2; endSeconds = 3.8; speechProbability = 1.0 }
    $excludedTurn = [pscustomobject]@{ id = 'turn-opening'; startSeconds = 3.2; endSeconds = 3.8; speaker = 'singer'; overlap = $false }
    $excludedTranscript = [pscustomobject]@{ id = 'turn-opening'; startSeconds = 3.2; endSeconds = 3.8; text = 'theme song' }

    Write-M7Json (Join-Path $fixtureRoot 'labels\case-001.json') ([pscustomobject]@{
        schema_version = 1
        case_id = 'case-001'
        duration_seconds = 4.0
        target_speaker = 'target'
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
        vad = [pscustomobject]@{ speech_recall_min = 1.0; speech_precision_min = 1.0 }
        diarization = [pscustomobject]@{ der_max = 0.0; speaker_count_must_match = $true; exclude_overlapping_speech = $true }
        speaker_identification = [pscustomobject]@{ precision_min = 1.0; recall_min = 1.0 }
        transcription = [pscustomobject]@{ character_error_rate_max = 0.0; empty_transcript_rate_max = 0.0; ignore_whitespace = $true; ignore_punctuation = $false }
        persistence = [pscustomobject]@{ require_source_audio = $true; require_extracted_audio = $true; require_database = $true }
    })

    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\vad.json') @($persistedInterval, $excludedSpeech)
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\diarization.json') @($persistedTurn, $excludedTurn)
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\speaker-matches.json') @(
        [pscustomobject]@{ segmentId = 'turn-001'; targetSpeaker = 'target'; isMatch = $true; confidence = 1.0 },
        [pscustomobject]@{ segmentId = 'turn-opening'; targetSpeaker = 'target'; isMatch = $true; confidence = 1.0 }
    )
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\transcription.json') @($persistedTranscript, $excludedTranscript)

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
        }
        throw 'The matching M7 fixture was expected to pass.'
    }
    if (-not (Test-Path -LiteralPath $passReport)) {
        throw 'The passing M7 report was not written.'
    }
    $passReportObject = Get-Content -Raw -LiteralPath $passReport | ConvertFrom-Json
    if ($passReportObject.schema_version -ne 2) {
        throw 'The M7 report was expected to use schema version 2.'
    }
    if ($passReportObject.cases[0].review.diarization.error_segments.Count -ne 0) {
        throw 'The matching M7 fixture was not expected to contain diarization errors.'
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

    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\diarization.json') @([pscustomobject]@{
        id = 'turn-001'
        startSeconds = 0.0
        endSeconds = 2.0
        speaker = 'target'
        overlap = $false
    })
    Write-M7Json (Join-Path $fixtureRoot 'runs\case-001\transcription.json') @([pscustomobject]@{
        id = 'turn-001'
        startSeconds = 0.0
        endSeconds = 2.0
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

    Write-Host 'M7 validation fixture passed: exclusions, aggregate gates, error decomposition, and listenable transcript comparisons are persisted.'
    $global:LASTEXITCODE = 0
}
finally {
    if (Test-Path -LiteralPath $fixtureRoot) {
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
    }
}
