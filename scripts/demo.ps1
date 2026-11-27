param([ValidateSet('accept','accept_then_timeout','delayed_lookup','reject','transient_error','no_idempotency','duplicate_callback')][string]$Scenario='accept_then_timeout',[string]$BaseUrl='http://localhost:5080')
$ErrorActionPreference='Stop'
$headers=@{'Idempotency-Key'=[guid]::NewGuid().ToString();'X-Demo-Actor'='demo-script'}
$body=@{amountMinor=12500;currency='GTQ';reference='Demo synthetic';scenario=$Scenario}|ConvertTo-Json
$created=Invoke-RestMethod "$BaseUrl/api/operations" -Method Post -Headers $headers -ContentType 'application/json' -Body $body
Write-Output "Operation $($created.operationId)"
for($i=0;$i -lt 120;$i++) {
    $detail=Invoke-RestMethod "$BaseUrl/api/operations/$($created.operationId)" -Headers $headers
    Write-Output "$($detail.operation.state) | attempts=$($detail.attempts.Count)"
    if($detail.operation.state -in @('accepted','rejected','manual_review')) { $detail.timeline | Format-Table at,previousState,nextState,evidence; break }
    Start-Sleep -Milliseconds 500
}
if($detail.operation.state -notin @('accepted','rejected','manual_review')) { throw 'Demo did not finish in 60 seconds' }
Invoke-RestMethod "http://localhost:5081/provider/operations/$($created.operationId)" | Format-List
