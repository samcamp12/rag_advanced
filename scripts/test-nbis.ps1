# Captures the original 14 NBIS questions without changing their wording or answer key.
# Outcomes describe API behavior; correctness must be checked against expectedAnswer.
param([string]$ApiUrl = 'http://localhost:5110')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$suite = Get-Content -LiteralPath (Join-Path $root 'evaluation\nbis-crosscheck.json') -Raw | ConvertFrom-Json
$catalog = Invoke-RestMethod -Uri "$ApiUrl/api/documents?ticker=NBIS&pageSize=100" -TimeoutSec 15
$documents = foreach ($filename in $suite.sources) {
    $found = @($catalog.items | Where-Object { $_.currentVersion.filename -eq $filename })
    if ($found.Count -ne 1 -or $found[0].currentVersion.status -ne 'ready') { throw "Expected one ready filing: $filename" }
    $found[0]
}
$output = Join-Path $root ('evaluation\results\nbis-current-' + [datetime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
New-Item -ItemType Directory -Path $output | Out-Null
$results = [System.Collections.Generic.List[object]]::new()
Write-Host "Results: $output"
foreach ($case in $suite.questions) {
    $body = @{ question=$case.question; ticker='NBIS'; documentIds=@($documents.documentId); mode='rag'; retrievalEnabled=$true } | ConvertTo-Json -Depth 5
    $answer = Invoke-RestMethod -Uri "$ApiUrl/api/chat/ask" -Method Post -ContentType 'application/json' -Body $body -TimeoutSec 240
    $trace = Invoke-RestMethod -Uri "$ApiUrl/api/rag-runs/$($answer.retrievalTraceId)" -TimeoutSec 15
    $trace | ConvertTo-Json -Depth 60 | Set-Content -LiteralPath (Join-Path $output ('current-' + $case.id + '-trace.json')) -Encoding utf8
    $outcome = if (-not $answer.abstained) { 'answered' } elseif ($answer.abstentionReason -eq 'insufficient_evidence') { 'insufficient_evidence' } else { 'technical_abstention' }
    $results.Add([pscustomobject]@{ id=$case.id; question=$case.question; expectedAnswer=$case.expectedAnswer; outcome=$outcome; response=$answer })
    [pscustomobject]@{ apiUrl=$ApiUrl; documents=$documents; results=$results.ToArray() } | ConvertTo-Json -Depth 60 | Set-Content -LiteralPath (Join-Path $output 'current-results.json') -Encoding utf8
    Write-Host ("{0}: {1} - {2}" -f $case.id, $outcome, $answer.answer)
}
$results | Select-Object id,question,expectedAnswer,outcome,@{n='actualAnswer';e={$_.response.answer}} | ConvertTo-Html -Title 'NBIS baseline: review against answer key' | Set-Content -LiteralPath (Join-Path $output 'current-report.html') -Encoding utf8
Write-Host (Join-Path $output 'current-report.html')
