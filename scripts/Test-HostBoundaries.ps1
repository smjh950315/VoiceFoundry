param([string]$Configuration = 'Debug')

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
foreach ($hostProject in 'VoiceFoundry.App', 'VoiceFoundry.Web', 'VoiceFoundry.Validation.Workflow') {
    $output = Join-Path $repo "$hostProject/bin/$Configuration/net8.0/$hostProject"
    $manifest = Get-Content -Raw -LiteralPath "$output.deps.json" | ConvertFrom-Json
    $hasEvaluator = @($manifest.libraries.PSObject.Properties.Name -like 'VoiceFoundry.Validation.M7/*').Count -gt 0
    if ($hasEvaluator -ne ($hostProject -eq 'VoiceFoundry.Validation.Workflow')) {
        throw "Unexpected M7 evaluator dependency in $hostProject."
    }
    if ($hostProject -eq 'VoiceFoundry.Validation.Workflow') {
        $target = $manifest.targets.PSObject.Properties[$manifest.runtimeTarget.name].Value
        $workflow = $target.PSObject.Properties | Where-Object Name -like "$hostProject/*"
        $dependencies = $workflow.Value.dependencies.PSObject.Properties.Name
        if ('VoiceFoundry.Hosting' -notin $dependencies -or ($dependencies -like 'VoiceFoundry.Processing.*')) {
            throw 'Workflow must reach processing providers through Hosting.'
        }
    }
    if ($hostProject -eq 'VoiceFoundry.Web') { continue }

    $help = & dotnet "$output.dll" --help
    if ($LASTEXITCODE -ne 0) { throw "$hostProject --help failed." }
    $commands = foreach ($line in $help) {
        if ($line -match '^\s+(--[\w-]+)') { $Matches[1] }
    }
    if ($hostProject -eq 'VoiceFoundry.App') {
        if ('--run-pipeline' -notin $commands -or ($commands -match '(-smoke|--m7-evaluate|--inspect-onnx)$')) {
            throw 'The App command list must contain pipeline execution commands only.'
        }
    }
    elseif ('--m7-evaluate' -notin $commands -or '--run-pipeline' -in $commands -or '--export-dataset' -in $commands) {
        throw 'The Workflow command list must expose offline validation.'
    }
}
Write-Host 'Host dependency and command checks passed.'
