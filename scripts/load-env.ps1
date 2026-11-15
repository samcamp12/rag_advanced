# Loads KEY=VALUE lines from the repo-root .env into this process's environment.
param([string]$Root = (Resolve-Path "$PSScriptRoot\.."))

$envFile = Join-Path $Root '.env'
if (-not (Test-Path $envFile)) {
    Write-Warning ".env not found. Copy .env.example to .env and edit it."
    return
}

Get-Content $envFile | ForEach-Object {
    $line = $_.Trim()
    if ($line -and -not $line.StartsWith('#')) {
        $name, $value = $line -split '=', 2
        if ($value -ne $null -and $value -ne '') {
            [Environment]::SetEnvironmentVariable($name.Trim(), $value.Trim(), 'Process')
        }
    }
}
