# Offline CI checks: no database or API key required.
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."

Push-Location "$root\backend"
try {
    dotnet build FinancialRag.slnx -warnaserror
    if ($LASTEXITCODE -ne 0) { throw "Backend build failed" }
    dotnet test FinancialRag.slnx --no-build
    if ($LASTEXITCODE -ne 0) { throw "Backend tests failed" }
}
finally { Pop-Location }

Push-Location "$root\frontend"
try {
    npm ci
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
    npm run lint
    if ($LASTEXITCODE -ne 0) { throw "Frontend lint failed" }
    npm test
    if ($LASTEXITCODE -ne 0) { throw "Frontend tests failed" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "Frontend build failed" }
}
finally { Pop-Location }
