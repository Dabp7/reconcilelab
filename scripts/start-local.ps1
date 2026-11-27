param([string]$DotnetPath = 'dotnet', [int]$Workers = 2, [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not $NoBuild) { & $DotnetPath build; if ($LASTEXITCODE -ne 0) { throw 'Build failed' } }
    New-Item -ItemType Directory -Path '.local' -Force | Out-Null
    foreach ($project in @('ReconcileLab.Api', 'ProviderSimulator')) {
        & $DotnetPath "src/$project/bin/Debug/net10.0/$project.dll" --migrate --migrate-only
        if ($LASTEXITCODE -ne 0) { throw "Migration failed: $project" }
    }
    $owned = @()
    foreach ($entry in @(@{Name='ReconcileLab.Api';Port=5080}, @{Name='ProviderSimulator';Port=5081})) {
        $dll = Join-Path $root "src/$($entry.Name)/bin/Debug/net10.0/$($entry.Name).dll"
        $argsList = '"' + $dll + '" --urls http://127.0.0.1:' + $entry.Port
        $child = Start-Process -FilePath $DotnetPath -ArgumentList $argsList -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput "$root/.local/$($entry.Name).log" -RedirectStandardError "$root/.local/$($entry.Name).err.log"
        $owned += $child.Id
    }
    for ($i=0; $i -lt $Workers; $i++) {
        $dll = Join-Path $root 'src/ReconcileLab.Worker/bin/Debug/net10.0/ReconcileLab.Worker.dll'
        $child = Start-Process -FilePath $DotnetPath -ArgumentList ('"' + $dll + '"') -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput "$root/.local/worker-$i.log" -RedirectStandardError "$root/.local/worker-$i.err.log"
        $owned += $child.Id
    }
    ConvertTo-Json -InputObject ([int[]]$owned) | Set-Content -LiteralPath '.local/processes.json'
    Write-Output "API http://127.0.0.1:5080 | provider http://127.0.0.1:5081 | $Workers workers. UI: npm --prefix apps/web run dev"
} finally { Pop-Location }
