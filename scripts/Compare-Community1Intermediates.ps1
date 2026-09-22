[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $CachePath,
    [Parameter(Mandatory)] [string] $OfficialDiagnosticsPath,
    [Parameter(Mandatory)] [string] $OutputPath,
    [string] $PythonExecutable = (Join-Path $PSScriptRoot '..\.dotnet\pyannote-community1\.venv\Scripts\python.exe')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$cache = [IO.Path]::GetFullPath($CachePath)
$official = [IO.Path]::GetFullPath($OfficialDiagnosticsPath)
$output = [IO.Path]::GetFullPath($OutputPath)
$python = [IO.Path]::GetFullPath($PythonExecutable)
foreach ($inputPath in @($cache, $official, $python)) {
    if (-not (Test-Path -LiteralPath $inputPath -PathType Leaf)) {
        throw "Required Community-1 parity input was not found: $inputPath"
    }
}

& $python (Join-Path $PSScriptRoot 'community1_compare_intermediates.py') `
    --cache $cache `
    --official $official `
    --output $output
if ($LASTEXITCODE -ne 0) {
    throw "Community-1 intermediate comparison failed with exit code $LASTEXITCODE."
}
