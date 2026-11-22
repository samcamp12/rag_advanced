# Uses isolated temporary PostgreSQL schemas; never drains the application's ingestion queue.
param([switch]$OpenAI)
$ErrorActionPreference = 'Stop'
$previousLiveTests = $env:RUN_LIVE_TESTS
$previousOpenAiTests = $env:RUN_OPENAI_TESTS
try {
    & "$PSScriptRoot\load-env.ps1"
    $env:RUN_LIVE_TESTS = '1'
    if ($OpenAI) {
        if (-not $env:OpenAI__ApiKey) { throw 'Set OpenAI__ApiKey before requesting billed OpenAI verification.' }
        $env:RUN_OPENAI_TESTS = '1'
    }
    else { $env:RUN_OPENAI_TESTS = '' }
    Push-Location "$PSScriptRoot\..\backend"
    try {
        dotnet test FinancialRag.Tests --configuration Release --filter 'FullyQualifiedName~M2LiveTests' -m:1 -p:UseSharedCompilation=false
        if ($LASTEXITCODE -ne 0) { throw 'M2 verification failed.' }
    }
    finally { Pop-Location }
}
finally {
    $env:RUN_LIVE_TESTS = $previousLiveTests
    $env:RUN_OPENAI_TESTS = $previousOpenAiTests
}
