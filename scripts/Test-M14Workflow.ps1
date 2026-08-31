param(
    [string]$Workspace = ".dotnet\m14-workflow",
    [switch]$NoBuild
)

$ErrorActionPreference = "Stop"
$dotnetHome = (Resolve-Path ".dotnet").Path
$env:DOTNET_CLI_HOME = $dotnetHome
$env:NUGET_PACKAGES = Join-Path $dotnetHome "nuget-packages"

if (-not $NoBuild) {
    dotnet build VoiceFoundry.Validation.Workflow\VoiceFoundry.Validation.Workflow.csproj --nologo --no-restore -m:1 -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

dotnet VoiceFoundry.Validation.Workflow\bin\Debug\net8.0\VoiceFoundry.Validation.Workflow.dll $Workspace
exit $LASTEXITCODE
