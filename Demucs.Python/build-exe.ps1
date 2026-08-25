param(
    [string] $Python = "python",
    [string] $Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot ".")).Path
$dist = Join-Path $projectRoot "dist\$Configuration"
$work = Join-Path $projectRoot "build\$Configuration"
$spec = Join-Path $projectRoot "build\$Configuration\spec"
New-Item -ItemType Directory -Force -Path $dist, $work, $spec | Out-Null

& $Python -m PyInstaller --clean --noconfirm --onefile `
    --name "Demucs.Python" `
    --collect-all demucs `
    --distpath $dist `
    --workpath $work `
    --specpath $spec `
    (Join-Path $projectRoot "src\demucs_backend\__main__.py")
if ($LASTEXITCODE -ne 0) { throw "PyInstaller failed with exit code $LASTEXITCODE." }
