<#
.SYNOPSIS
    Turns a Homey backup file back into a working scratch database on your PC, and checks it.

.DESCRIPTION
    Use it to prove a backup works (do this once before you rely on backups, then now and then), or to recover.
    Nothing here touches production: it opens the encrypted backup, starts a throwaway PostgreSQL in Docker, loads the dump into it,
    and prints how many rows each key table has so you can compare with the live app.

    Needs: Docker running, and the backup passphrase in the HOMEY_BACKUP_PASSPHRASE environment variable (or you are asked for it).
    The passphrase is never put on a command line, and the plain dump is deleted when the script ends.

.EXAMPLE
    .\restore-prod-copy.ps1 -BackupFile "$env:USERPROFILE\OneDrive\Apps\Homey\homey-20261209-150000.hybk"
    .\restore-prod-copy.ps1 -BackupFile .\homey-20261209-150000.hybk -Port 54340 -Remove
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $BackupFile,
    [int]    $Port          = 54340,
    [string] $ContainerName = "homey-restore",
    [string] $Database      = "homey_restore",
    [switch] $Remove
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$plainDump = Join-Path ([IO.Path]::GetTempPath()) ("homey-restore-" + [guid]::NewGuid().ToString("N") + ".dump")

function Stop-WithMessage([string] $message) { Write-Host $message -ForegroundColor Red; exit 1 }

if (-not (Test-Path $BackupFile)) { Stop-WithMessage "Backup file not found: $BackupFile" }
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Stop-WithMessage "Docker is not installed or not on PATH." }
& docker info *> $null
if ($LASTEXITCODE -ne 0) { Stop-WithMessage "Docker is not running. Start Docker Desktop and try again." }
if ((& docker ps -a --format '{{.Names}}') -contains $ContainerName) {
    Stop-WithMessage "A container called '$ContainerName' already exists. Remove it with: docker rm -f $ContainerName (or choose another -ContainerName)."
}

# The passphrase: from the environment, or asked for without echoing. Only the child process ever sees it.
$passphrase = $env:HOMEY_BACKUP_PASSPHRASE
if ([string]::IsNullOrEmpty($passphrase)) {
    $secure = Read-Host "Backup passphrase" -AsSecureString
    $passphrase = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
}

try {
    Write-Host "1. Opening the backup ..." -ForegroundColor Cyan
    $env:HOMEY_BACKUP_PASSPHRASE = $passphrase
    & dotnet run --project (Join-Path $root "src/Homey.Admin") --no-launch-profile -- backup decrypt $BackupFile $plainDump
    if ($LASTEXITCODE -ne 0) { Stop-WithMessage "The backup could not be opened (wrong passphrase, or the file is damaged). Nothing was restored." }

    Write-Host "2. Starting a scratch PostgreSQL on port $Port ..." -ForegroundColor Cyan
    & docker run -d --name $ContainerName -e POSTGRES_PASSWORD=restore-only -p "${Port}:5432" postgres:18 | Out-Null
    if ($LASTEXITCODE -ne 0) { Stop-WithMessage "Could not start the scratch database." }
    $ready = $false
    foreach ($try in 1..40) { & docker exec $ContainerName pg_isready -U postgres *> $null; if ($LASTEXITCODE -eq 0) { $ready = $true; break }; Start-Sleep 1 }
    if (-not $ready) { Stop-WithMessage "The scratch database did not start in time." }
    & docker exec $ContainerName psql -U postgres -c "create database $Database" | Out-Null

    Write-Host "3. Loading the dump ..." -ForegroundColor Cyan
    & docker cp $plainDump "${ContainerName}:/tmp/restore.dump"
    & docker exec $ContainerName pg_restore --no-owner --no-privileges --exit-on-error --username postgres --dbname $Database /tmp/restore.dump
    if ($LASTEXITCODE -ne 0) { Stop-WithMessage "The dump did not load cleanly. The scratch database is left at '$ContainerName' for inspection." }

    Write-Host "4. What came back:" -ForegroundColor Cyan
    $tables = "property", "household_property", "assessment", "rating", "hoa_fee", "source_listing", "listing_snapshot", "change_event", "stage_history", "sync_run", "digest_run", "backup_run", "member"
    foreach ($t in $tables) {
        $count = (& docker exec $ContainerName psql -U postgres -d $Database -t -A -c "select count(*) from $t").Trim()
        "{0,-20} {1,8}" -f $t, $count
    }
    $latest = (& docker exec $ContainerName psql -U postgres -d $Database -t -A -c "select coalesce(max(started_at)::text, 'none') from sync_run").Trim()
    Write-Host "Most recent sync in this copy: $latest"

    Write-Host ""
    Write-Host "Restored. This is a scratch copy on your PC; production was not touched." -ForegroundColor Green
    Write-Host "To use it locally:   `$env:HOMEY_CONNECTION = 'Host=localhost;Port=$Port;Database=$Database;Username=postgres;Password=restore-only'"
    Write-Host "To throw it away:    docker rm -f $ContainerName"
    if ($Remove) { & docker rm -f $ContainerName | Out-Null; Write-Host "(removed, as asked)" }
}
finally {
    Remove-Item $plainDump -Force -ErrorAction SilentlyContinue      # the plain dump holds real data: never leave it behind
    Remove-Item Env:HOMEY_BACKUP_PASSPHRASE -ErrorAction SilentlyContinue
    $passphrase = $null
}
