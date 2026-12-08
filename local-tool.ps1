# local-tool.ps1 - Run one of Homey's command-line tools against the LOCAL Aspire database (container "homey-postgres", port 54320).
# The AppHost must be running (or at least its database container). The password is read from the AppHost's user secrets and is
# never printed or put on a command line. Settings in .env (OneHome link, Backup__*, Digest__*) are loaded first.
#
# Usage:
#   .\local-tool.ps1 admin members add --name "Mike" --email you@example.com
#   .\local-tool.ps1 admin members list
#   .\local-tool.ps1 import "C:\path\to\favorites_tracker.xlsx"
#   .\local-tool.ps1 sync --once              # one real, read-only sync from OneHome now
#   .\local-tool.ps1 sync --backup-now        # one encrypted backup now (needs Backup__Enabled/Passphrase/Folder in .env)
#   .\local-tool.ps1 sync --backup-list
#   .\local-tool.ps1 sync --digest-preview
#   .\local-tool.ps1 admin backup decrypt <in.hybk> <out.dump>   (needs HOMEY_BACKUP_PASSPHRASE)

[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory, Position = 0)] [ValidateSet("admin", "import", "sync")] [string] $Tool,
    [Parameter(ValueFromRemainingArguments)] [string[]] $ToolArgs
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

# Load .env quietly (values are never printed).
. (Join-Path $root "local-env.ps1") -NoRun *> $null

$secrets = dotnet user-secrets list --project (Join-Path $root "src/Homey.AppHost") 2>$null
$line = $secrets | Where-Object { $_ -match '^Parameters:homey-db-password\s*=' } | Select-Object -First 1
if (-not $line) { Write-Error "No local database password yet. Run .\local-env.ps1 once (it creates it)."; exit 1 }
$password = ($line -replace '^[^=]*=\s*', '')

$connection = "Host=localhost;Port=54320;Username=postgres;Password=$password;Database=homey"
$env:HOMEY_CONNECTION = $connection
$env:ConnectionStrings__homey = $connection
if (-not $env:Backup__DockerContainer) { $env:Backup__DockerContainer = "homey-postgres" }

$project = switch ($Tool) { "admin" { "src/Homey.Admin" } "import" { "src/Homey.Import.Cli" } "sync" { "src/Homey.Sync" } }
$projectDir = Join-Path $root $project
$dll = Split-Path $project -Leaf

# Build into a separate folder. `dotnet run` would rebuild into the project's own bin folder, and while Homey is running (Aspire)
# its own copy of Sync is open from there, so the build fails with "file is locked by Homey.Sync".
$out = Join-Path $root ".local-tools/$Tool"
dotnet build $projectDir -o $out --nologo -v quiet | Out-Host
if ($LASTEXITCODE -ne 0) { Write-Error "The build failed."; exit $LASTEXITCODE }

# Run from the project folder so relative settings (appsettings.json, the digests folder) are found where Aspire finds them.
Push-Location $projectDir
try {
    dotnet (Join-Path $out "$dll.dll") @ToolArgs
    $code = $LASTEXITCODE
} finally { Pop-Location }
exit $code
