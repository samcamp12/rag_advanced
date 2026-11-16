# Uploads every EDGAR-named Markdown file under a folder to a running API, one request per file.
# Ticker, form type, filing date and period are detected from the file name and cover page; files whose metadata
# conflicts are stored as "needs_review" and wait for confirmation on the Documents page.
#   .\scripts\import-folder.ps1 -Path C:\Users\me\Downloads\documents
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$ApiUrl = 'http://localhost:5110',
    # Only needed when a folder holds one company whose filings do not print a ticker.
    [string]$Ticker
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http

$files = Get-ChildItem -LiteralPath $Path -Recurse -File | Where-Object { $_.Extension -in '.md', '.markdown' } | Sort-Object Name
if (-not $files) { throw "No .md files found under $Path." }

$client = [System.Net.Http.HttpClient]::new()
$summary = @{}
try {
    foreach ($file in $files) {
        $form = [System.Net.Http.MultipartFormDataContent]::new()
        $bytes = [System.Net.Http.ByteArrayContent]::new([System.IO.File]::ReadAllBytes($file.FullName))
        $bytes.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('text/markdown')
        $form.Add($bytes, 'file', $file.Name)
        if ($Ticker) { $form.Add([System.Net.Http.StringContent]::new($Ticker), 'ticker') }

        $response = $client.PostAsync("$ApiUrl/api/documents", $form).GetAwaiter().GetResult()
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json

        $outcome = if (-not $response.IsSuccessStatusCode) { 'rejected' }
                   elseif ($body.duplicate) { 'duplicate' }
                   elseif ($body.needsReview) { 'needs review' }
                   else { 'queued' }
        $summary[$outcome] = 1 + [int]$summary[$outcome]
        Write-Host ("{0,-13} {1}" -f $outcome, $file.Name)
        foreach ($issue in $body.issues) {
            if ($issue.severity -ne 'info') { Write-Host ("              - {0}" -f $issue.message) }
        }
        if (-not $response.IsSuccessStatusCode) { Write-Host ("              - {0}" -f ($body.errors | ConvertTo-Json -Compress)) }
    }
}
finally { $client.Dispose() }

Write-Host ''
($summary.GetEnumerator() | ForEach-Object { '{0}: {1}' -f $_.Key, $_.Value }) -join ', ' | Write-Host
if ($summary['needs review']) { Write-Host 'Open the Documents page and use Review to confirm the flagged files.' }
