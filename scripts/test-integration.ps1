param([string]$DotnetPath = 'dotnet', [switch]$KeepRunning)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & "$PSScriptRoot/start-local.ps1" -DotnetPath $DotnetPath
    foreach ($port in @(5080,5081)) {
        $ready = $false
        for ($i=0; $i -lt 100; $i++) {
            try { Invoke-RestMethod "http://127.0.0.1:$port/health" | Out-Null; $ready=$true; break } catch { Start-Sleep -Milliseconds 200 }
        }
        if (-not $ready) { throw "Service $port failed to start; inspect .local logs" }
    }
    $env:RECONCILE_INTEGRATION = '1'
    & $DotnetPath test --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
} finally {
    Remove-Item Env:RECONCILE_INTEGRATION -ErrorAction SilentlyContinue
    if (-not $KeepRunning) { & "$PSScriptRoot/stop-local.ps1" }
    Pop-Location
}
