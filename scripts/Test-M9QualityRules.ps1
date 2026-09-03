[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-TestWave {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [int] $SampleRate = 16000,
        [int] $DurationSeconds = 1
    )

    $sampleCount = $SampleRate * $DurationSeconds
    $dataLength = $sampleCount * 2
    $writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($Path))
    try {
        $ascii = [System.Text.Encoding]::ASCII
        $writer.Write($ascii.GetBytes('RIFF'))
        $writer.Write([int](36 + $dataLength))
        $writer.Write($ascii.GetBytes('WAVE'))
        $writer.Write($ascii.GetBytes('fmt '))
        $writer.Write([int]16)
        $writer.Write([short]1)
        $writer.Write([short]1)
        $writer.Write([int]$SampleRate)
        $writer.Write([int]($SampleRate * 2))
        $writer.Write([short]2)
        $writer.Write([short]16)
        $writer.Write($ascii.GetBytes('data'))
        $writer.Write([int]$dataLength)
        $writer.Write([byte[]]::new($dataLength))
    }
    finally {
        $writer.Dispose()
    }
}

function Write-Json {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [Parameter(Mandatory)] $Value
    )

    ConvertTo-Json -InputObject $Value -Depth 20 | Set-Content -LiteralPath $Path -Encoding utf8
}

$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("VoiceFoundry-M9-" + [guid]::NewGuid().ToString('N'))
try {
    $appProject = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.App\VoiceFoundry.App.csproj')).Path
    & dotnet build $appProject --nologo -m:1 --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw 'The App host must build before the M9 fixture can run.'
    }

    $null = New-Item -ItemType Directory -Path $fixtureRoot -Force
    $audioPath = Join-Path $fixtureRoot 'input.wav'
    $segmentsPath = Join-Path $fixtureRoot 'segments.json'
    $qualityPath = Join-Path $fixtureRoot 'quality.json'
    $invalidSegmentsPath = Join-Path $fixtureRoot 'invalid-segments.json'
    $invalidQualityPath = Join-Path $fixtureRoot 'invalid-quality.json'

    Write-TestWave -Path $audioPath
    Write-Json -Path $segmentsPath -Value @(
        [pscustomobject]@{
            id = 'segment-valid'
            sourceId = 'source-001'
            startSeconds = 0.1
            endSeconds = 0.8
            text = 'hello'
            speaker = 'target'
            speakerMatch = $true
            words = @([pscustomobject]@{
                word = 'hello'
                startSeconds = 0.2
                endSeconds = 0.5
            })
        },
        [pscustomobject]@{
            id = 'segment-invalid'
            sourceId = 'source-001'
            startSeconds = 0.85
            endSeconds = 0.95
            text = ''
            speakerMatch = $false
            words = @()
        }
    )

    $appDll = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.App\bin\Debug\net8.0\VoiceFoundry.App.dll')).Path
    & dotnet $appDll --quality-rules $audioPath $segmentsPath $qualityPath | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        throw 'The valid M9 quality fixture was expected to complete with rule results.'
    }
    if (-not (Test-Path -LiteralPath $qualityPath)) {
        throw 'The M9 quality result was not written.'
    }

    $quality = @(Get-Content -Raw -LiteralPath $qualityPath | ConvertFrom-Json)
    if ($quality.Count -ne 2) {
        throw 'The M9 fixture expected two quality-assessed segments.'
    }
    $accepted = @($quality | Where-Object { $_.quality.accepted -eq $true })
    $rejected = @($quality | Where-Object { $_.quality.accepted -eq $false })
    if ($accepted.Count -ne 1 -or $rejected.Count -ne 1) {
        throw 'The M9 fixture expected exactly one accepted and one rejected segment.'
    }
    $flags = @($rejected[0].quality.flags)
    foreach ($expectedFlag in @('duration_below_minimum', 'speaker_not_matched', 'transcript_missing')) {
        if ($flags -notcontains $expectedFlag) {
            throw "The rejected segment did not contain expected flag '$expectedFlag'."
        }
    }

    Write-Json -Path $invalidSegmentsPath -Value @([pscustomobject]@{
        id = 'segment-outside-audio'
        sourceId = 'source-001'
        startSeconds = 0.9
        endSeconds = 1.2
        text = 'outside'
        speakerMatch = $true
        words = @()
    })
    & dotnet $appDll --quality-rules $audioPath $invalidSegmentsPath $invalidQualityPath | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -eq 0) {
        throw 'The invalid M9 interval fixture was expected to fail.'
    }

    Write-Host 'M9 quality fixture passed: rule flags and acceptance are persisted, and invalid intervals are rejected.' -ForegroundColor Green
    $global:LASTEXITCODE = 0
}
finally {
    if (Test-Path -LiteralPath $fixtureRoot) {
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
    }
}
