# Only used for default asset locations. Explicit command arguments take precedence.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repository = Split-Path -Parent $PSScriptRoot
$root = $env:VOICEFOUNDRY_ASSETS_ROOT
if ([string]::IsNullOrWhiteSpace($root)) {
    $localFile = Join-Path $repository 'config\local\assets-root.txt'
    if (-not (Test-Path -LiteralPath $localFile -PathType Leaf)) {
        return $repository
    }
    $root = [string](Get-Content -LiteralPath $localFile -Raw)
}

$root = $root.Trim()
if (-not [IO.Path]::IsPathFullyQualified($root) -or
    -not (Test-Path -LiteralPath $root -PathType Container)) {
    throw "VoiceFoundry asset root must be an accessible absolute directory: '$root'."
}
return [IO.Path]::GetFullPath($root)
