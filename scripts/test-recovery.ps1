param([string]$DotnetPath='dotnet',[switch]$NoBuild)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    & "$PSScriptRoot/start-local.ps1" -DotnetPath $DotnetPath -Workers 1 -NoBuild:$NoBuild
    for($i=0;$i -lt 100;$i++) { try { Invoke-RestMethod http://localhost:5080/health | Out-Null; Invoke-RestMethod http://localhost:5081/health | Out-Null; break } catch { Start-Sleep -Milliseconds 200 } }
    $headers=@{'X-Demo-Actor'='recovery-test';'Idempotency-Key'=[guid]::NewGuid().ToString()}
    # Drain previous recovery runs before injecting a new fault. Do not delete data.
    for($i=0;$i -lt 200;$i++) {
        $previous=Invoke-RestMethod http://localhost:5080/api/operations -Headers $headers
        if(@($previous | Where-Object {$_.state -notin @('accepted','rejected','manual_review')}).Count -eq 0) { break }
        Start-Sleep -Milliseconds 300
    }
    if(@($previous | Where-Object {$_.state -notin @('accepted','rejected','manual_review')}).Count -ne 0) { throw 'Previous recovery run did not drain' }
    [int[]]$ownedPids=Get-Content -LiteralPath '.local/processes.json' -Raw|ConvertFrom-Json
    Stop-Process -Id $ownedPids[-1]
    ConvertTo-Json -InputObject ([int[]]@($ownedPids[0],$ownedPids[1]))|Set-Content -LiteralPath '.local/processes.json'
    $body=@{amountMinor=100;currency='GTQ';reference='recovery-test';scenario='accept_then_timeout'}|ConvertTo-Json
    $created=Invoke-RestMethod http://localhost:5080/api/operations -Method Post -Headers $headers -ContentType application/json -Body $body
    $dll=Join-Path $root 'src/ReconcileLab.Worker/bin/Debug/net10.0/ReconcileLab.Worker.dll'
    $env:Worker__CrashAfterProvider='true'
    $startInfo=New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName=$DotnetPath
    $startInfo.Arguments='"'+$dll+'"'
    $startInfo.WorkingDirectory=$root
    $startInfo.UseShellExecute=$false
    $startInfo.CreateNoWindow=$true
    $startInfo.WindowStyle=[System.Diagnostics.ProcessWindowStyle]::Hidden
    $doomed=[System.Diagnostics.Process]::Start($startInfo)
    Remove-Item Env:Worker__CrashAfterProvider
    if(-not $doomed.WaitForExit(30000)) { Stop-Process -Id $doomed.Id; throw 'Fault injection did not terminate the worker' }
    if($doomed.ExitCode -ne 70) { throw "Unexpected crash code $($doomed.ExitCode)" }
    $pending=Invoke-RestMethod "http://localhost:5080/api/operations/$($created.operationId)" -Headers $headers
    if($pending.operation.state -ne 'submitting') { throw 'Expected durable submitting state after crash' }
    $normal=Start-Process -FilePath $DotnetPath -ArgumentList ('"'+$dll+'"') -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput "$root/.local/recovery-normal.log" -RedirectStandardError "$root/.local/recovery-normal.err.log"
    ConvertTo-Json -InputObject ([int[]]@($ownedPids[0],$ownedPids[1],$normal.Id))|Set-Content -LiteralPath '.local/processes.json'
    for($i=0;$i -lt 250;$i++) {
        $detail=Invoke-RestMethod "http://localhost:5080/api/operations/$($created.operationId)" -Headers $headers
        if($detail.operation.state -eq 'accepted') { break }
        Start-Sleep -Milliseconds 300
    }
    if($detail.operation.state -ne 'accepted') { throw 'Expired lease was not recovered' }
    $record=Invoke-RestMethod "http://localhost:5081/provider/operations/$($created.operationId)"
    if($record.effectCount -ne 1 -or $record.submitCount -ne 1) { throw 'Recovery repeated the remote effect' }
    Write-Output "PASS: worker exited 70 after provider acceptance, new worker recovered expired lease, state accepted, effectCount=1 submitCount=1 ($($created.operationId))"
} finally {
    Remove-Item Env:Worker__CrashAfterProvider -ErrorAction SilentlyContinue
    & "$PSScriptRoot/stop-local.ps1"
    Pop-Location
}
