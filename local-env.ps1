# local-env.ps1 - Load .env into the current PowerShell session, then start the Aspire AppHost.
# Modeled on podslacker-app/load-env.ps1. Variable values are never printed.
#
# Usage:
#   .\local-env.ps1                  # load .env and start the AppHost
#   .\local-env.ps1 -EnvFile my.env  # use a different env file
#   .\local-env.ps1 -NoRun           # only set the variables (dot-source to keep them: . .\local-env.ps1 -NoRun)
#
# Sharing with your partner (Microsoft dev tunnel). Homey must already be running; these two never start it and never read .env:
#   .\local-env.ps1 -Tunnel                       # open a public https link to the web page (stops by itself after 4 hours)
#   .\local-env.ps1 -Tunnel -TunnelHours 2        # ...stops by itself after 2 hours (1 to 72)
#   .\local-env.ps1 -Tunnel -TunnelLoginRequired  # visitors must sign in to Microsoft or GitHub first (and be allowed; see docs)
#   .\local-env.ps1 -StopTunnel                   # close the link now
# One time only: install the tool (winget install Microsoft.devtunnel) and sign in (devtunnel user login).

param(
    [string] $EnvFile = ".env",
    [switch] $NoRun,
    [switch] $Tunnel,
    [switch] $StopTunnel,
    [ValidateRange(1, 72)] [int] $TunnelHours = 4,
    [switch] $TunnelLoginRequired,
    [int] $TunnelPort = 5201
)

