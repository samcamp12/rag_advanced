# Runs the live database test (needs a migrated database with pgvector).
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."
& "$PSScriptRoot\load-env.ps1"
$env:RUN_LIVE_TESTS = '1'

Push-Location "$root\backend"
try { dotnet test FinancialRag.slnx --filter "FullyQualifiedName~Live" }
finally { Pop-Location }
