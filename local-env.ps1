# local-env.ps1 - Load .env into the current PowerShell session, then start the Aspire AppHost.
# Modeled on podslacker-app/load-env.ps1. Variable values are never printed.
#
# Usage:
#   .\local-env.ps1                  # load .env and start the AppHost
#   .\local-env.ps1 -EnvFile my.env  # use a different env file
#   .\local-env.ps1 -NoRun           # only set the variables (dot-source to keep them: . .\local-env.ps1 -NoRun)

param(
    [string] $EnvFile = ".env",
    [switch] $NoRun
)

$envPath = Join-Path $PSScriptRoot $EnvFile

if (-not (Test-Path $envPath)) {
    Write-Error "Env file not found: $envPath. Copy .env.example to .env and fill it in."
    exit 1
}

$loaded = 0
foreach ($line in Get-Content $envPath) {
    if ($line -match '^\s*$' -or $line -match '^\s*#') { continue }

    if ($line -match '^\s*([^=]+?)\s*=\s*(.*?)\s*$') {
        $name  = $Matches[1]
        $value = $Matches[2].Trim('"').Trim("'")

        if ([string]::IsNullOrWhiteSpace($value) -or $value -match '^<.*>$') {
            Write-Warning "Skipping $name - empty or still a placeholder."
            continue
        }

        Set-Item -Path "env:$name" -Value $value
        Write-Host "  Set $name" -ForegroundColor Green
        $loaded++
    }
}

Write-Host ""
Write-Host "$loaded variable(s) loaded from $EnvFile." -ForegroundColor Cyan

if ($NoRun) {
    Write-Host "Skipping AppHost launch." -ForegroundColor Yellow
    return
}

Write-Host ""
Write-Host "Starting Homey AppHost..." -ForegroundColor Cyan
dotnet run --project (Join-Path $PSScriptRoot "src/Homey.AppHost")
