$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$pidFile = Join-Path $root '.local/processes.json'
if (Test-Path -LiteralPath $pidFile) {
    foreach ($childId in (Get-Content -LiteralPath $pidFile -Raw | ConvertFrom-Json)) {
        $process = Get-Process -Id $childId -ErrorAction SilentlyContinue
        if ($process -and $process.ProcessName -eq 'dotnet') { Stop-Process -Id $childId }
    }
    Remove-Item -LiteralPath $pidFile
}
