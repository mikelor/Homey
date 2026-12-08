<#
.SYNOPSIS
    Guided deploy of Homey to Fly.io: one app (api + web + sync) plus a Postgres database.

.DESCRIPTION
    Three guided sections, each asks before it does anything:
      1  Create the app, a small data volume and the Postgres database (first time only; these cost a little each month)
      2  Set secrets from your git-ignored .env file (values are never printed)
      3  Deploy, then check the site answers

    Modeled on the Tripperist and PodSlacker scripts. Run it from the repository root in PowerShell 7.
    Use -DryRun first: it prints every command and calls nothing on Fly, so you can read the whole plan.

.EXAMPLE
    .\fly-deploy.ps1 -DryRun
    .\fly-deploy.ps1
    .\fly-deploy.ps1 -AppName my-homey -DbName my-homey-db
#>
[CmdletBinding()]
param(
    [string] $AppName = "homey",
    [string] $DbName  = "homey-db",
    [string] $Region  = "lax",
    [string] $Org     = "",
    [string] $EnvFile = ".env",
    [switch] $DryRun,
    [switch] $NoCache
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$flyToml = Join-Path $root "fly.toml"

# Secrets that may be copied from .env to Fly. The database connection is NOT here: `fly postgres attach` sets it.
$allowedSecrets = @(
    "OneHome__MagicLink",
    "Authentication__Google__ClientId", "Authentication__Google__ClientSecret",
    "Digest__Smtp__User", "Digest__Smtp__From", "Digest__Smtp__To", "Digest__Smtp__Password",
    "Digest__Channels__0", "Digest__Channels__1",
    "Backup__Passphrase", "Backup__Graph__ClientId"
)

function Write-Section([string] $text) { Write-Host ""; Write-Host "=== $text ===" -ForegroundColor Cyan }

function Confirm-Step([string] $question) {
    if ($DryRun) { Write-Host "  $question  (dry run: answering yes)" -ForegroundColor DarkYellow; return $true }
    return (Read-Host "$question [y/N]") -match '^(y|yes)$'
}

function Assert-Success([string] $what) {
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE). Stopping so nothing is left half done." }
}

# Prints each command before running it. In a dry run it only prints.
function Invoke-Fly {
    param([Parameter(ValueFromRemainingArguments = $true)] [string[]] $FlyArgs)
    Write-Host "> fly $($FlyArgs -join ' ')" -ForegroundColor DarkGray
    if ($DryRun) { return }
    & fly @FlyArgs
    Assert-Success "fly $($FlyArgs[0])"
}

# Reads NAME=value lines. Skips comments, blanks, empty values and <placeholders>. Never prints a value.
function Read-DotEnv([string] $path) {
    $result = [ordered]@{}
    if (-not (Test-Path $path)) { return $result }
    foreach ($line in Get-Content $path) {
        if ($line -match '^\s*#' -or $line -match '^\s*$') { continue }
        if ($line -match '^\s*([^=\s]+)\s*=\s*(.*?)\s*$') {
            $name = $Matches[1]; $value = $Matches[2].Trim('"').Trim("'")
            if ([string]::IsNullOrWhiteSpace($value) -or $value -match '^<.*>$') { continue }
            $result[$name] = $value
        }
    }
    return $result
}

function New-RandomSecret { [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(36)).Replace('+', '-').Replace('/', '_') }

function Show-DeployTarget {
    Write-Host ""
    Write-Host "Deploy target" -ForegroundColor Yellow
    Write-Host "  App:    $AppName   Region: $Region   Config: $flyToml"
    Invoke-Fly status --app $AppName
}

# ---------------------------------------------------------------- preflight
Write-Host "Homey deploy to Fly.io" -ForegroundColor Green
if ($DryRun) { Write-Host "DRY RUN: commands are printed, nothing is sent to Fly." -ForegroundColor Yellow }

if (-not (Test-Path $flyToml)) { throw "fly.toml not found next to this script ($flyToml)." }
if (-not $DryRun) {
    if (-not (Get-Command fly -ErrorAction SilentlyContinue)) { throw "The Fly CLI (fly) is not installed or not on PATH." }
    Write-Host "Signed in to Fly as:" -ForegroundColor Yellow
    & fly auth whoami; Assert-Success "fly auth whoami"
    & fly orgs list; Assert-Success "fly orgs list"
    if (-not (Confirm-Step "Is that the Fly account and organization you want Homey in?")) { Write-Host "Stopped. Run 'fly auth login' to switch accounts."; return }
}

$dirty = (& git -C $root status --porcelain 2>$null) | Where-Object { $_ -notmatch 'Backgrounder' }
if ($dirty) {
    Write-Host "There are uncommitted changes. What you deploy will not match any commit:" -ForegroundColor Yellow
    $dirty | Select-Object -First 8 | ForEach-Object { Write-Host "  $_" }
    if (-not (Confirm-Step "Deploy anyway?")) { return }
}
$sha = (& git -C $root rev-parse --short HEAD 2>$null)
Write-Host "Building commit: $sha"

