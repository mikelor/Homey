# Re-checks the saved OneHome session token (no new exchange) and logs the result to spike/raw/session-checks.log.
# Run it a few times over the next day or two. Delete spike/raw/session.txt when the spike is done.
Set-Location (Split-Path $PSScriptRoot)
dotnet run --project spike/OneHomeProbe --no-build -- 8
