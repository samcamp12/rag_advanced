# Starts the API and the Vite dev server. Ctrl+C stops both.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
& "$PSScriptRoot\load-env.ps1"

if (-not $env:ConnectionStrings__Postgres) {
    throw "ConnectionStrings__Postgres is not set. Copy .env.example to .env and edit it."
}

$nodeVersion = [version]((node --version) -replace '^v', '')
if ($nodeVersion -lt [version]'20.19') {
    throw "Node.js $nodeVersion is too old; Vite 8 needs 20.19+ or 22. Run 'nvm use 22.20.0' (or install Node 22) and retry."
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