# ---------------------------------------------------------------- 1 create
Write-Section "1  Create the app, volume and database (first time only)"
Write-Host "This creates billable resources on Fly: one small machine, a 1 GB volume and a one-node Postgres cluster. See fly.io/pricing."
if (Confirm-Step "Create them now?") {
    $create = @("apps", "create", $AppName)
    if ($Org) { $create += @("--org", $Org) }
    Invoke-Fly @create
    Invoke-Fly volumes create homey_data --region $Region --size 1 --app $AppName --yes
    Invoke-Fly postgres create --name $DbName --region $Region --initial-cluster-size 1 --vm-size shared-cpu-1x --volume-size 1
    Invoke-Fly postgres attach $DbName --app $AppName --yes
    Write-Host "Attached. Fly set DATABASE_URL as a secret on the app; Homey reads it directly." -ForegroundColor Green
} else {
    Write-Host "Skipped."
}

# ---------------------------------------------------------------- 2 secrets
Write-Section "2  Secrets from $EnvFile (values are never printed)"
if (Confirm-Step "Set the secrets now?") {
    $env = Read-DotEnv (Join-Path $root $EnvFile)
    $secrets = [ordered]@{}
    foreach ($name in $allowedSecrets) { if ($env.Contains($name)) { $secrets[$name] = $env[$name] } }

    # The key the web app uses to talk to the internal Api. Generated once, written only to Fly, never shown or saved.
    $haveKey = $false
    if (-not $DryRun) {
        try { $haveKey = [bool]((& fly secrets list --app $AppName --json | ConvertFrom-Json) | Where-Object { $_.Name -eq "Api__ServiceKey" }) } catch { $haveKey = $false }
    }
    if (-not $haveKey) { $secrets["Api__ServiceKey"] = New-RandomSecret; Write-Host "  Api__ServiceKey: generated (kept only on Fly)" }
    else { Write-Host "  Api__ServiceKey: already set, left as it is" }

    $missing = @($allowedSecrets | Where-Object { -not $env.Contains($_) })
    if ($missing.Count -gt 0) {
        Write-Host "  Not in ${EnvFile}, so not set: $($missing -join ', ')" -ForegroundColor Yellow
        if ($missing -contains "Authentication__Google__ClientId" -or $missing -contains "Authentication__Google__ClientSecret") {
            Write-Host "  Without Google sign-in the site stays closed to everyone (see docs/google-sign-in.md)." -ForegroundColor Yellow
        }
    }

    Write-Host "  Setting: $($secrets.Keys -join ', ')"
    if (-not $DryRun) {
        ($secrets.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join "`n" | & fly secrets import --stage --app $AppName
        Assert-Success "fly secrets import"
    } else {
        Write-Host "> fly secrets import --stage --app $AppName   (values read from stdin, never shown)" -ForegroundColor DarkGray
    }
} else {
    Write-Host "Skipped."
}

# ---------------------------------------------------------------- 3 deploy
Write-Section "3  Deploy"
Show-DeployTarget
if (Confirm-Step "Deploy now?") {
    $deploy = @("deploy", "--config", $flyToml, "--app", $AppName, "--ha=false", "--remote-only")
    if ($NoCache) { $deploy += "--no-cache" }
    Invoke-Fly @deploy

    Write-Host ""
    $url = "https://$AppName.fly.dev"
    if ($DryRun) {
        Write-Host "(dry run) would now check $url/health/ready until it answers." -ForegroundColor DarkYellow
    } else {
        $ok = $false
        foreach ($try in 1..12) {
            try { if ((Invoke-WebRequest "$url/health/ready" -UseBasicParsing -TimeoutSec 10).StatusCode -eq 200) { $ok = $true; break } } catch { }
            Start-Sleep -Seconds 5
        }
        if ($ok) { Write-Host "Homey answers at $url (web and api are up)." -ForegroundColor Green }
        else { Write-Host "The site did not report ready in a minute. Check: fly logs --app $AppName" -ForegroundColor Red }
    }

    Write-Host ""
    Write-Host "Next steps (only you can do these)" -ForegroundColor Yellow
    Write-Host "  1. In Google Cloud Console, add this redirect URI to the OAuth client:  $url/signin-google"
    Write-Host "  2. Add who may sign in:   fly ssh console --app $AppName -C `"dotnet /app/admin/Homey.Admin.dll members add Mike you@example.com`""
    Write-Host "  3. First time only, load your tracker (copy it to the volume first with: fly ssh sftp shell --app $AppName):"
    Write-Host "       fly ssh console --app $AppName -C `"dotnet /app/import/Homey.Import.Cli.dll /data/favorites_tracker.xlsx --dry-run`""
    Write-Host "Useful: fly status --app $AppName | fly logs --app $AppName | fly ssh console --app $AppName"
} else {
    Write-Host "Skipped."
}
