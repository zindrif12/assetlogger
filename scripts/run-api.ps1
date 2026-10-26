<#
.SYNOPSIS
  Runs the API in Development against your own database and port, so several people can work on one machine side by side.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts/run-api.ps1                                     # assetlogger on :8080
  powershell -ExecutionPolicy Bypass -File scripts/run-api.ps1 -Database assetlogger_be -Port 8081

.NOTES
  Defaults come from ASSETLOGGER_DB and ASSETLOGGER_API_PORT when they are set, otherwise assetlogger and 8080.
  Overrides three Development settings through environment variables: the connection string, PublicBaseUrl (photo upload
  URLs from the local blob store point at it, so it must be this API's own address) and the local blob root (one per database).
  The launch profile's http://localhost:8080 is overridden with --urls, which takes precedence over it.
#>
[CmdletBinding()]
param(
    [string]$Database = $(if ($env:ASSETLOGGER_DB) { $env:ASSETLOGGER_DB } else { "assetlogger" }),
    [int]$Port = $(if ($env:ASSETLOGGER_API_PORT) { [int]$env:ASSETLOGGER_API_PORT } else { 8080 }),
    [string]$DbHost = "localhost",
    [int]$DbPort = 5432,
    [string]$User = "postgres",
    [string]$Password = "postgres",
    [switch]$ServeClient,   # serve clients/app/dist as the web root so /t/{token} works on the API port (the gate needs it)
    [switch]$NoBuild
)
$ErrorActionPreference = "Stop"
if ($Database -notmatch "^[a-z_][a-z0-9_]*$") { throw "Invalid database name '$Database'." }
$root = Split-Path -Parent $PSScriptRoot

$env:ConnectionStrings__Postgres = "Host=$DbHost;Port=$DbPort;Database=$Database;Username=$User;Password=$Password"
$env:PublicBaseUrl = "http://localhost:$Port"
$env:LocalStore__Root = Join-Path ([IO.Path]::GetTempPath()) "assetlogger-blobs-$Database"
if ($ServeClient) {
    $dist = Join-Path $root "clients\app\dist"
    if (-not (Test-Path (Join-Path $dist "index.html"))) { throw "No client build at $dist. Run: cd clients/app; npm run build" }
    $env:ASPNETCORE_WEBROOT = $dist
}

Write-Host "==> API on http://localhost:$Port, database $Database, blobs $env:LocalStore__Root"
$runArgs = @("run", "--project", (Join-Path $root "src\AssetLogger.Api"))
if ($NoBuild) { $runArgs += "--no-build" }
& dotnet @runArgs -- --urls "http://localhost:$Port"
exit $LASTEXITCODE
