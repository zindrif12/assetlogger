<#
.SYNOPSIS
  Runs the whole gate from CLAUDE.md against your own database and port: dotnet build (0 warnings) -> dotnet test ->
  npm run build -> reset the database -> start the API -> scripts/smoke.py -> stop the API. Exits 0 only if every step passed.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts/gate.ps1                                         # assetlogger on :8080
  powershell -ExecutionPolicy Bypass -File scripts/gate.ps1 -Database assetlogger_lead -Port 8084

.NOTES
  Destroys all data in the target database (it runs reset-dev-db.ps1). Defaults come from ASSETLOGGER_DB and
  ASSETLOGGER_API_PORT when they are set, otherwise assetlogger and 8080. Refuses to start if the port is already taken.
  The API's output goes to %TEMP%\assetlogger-gate-<database>.log.
#>
[CmdletBinding()]
param(
    [string]$Database = $(if ($env:ASSETLOGGER_DB) { $env:ASSETLOGGER_DB } else { "assetlogger" }),
    [int]$Port = $(if ($env:ASSETLOGGER_API_PORT) { [int]$env:ASSETLOGGER_API_PORT } else { 8080 }),
    [string]$DbHost = "localhost",
    [int]$DbPort = 5432,
    [string]$User = "postgres",
    [string]$Password = "postgres",
    [string]$Psql = ""
)
$ErrorActionPreference = "Stop"
if ($Database -notmatch "^[a-z_][a-z0-9_]*$") { throw "Invalid database name '$Database'." }
$root = Split-Path -Parent $PSScriptRoot
$base = "http://localhost:$Port"

function Invoke-Step([string]$Name, [scriptblock]$Body) {
    Write-Host "`n==> $Name"
    & $Body
    if ($LASTEXITCODE -ne 0) { throw "$Name failed (exit $LASTEXITCODE)" }
}

if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    throw "Port $Port is already in use. Stop whatever is listening there, or use your own port (TEAM.md)."
}

$api = $null
Push-Location $root
try {
    Invoke-Step "dotnet build (warnings are errors)" { dotnet build AssetLogger.sln -nologo --no-incremental -warnaserror }
    Invoke-Step "dotnet test" { dotnet test tests/AssetLogger.Domain.Tests --no-build -nologo }
    Push-Location clients/app
    try {
        if (-not (Test-Path node_modules)) { Invoke-Step "npm ci" { npm ci --no-audit --no-fund } }
        Invoke-Step "npm run build" { npm run build }
    }
    finally { Pop-Location }

    $reset = @{ Database = $Database; DbHost = $DbHost; Port = $DbPort; User = $User; Password = $Password }
    if ($Psql) { $reset.Psql = $Psql }
    Invoke-Step "reset database $Database" { & (Join-Path $PSScriptRoot "reset-dev-db.ps1") @reset }

    Write-Host "`n==> start API on $base"
    $log = Join-Path ([IO.Path]::GetTempPath()) "assetlogger-gate-$Database.log"
    $apiArgs = "-NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $PSScriptRoot 'run-api.ps1')`" -Database $Database -Port $Port " +
               "-DbHost $DbHost -DbPort $DbPort -User $User -Password `"$Password`" -ServeClient -NoBuild"
    $api = Start-Process (Get-Process -Id $PID).Path -ArgumentList $apiArgs -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $deadline = (Get-Date).AddSeconds(60)
    $ready = $false
    while (-not $ready -and (Get-Date) -lt $deadline) {
        if ($api.HasExited) { throw "The API exited during start-up; see $log and $log.err" }
        Start-Sleep -Seconds 1
        try { $ready = (Invoke-WebRequest "$base/readyz" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { }
    }
    if (-not $ready) { throw "The API did not answer $base/readyz within 60 s; see $log" }

    Invoke-Step "smoke" { python (Join-Path $PSScriptRoot "smoke.py") --base $base }
}
finally {
    # run-api.ps1 starts dotnet run, which starts the API: stop the whole process tree.
    if ($api -and -not $api.HasExited) { & taskkill /T /F /PID $api.Id | Out-Null }
    Pop-Location
}
Write-Host "`n==> GATE GREEN: build, test, client build, reset $Database, smoke on $base"
