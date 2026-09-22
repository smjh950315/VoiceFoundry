[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PythonExecutablePath,

    [Parameter(Mandatory)]
    [string] $PipelineDirectory,

    [Parameter(Mandatory)]
    [string] $AudioPath,

    [Parameter(Mandatory)]
    [string] $OutputDirectory,

    [string] $DiagnosticsPath = '',

    [ValidateSet('cpu', 'cuda')]
    [string] $Device = 'cpu',

    [ValidateRange(1, 128)]
    [Nullable[int]] $NumSpeakers,

    [ValidateRange(1, 128)]
    [Nullable[int]] $MinSpeakers,

    [ValidateRange(1, 128)]
    [Nullable[int]] $MaxSpeakers,

    [switch] $TrustPipelineCheckpoints,

    [switch] $Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-RequiredPath {
    param(
        [string] $Path,
        [string] $Description,
        [ValidateSet('Leaf', 'Container')]
        [string] $PathType
    )

    $resolved = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $resolved -PathType $PathType)) {
        throw "$Description was not found: $resolved"
    }
    return $resolved
}

$pythonPath = Resolve-RequiredPath -Path $PythonExecutablePath -Description 'Python executable' -PathType Leaf
$pipelinePath = Resolve-RequiredPath -Path $PipelineDirectory -Description 'Official Community-1 pipeline directory' -PathType Container
$audioFullPath = Resolve-RequiredPath -Path $AudioPath -Description 'Input audio' -PathType Leaf
$outputFullPath = [IO.Path]::GetFullPath($OutputDirectory)
$runnerPath = Join-Path $PSScriptRoot 'community1_reference.py'

if (-not (Test-Path -LiteralPath (Join-Path $pipelinePath 'config.yaml') -PathType Leaf)) {
    throw 'The official Community-1 pipeline directory must contain config.yaml. The project ONNX conversion directory is not sufficient.'
}
if ($null -ne $NumSpeakers -and ($null -ne $MinSpeakers -or $null -ne $MaxSpeakers)) {
    throw 'NumSpeakers cannot be combined with MinSpeakers or MaxSpeakers.'
}
if ($null -ne $MinSpeakers -and $null -ne $MaxSpeakers -and $MinSpeakers -gt $MaxSpeakers) {
    throw 'MinSpeakers cannot exceed MaxSpeakers.'
}

$arguments = @(
    $runnerPath,
    '--pipeline-directory', $pipelinePath,
    '--audio', $audioFullPath,
    '--output-directory', $outputFullPath,
    '--device', $Device
)
if ($null -ne $NumSpeakers) {
    $arguments += @('--num-speakers', [string]$NumSpeakers)
}
if ($null -ne $MinSpeakers) {
    $arguments += @('--min-speakers', [string]$MinSpeakers)
}
if ($null -ne $MaxSpeakers) {
    $arguments += @('--max-speakers', [string]$MaxSpeakers)
}
if (-not [string]::IsNullOrWhiteSpace($DiagnosticsPath)) {
    $arguments += @('--diagnostics-path', [IO.Path]::GetFullPath($DiagnosticsPath))
}
if ($Force) {
    $arguments += '--force'
}
if ($TrustPipelineCheckpoints) {
    $arguments += '--trust-pipeline-checkpoints'
}

Write-Host 'Running the official Community-1 reference entirely from the selected local environment.' -ForegroundColor Cyan
Write-Host "Pipeline: $pipelinePath"
Write-Host "Audio: $audioFullPath"
Write-Host "Output: $outputFullPath"
& $pythonPath @arguments
if ($LASTEXITCODE -ne 0) {
    throw "Community-1 reference failed with exit code $LASTEXITCODE."
}

Write-Host "Official reference artifacts: $outputFullPath" -ForegroundColor Green
