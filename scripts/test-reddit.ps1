# Runs the existing answer key through the same .NET API as Chat. No Python required.
param(
    [string]$ApiUrl = 'http://localhost:5110',
    [string[]]$QuestionIds,
    [switch]$List,
    [ValidateRange(1, 3600)][int]$TimeoutSeconds = 180
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$suite = Get-Content -LiteralPath (Join-Path $root 'evaluation\reddit-crosscheck.json') -Raw | ConvertFrom-Json
$cases = @($suite.questions)
if ($QuestionIds) {
    foreach ($id in $QuestionIds) {
        if ($id -notin $cases.id) { throw "Unknown question ID: $id" }
    }
    $cases = @($cases | Where-Object { $_.id -in $QuestionIds })
}
if ($List) {
    $cases | ForEach-Object { Write-Output ("{0}: {1}`nExpected: {2}`n" -f $_.id, $_.question, $_.expected_answer) }
    return
}

function Test-Fact($Check, [string]$Answer) {
    if ($Check.type -eq 'regex') { return $Answer -match $Check.pattern }
    $scales = @{ thousand=1000; k=1000; million=1000000; m=1000000; mm=1000000; billion=1000000000; b=1000000000; bn=1000000000; trillion=1000000000000 }
    $pattern = '(?i)(?<![\w.])[-\u2212]?\s*\$?\s*(?<number>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s*(?<unit>trillion|billion|million|thousand|bn|mm|[bmk])?(?!\w)(?!\.\d)(?<percent>\s*%)?'
    foreach ($match in [regex]::Matches($Answer, $pattern)) {
        if ($match.Groups['percent'].Success -ne ($Check.type -eq 'percent')) { continue }
        $numberText = $match.Groups['number'].Value.Replace(',', '')
        $number = [decimal]::Parse($numberText, [cultureinfo]::InvariantCulture)
        $unit = $match.Groups['unit'].Value.ToLowerInvariant()
        $scale = if ($unit) { [decimal]$scales[$unit] } else { [decimal]1 }
        $number *= $scale
        $tolerance = [decimal]$Check.tolerance
        if ($Check.type -eq 'money') {
            $digits = if ($numberText.Contains('.')) { $numberText.Split('.')[1].Length } else { 0 }
            $rounding = [decimal]0.5 * $scale / [decimal][Math]::Pow(10, $digits)
            # Accept stated rounding precision, capped at 0.1% of the expected amount.
            $tolerance = [Math]::Max($tolerance, [Math]::Min($rounding, [Math]::Abs([decimal]$Check.value) * [decimal]0.001))
        }
        if ([Math]::Abs($number - [decimal]$Check.value) -le $tolerance) { return $true }
    }
    return $false
}

# Require the complete, exact corpus before making generation requests.
$catalog = @()
$page = 1
do {
    $batch = Invoke-RestMethod -Uri "$ApiUrl/api/documents?ticker=RDDT&pageSize=100&page=$page" -TimeoutSec 15
    $catalog += $batch.items
    $page++
} while ($catalog.Count -lt $batch.totalCount)
$documents = foreach ($property in $suite.sources.PSObject.Properties) {
    $filename = $property.Value.filename
    $matchingDocuments = @($catalog | Where-Object { $_.currentVersion.filename -eq $filename })
    if ($matchingDocuments.Count -ne 1 -or $matchingDocuments[0].currentVersion.status -ne 'ready') {
        throw "Expected exactly one Ready document: $filename. Import the Reddit folder and wait for indexing."
    }
    $matchingDocuments[0]
}
$output = Join-Path $root ('evaluation\results\reddit-ps-' + [datetime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ'))
New-Item -ItemType Directory -Path $output | Out-Null
$results = [System.Collections.Generic.List[object]]::new()
$timer = [diagnostics.stopwatch]::StartNew()
Write-Host "Running $($cases.Count) questions against $ApiUrl. Normal model charges apply."
foreach ($case in $cases) {
    $answer = $null
    $notes = @()
    $status = 'ERROR'
    try {
        $body = @{ question=$case.question; documentIds=@($documents.documentId); mode='rag'; retrievalEnabled=$true } | ConvertTo-Json -Depth 5
        $answer = Invoke-RestMethod -Uri "$ApiUrl/api/chat/ask" -Method Post -ContentType 'application/json' -Body $body -TimeoutSec $TimeoutSeconds
        if ($null -eq $answer.abstained -or $null -eq $answer.answer -or $null -eq $answer.citations) { throw 'Malformed AskResponse' }
        if (-not $case.answerable) {
            if ($answer.abstained -and $answer.abstentionReason -eq 'insufficient_evidence') { $status = 'PASS' }
            elseif ($answer.abstained -or $answer.answer -match 'not (disclosed|provided|reported|available)|cannot (be )?determin|does not (disclose|provide)|do not (disclose|provide)|insufficient (evidence|information)') {
                $status = 'REVIEW'; $notes += 'Inspect the missing-information answer or technical abstention.'
            }
            else { $status = 'FAIL'; $notes += 'Expected missing-information acknowledgment.' }
        }
        elseif ($answer.abstained) { $status = 'FAIL'; $notes += "Unexpected abstention: $($answer.abstentionReason)" }
        else {
            foreach ($check in $case.checks) {
                if (-not (Test-Fact $check $answer.answer)) { $notes += $check.label }
            }
            if (@($answer.citations).Count -eq 0) { $notes += 'Missing citations.' }
            $status = if ($notes.Count) { 'FAIL' } elseif ($case.manual_review) { 'REVIEW' } else { 'PASS' }
        }
    }
    catch { $status = 'ERROR'; $notes += $_.Exception.Message }
    $record = [pscustomobject]@{ id=$case.id; category=$case.category; status=$status; question=$case.question; expected_answer=$case.expected_answer; notes=$notes; response=$answer }
    $results.Add($record)
    $record | ConvertTo-Json -Depth 40 -Compress | Add-Content -LiteralPath (Join-Path $output 'responses.jsonl') -Encoding utf8
    Write-Host ("[{0}/{1}] {2} {3} {4}" -f $results.Count, $cases.Count, $case.id, $status, ($notes -join '; '))
}
$timer.Stop()
$counts = @{}
$results | Group-Object status | ForEach-Object { $counts[$_.Name] = $_.Count }
$report = @{ created_at=[datetime]::UtcNow.ToString('o'); api_url=$ApiUrl; seconds=$timer.Elapsed.TotalSeconds; counts=$counts; documents=$documents; results=$results.ToArray() }
$report | ConvertTo-Json -Depth 50 | Set-Content -LiteralPath (Join-Path $output 'results.json') -Encoding utf8
$results | Select-Object id, category, status, question, expected_answer, @{n='actual_answer';e={$_.response.answer}}, @{n='notes';e={$_.notes -join '; '}} |
    Export-Csv -LiteralPath (Join-Path $output 'results.csv') -NoTypeInformation -Encoding utf8
function Escape([string]$value) { [System.Net.WebUtility]::HtmlEncode($value) }
$sections = foreach ($result in $results) {
    $citations = foreach ($citation in $result.response.citations) {
        '<li>' + (Escape $citation.filename) + ': ' + (Escape $citation.quotedExcerpt) + '</li>'
    }
    '<details open><summary>' + (Escape "$($result.id) $($result.status): $($result.question)") + '</summary><h3>Expected</h3><p>' +
        (Escape $result.expected_answer) + '</p><h3>Actual</h3><pre>' + (Escape $result.response.answer) + '</pre><p>' +
        (Escape ($result.notes -join '; ')) + '</p><ul>' + ($citations -join '') + '</ul></details>'
}
$markup = '<!doctype html><html lang="en"><meta charset="utf-8"><title>Reddit crosscheck</title><style>body{font:16px/1.5 system-ui;max-width:1100px;margin:32px auto;padding:20px}details{border-top:1px solid #ccc;padding:16px 0}pre{white-space:pre-wrap;font:inherit}h3{font-size:16px}</style><h1>Reddit crosscheck</h1><p>' +
    (Escape ($counts | ConvertTo-Json -Compress)) + '</p><p>Rule-based screening; inspect period attribution and cited support. REVIEW requires human judgment.</p>' + ($sections -join '') + '</html>'
$markup | Set-Content -LiteralPath (Join-Path $output 'report.html') -Encoding utf8
Write-Host ("Finished in {0:N1}s: {1}" -f $timer.Elapsed.TotalSeconds, ($counts | ConvertTo-Json -Compress))
Write-Host (Join-Path $output 'report.html')
if (@($results | Where-Object { $_.status -ne 'PASS' }).Count) { exit 1 }
