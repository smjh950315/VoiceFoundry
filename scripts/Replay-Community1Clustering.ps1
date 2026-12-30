[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CachePath,
    [Parameter(Mandatory)] [string] $OutputPath,
    [string] $ModelDirectory = '',
    [string] $PythonExecutable = (Join-Path $PSScriptRoot '..\.dotnet\pyannote-community1\.venv\Scripts\python.exe')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$cache = [IO.Path]::GetFullPath($CachePath)
$output = [IO.Path]::GetFullPath($OutputPath)
if ([string]::IsNullOrWhiteSpace($ModelDirectory)) {
    $assetRoot = & (Join-Path $PSScriptRoot 'Get-VoiceFoundryAssetRoot.ps1')
    $ModelDirectory = Join-Path $assetRoot 'models\pyannote-speaker-diarization-community-1'
}
$modelRoot = [IO.Path]::GetFullPath($ModelDirectory)
$transform = Join-Path $modelRoot 'plda\xvec_transform.npz'
$plda = Join-Path $modelRoot 'plda\plda.npz'
$python = [IO.Path]::GetFullPath($PythonExecutable)
foreach ($inputPath in @($cache, $transform, $plda, $python)) {
    if (-not (Test-Path -LiteralPath $inputPath -PathType Leaf)) {
        throw "Required Community-1 clustering input was not found: $inputPath"
    }
}

& $python (Join-Path $PSScriptRoot 'community1_cluster_cache.py') `
    --cache $cache `
    --transform $transform `
    --plda $plda `
    --output $output
if ($LASTEXITCODE -ne 0) {
    throw "Community-1 clustering replay failed with exit code $LASTEXITCODE."
}
