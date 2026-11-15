# Starts the API and the Vite dev server. Ctrl+C stops both.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
& "$PSScriptRoot\load-env.ps1"

if (-not $env:ConnectionStrings__Postgres) {
    throw "ConnectionStrings__Postgres is not set. Copy .env.example to .env and edit it."
}

$api = Start-Process dotnet -ArgumentList 'run', '--project', "$root\backend\FinancialRag.Api", '--launch-profile', 'http' -PassThru -NoNewWindow
$worker = Start-Process dotnet -ArgumentList 'run', '--project', "$root\backend\FinancialRag.Worker" -PassThru -NoNewWindow
try {
    Push-Location "$root\frontend"
    if (-not (Test-Path node_modules)) { npm install }
    npm run dev
}
finally {
    Pop-Location
    foreach ($p in $api, $worker) { if (-not $p.HasExited) { Stop-Process -Id $p.Id } }
}
