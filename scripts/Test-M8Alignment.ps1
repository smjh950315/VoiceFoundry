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

function Assert-NearlyEqual {
    param(
        [Parameter(Mandatory)] [double] $Actual,
        [Parameter(Mandatory)] [double] $Expected,
        [Parameter(Mandatory)] [string] $Description
    )

    if ([math]::Abs($Actual - $Expected) -gt 0.000001) {
        throw "$Description was $Actual, expected $Expected."
    }
}

$fixtureRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("VoiceFoundry-M8-" + [guid]::NewGuid().ToString('N'))
try {
    $appProject = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.App\VoiceFoundry.App.csproj')).Path
    & dotnet build $appProject --nologo -m:1 --no-restore
    if ($LASTEXITCODE -ne 0) {
        throw 'The App host must build before the M8 fixture can run.'
    }

    $null = New-Item -ItemType Directory -Path $fixtureRoot -Force
    $audioPath = Join-Path $fixtureRoot 'input.wav'
    $transcriptionPath = Join-Path $fixtureRoot 'transcription.json'
    $alignedPath = Join-Path $fixtureRoot 'aligned.json'
    $invalidTranscriptionPath = Join-Path $fixtureRoot 'invalid-transcription.json'
    $invalidOutputPath = Join-Path $fixtureRoot 'invalid-aligned.json'

    Write-TestWave -Path $audioPath
    Write-Json -Path $transcriptionPath -Value @([pscustomobject]@{
        id = 'turn-001'
        startSeconds = 0.2
        endSeconds = 0.8
        text = 'hello world'
        words = @()
    })

    $appDll = (Resolve-Path (Join-Path $PSScriptRoot '..\VoiceFoundry.App\bin\Debug\net8.0\VoiceFoundry.App.dll')).Path
    & dotnet $appDll --align-words $audioPath $transcriptionPath $alignedPath | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) {
        throw 'The valid M8 alignment fixture was expected to pass.'
    }
    if (-not (Test-Path -LiteralPath $alignedPath)) {
        throw 'The M8 aligned transcription was not written.'
    }

    $aligned = @(Get-Content -Raw -LiteralPath $alignedPath | ConvertFrom-Json)
    if ($aligned.Count -ne 1 -or @($aligned[0].words).Count -ne 2) {
        throw 'The M8 fixture expected one segment containing two word timings.'
    }
    Assert-NearlyEqual -Actual ([double]$aligned[0].words[0].startSeconds) -Expected 0.2 -Description 'First word start'
    Assert-NearlyEqual -Actual ([double]$aligned[0].words[0].endSeconds) -Expected 0.5 -Description 'First word end'
    Assert-NearlyEqual -Actual ([double]$aligned[0].words[1].startSeconds) -Expected 0.5 -Description 'Second word start'
    Assert-NearlyEqual -Actual ([double]$aligned[0].words[1].endSeconds) -Expected 0.8 -Description 'Second word end'

    Write-Json -Path $invalidTranscriptionPath -Value @([pscustomobject]@{
        id = 'turn-invalid'
        startSeconds = 0.2
        endSeconds = 1.2
        text = 'outside audio'
        words = @()
    })
    & dotnet $appDll --align-words $audioPath $invalidTranscriptionPath $invalidOutputPath | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -eq 0) {
        throw 'The invalid M8 interval fixture was expected to fail.'
    }

    Write-Host 'M8 alignment fixture passed: proportional word timing is persisted and invalid intervals are rejected.' -ForegroundColor Green
    $global:LASTEXITCODE = 0
}
finally {
    if (Test-Path -LiteralPath $fixtureRoot) {
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
    }
}