# ---- Dev tunnel: expose the web page so a partner can open it on her own laptop -----------------------------------------------
# Only the web port is tunnelled (not the database, not the Api). The link is switched on by -Tunnel and off by -StopTunnel (or by
# itself after -TunnelHours). What is running is remembered in .local-tools/devtunnel.json (git-ignored) so a later call can close it.
if ($Tunnel -or $StopTunnel) {
    $toolsDir = Join-Path $PSScriptRoot ".local-tools"
    $stateFile = Join-Path $toolsDir "devtunnel.json"

    function Get-TunnelState {
        if (-not (Test-Path $stateFile)) { return $null }
        try { $state = Get-Content $stateFile -Raw | ConvertFrom-Json } catch { Remove-Item $stateFile -Force -ErrorAction SilentlyContinue; return $null }
        $running = Get-Process -Id $state.pid -ErrorAction SilentlyContinue
        if ($running -and $running.ProcessName -like "devtunnel*") { return $state }
        Remove-Item $stateFile -Force -ErrorAction SilentlyContinue
        return $null
    }

    # Closes only what this script opened: the tunnel process and its timer, both recorded in the state file. Nothing else is ever touched,
    # not even another devtunnel for the same port. The timer is checked to be ours (its command line names the tunnel it closes) before it is stopped,
    # in case Windows has given its number to another program since.
    function Stop-Tunnel {
        $state = Get-TunnelState
        if (-not $state) { Remove-Item $stateFile -Force -ErrorAction SilentlyContinue; return $false }
        if ($state.watcherPid) {
            $watcher = Get-CimInstance Win32_Process -Filter "ProcessId = $($state.watcherPid)" -ErrorAction SilentlyContinue
            if ($watcher -and $watcher.CommandLine -match "Stop-Process -Id $($state.pid)\b") { Stop-Process -Id $state.watcherPid -Force -ErrorAction SilentlyContinue }
        }
        Stop-Process -Id $state.pid -Force -ErrorAction SilentlyContinue
        Remove-Item $stateFile -Force -ErrorAction SilentlyContinue
        return $true
    }

    if ($StopTunnel) {
        if (Stop-Tunnel) { Write-Host "Dev tunnel closed. The link no longer works." -ForegroundColor Green }
        else { Write-Host "No dev tunnel from this script is running." -ForegroundColor Yellow }
        return
    }

    $devtunnel = Get-Command devtunnel -ErrorAction SilentlyContinue
    if (-not $devtunnel) {
        Write-Error "The devtunnel tool is not installed. Run: winget install Microsoft.devtunnel   (then open a new terminal)"
        exit 1
    }

    $existing = Get-TunnelState
    if ($existing) {
        # Who may open the link is part of what was asked for: if that has changed, the open tunnel is closed and a new one opened with the new setting,
        # never left as it was.
        if ([bool]$existing.loginRequired -eq [bool]$TunnelLoginRequired) {
            Write-Host "A dev tunnel is already open (until about $($existing.expiresAt)):" -ForegroundColor Yellow
            Write-Host "  $($existing.url)" -ForegroundColor Cyan
            Write-Host "Close it with: .\local-env.ps1 -StopTunnel"
            return
        }
        Write-Host "The open tunnel has different access settings than you asked for, so it is being closed and opened again." -ForegroundColor Yellow
        Stop-Tunnel | Out-Null
    }

    $who = (& $devtunnel.Source user show 2>&1 | Out-String)
    if ($who -match 'Not logged in|Login required') {
        Write-Error "You are not signed in to dev tunnels. Run this once: devtunnel user login   (then run .\local-env.ps1 -Tunnel again)"
        exit 1
    }

    try { Invoke-WebRequest -Uri "http://localhost:$TunnelPort/health" -TimeoutSec 3 -UseBasicParsing | Out-Null }
    catch { Write-Warning "Homey does not answer on http://localhost:$TunnelPort yet. The link will open, but show an error until you start Homey (.\local-env.ps1)." }

    New-Item -ItemType Directory -Force -Path $toolsDir | Out-Null
    $outLog = Join-Path $toolsDir "devtunnel.out.log"
    $errLog = Join-Path $toolsDir "devtunnel.err.log"
    Remove-Item $outLog, $errLog -Force -ErrorAction SilentlyContinue

    $tunnelArgs = @("host", "-p", "$TunnelPort", "-e", "${TunnelHours}h", "-d", "Homey-temporary")
    if (-not $TunnelLoginRequired) { $tunnelArgs += "--allow-anonymous" }
    $process = Start-Process -FilePath $devtunnel.Source -ArgumentList $tunnelArgs -PassThru -WindowStyle Hidden -RedirectStandardOutput $outLog -RedirectStandardError $errLog

    # The address is printed a moment after it starts.
    $url = $null
    for ($i = 0; $i -lt 40 -and -not $url; $i++) {
        Start-Sleep -Milliseconds 750
        if ($process.HasExited) { break }
        $text = if (Test-Path $outLog) { Get-Content $outLog -Raw -ErrorAction SilentlyContinue } else { "" }
        if ($text -match '(?s)Connect via browser:\s*(https://[A-Za-z0-9.\-]+\.devtunnels\.ms[^\s,]*)') { $url = $Matches[1].TrimEnd('/') }
    }
    if (-not $url) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        Write-Error ("The dev tunnel did not start. " + ((Get-Content $errLog, $outLog -Raw -ErrorAction SilentlyContinue) -join " ").Trim())
        exit 1
    }

    # A second, hidden process closes the tunnel when the time is up, so it is never left open by mistake.
    $shell = (Get-Process -Id $PID).Path
    $watcher = Start-Process -FilePath $shell -WindowStyle Hidden -PassThru -ArgumentList @("-NoProfile", "-Command", "Start-Sleep -Seconds $($TunnelHours * 3600); Stop-Process -Id $($process.Id) -Force -ErrorAction SilentlyContinue")
    $expires = (Get-Date).AddHours($TunnelHours).ToString("yyyy-MM-dd HH:mm")
    [pscustomobject]@{ pid = $process.Id; watcherPid = $watcher.Id; url = $url; expiresAt = $expires; loginRequired = [bool]$TunnelLoginRequired } | ConvertTo-Json | Set-Content $stateFile

    Write-Host ""
    Write-Host "Dev tunnel is open. Send this link to your partner:" -ForegroundColor Green
    Write-Host "  $url" -ForegroundColor Cyan
    Write-Host ""
    if ($TunnelLoginRequired) {
        Write-Host "Visitors must sign in to Microsoft or GitHub first, and you must allow them (devtunnel access create)." -ForegroundColor Yellow
    } else {
        Write-Host "Anyone who has the link can open Homey and pick a person to sign in as (there is no password) until you close it." -ForegroundColor Yellow
    }
    Write-Host "It closes by itself at about $expires. Close it sooner with: .\local-env.ps1 -StopTunnel"
    return
}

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

# The local database keeps its data between runs, so its password must stay the same. It lives in the AppHost's user secrets
# (never in a file in the repository) and is created once. It is handed to the AppHost as an environment variable, because the
# AppHost does not read user secrets by itself. The value is never printed. If it is lost, the existing database cannot be opened:
# restore from a backup (docs/local-aspire.md).
$appHost = Join-Path $PSScriptRoot "src/Homey.AppHost"
$secretLine = (dotnet user-secrets list --project $appHost 2>$null) | Where-Object { $_ -match '^Parameters:homey-db-password\s*=' } | Select-Object -First 1
if ($secretLine) {
    $dbPassword = ($secretLine -replace '^[^=]*=\s*', '')
} else {
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $dbPassword = ([Convert]::ToBase64String($bytes)).TrimEnd('=').Replace('+','x').Replace('/','y')
    dotnet user-secrets set "Parameters:homey-db-password" $dbPassword --project $appHost | Out-Null
    Write-Host "Created the local database password in user secrets (Parameters:homey-db-password)." -ForegroundColor Green
}
Set-Item -Path "env:Parameters__homey-db-password" -Value $dbPassword

if ($NoRun) {
    Write-Host "Skipping AppHost launch." -ForegroundColor Yellow
    return
}

Write-Host ""
Write-Host "Starting Homey AppHost..." -ForegroundColor Cyan
dotnet run --project (Join-Path $PSScriptRoot "src/Homey.AppHost")
