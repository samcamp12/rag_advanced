# Applies EF Core migrations (creates the pgvector extension and base tables).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
& "$PSScriptRoot\load-env.ps1"

Push-Location "$root\backend"
try {
    dotnet tool restore
    dotnet ef database update --project FinancialRag.Infrastructure --startup-project FinancialRag.Api
    if ($LASTEXITCODE -ne 0) { throw "Migration failed. See docs/RUNBOOK.md (database section)." }
}
finally { Pop-Location }
