<#
.SYNOPSIS
  Drops and recreates the local development database, applies every migration and the dev seed, and sets the
  demo credentials using the API's own hasher: admin@serendib.example / Admin123! (Admin), ruwan@serendib.example / PIN 2468
  (Technician), chaminda@serendib.example / PIN 2468 (Supervisor).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts/reset-dev-db.ps1
  powershell -ExecutionPolicy Bypass -File scripts/reset-dev-db.ps1 -Psql "C:\Program Files\PostgreSQL\16\bin\psql.exe"

.NOTES
  Destroys all data in the target database. Stop the API first or its connections are terminated (DROP ... WITH (FORCE), PostgreSQL 13+).
  -Database defaults to ASSETLOGGER_DB when it is set, otherwise assetlogger, so each person resets only their own database.
  PGCLIENTENCODING=UTF8 is forced: on Windows psql otherwise reads the UTF-8 seed as WIN1252 and stores "·" as "Â·".
#>
[CmdletBinding()]
param(
    [string]$Database = $(if ($env:ASSETLOGGER_DB) { $env:ASSETLOGGER_DB } else { "assetlogger" }),
    [string]$DbHost = "localhost",
    [int]$Port = 5432,
    [string]$User = "postgres",
    [string]$Password = "postgres",
    [string]$Psql = "",
    [string]$AdminPassword = "Admin123!",
    [string]$TechnicianPin = "2468"
)
$ErrorActionPreference = "Stop"
# Checked here rather than with [ValidatePattern]: PowerShell does not validate default values, and this one can come
# from the environment. The name is interpolated into DROP/CREATE DATABASE.
if ($Database -notmatch "^[a-z_][a-z0-9_]*$") { throw "Invalid database name '$Database'." }
$root = Split-Path -Parent $PSScriptRoot
$migrations = Get-ChildItem (Join-Path $root "db\migrations\*.sql") | Sort-Object Name
# Two files with one version would be recorded once and the second skipped for ever: refuse that before
# touching the database, as db/migrate.sh does.
$dups = $migrations | Group-Object { $_.BaseName.Split("_")[0] } | Where-Object Count -gt 1
if ($dups) { throw "More than one migration with version $(($dups | ForEach-Object Name) -join ', ') in db\migrations; renumber the newer file." }

if (-not $Psql) {
    $cmd = Get-Command psql -ErrorAction SilentlyContinue
    if ($cmd) { $Psql = $cmd.Source }
    else {
        $Psql = Get-ChildItem "C:\Program Files\PostgreSQL\*\bin\psql.exe" -ErrorAction SilentlyContinue |
            Sort-Object { [int]$_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
    }
    if (-not $Psql) { throw "psql not found. Put it on PATH or pass -Psql <path to psql.exe>." }
}

$env:PGPASSWORD = $Password
$env:PGCLIENTENCODING = "UTF8"

function Invoke-Psql([string]$Db, [string[]]$PsqlArgs) {
    & $Psql -h $DbHost -p $Port -U $User -d $Db -v ON_ERROR_STOP=1 -q @PsqlArgs
    if ($LASTEXITCODE -ne 0) { throw "psql failed (exit $LASTEXITCODE): $($PsqlArgs -join ' ')" }
}

Write-Host "==> psql: $Psql"
Write-Host "==> Recreating database '$Database' on ${DbHost}:$Port"
Invoke-Psql "postgres" @("-c", "DROP DATABASE IF EXISTS $Database WITH (FORCE);")
Invoke-Psql "postgres" @("-c", "CREATE DATABASE $Database ENCODING 'UTF8' TEMPLATE template0;")

# Migrations: same rules as deploy/docker-compose.yml's migrate job. The runner owns the bookkeeping: each file not yet in
# schema_migration is applied together with the INSERT of its version in ONE transaction (--single-transaction), so a
# failed migration rolls back and leaves no record. Files must not contain their own BEGIN/COMMIT.
Invoke-Psql $Database @("-c", "CREATE TABLE IF NOT EXISTS schema_migration(version varchar(20) PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());")
foreach ($m in $migrations) {
    $version = $m.BaseName.Split("_")[0]   # prefix before the first "_", as the compose job's `cut -d_ -f1`
    $applied = & $Psql -h $DbHost -p $Port -U $User -d $Database -tAc "SELECT 1 FROM schema_migration WHERE version = '$version';"
    if ($LASTEXITCODE -ne 0) { throw "psql failed reading schema_migration" }
    if ("$applied".Trim() -eq "1") { Write-Host "==> Migration $($m.Name): skip (already recorded)"; continue }
    if (Select-String -Path $m.FullName -Pattern '^\s*(BEGIN|COMMIT|ROLLBACK|START\s+TRANSACTION)\s*;' -Quiet) {
        throw "Refusing $($m.Name): it has its own transaction control; the runner provides the transaction."
    }
    Write-Host "==> Migration $($m.Name)"
    Invoke-Psql $Database @("--single-transaction", "-f", $m.FullName, "-c", "INSERT INTO schema_migration(version) VALUES ('$version');")
}

Write-Host "==> Seed db\seed_dev.sql"
Invoke-Psql $Database @("-f", (Join-Path $root "db\seed_dev.sql"))

Write-Host "==> Hashing dev credentials with the API's hasher"
$api = Join-Path $root "src\AssetLogger.Api"
& dotnet build $api -v q -nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for $api" }
function Get-Hash([string]$Secret) {
    $h = (& dotnet run --no-build --no-launch-profile --project $api -- hash $Secret | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0 -or $h -notmatch '^PBKDF2\$') { throw "hash command failed: $h" }
    return $h.Trim()
}
$adminHash = Get-Hash $AdminPassword
$pinHash = Get-Hash $TechnicianPin
# PBKDF2$<iterations>$<base64>$<base64> contains no single quotes, so it is safe as a SQL literal.
Invoke-Psql $Database @("-c", "UPDATE app_user SET password_hash = '$adminHash' WHERE email = 'admin@serendib.example';")
Invoke-Psql $Database @("-c", "UPDATE app_user SET pin_hash = '$pinHash' WHERE email IN ('ruwan@serendib.example', 'chaminda@serendib.example');")

Write-Host "==> Check"
Invoke-Psql $Database @("-A", "-t", "-c", 'SELECT ''asset 41 name bytes (hex): '' || encode(convert_to(name, ''UTF8''), ''hex'') FROM asset WHERE id = ''019930a0-0000-7000-8000-000000000041'';')
Invoke-Psql $Database @("-A", "-t", "-c", 'SELECT email || '': '' || CASE WHEN password_hash LIKE ''PBKDF2$%'' THEN ''password '' ELSE '''' END || CASE WHEN pin_hash LIKE ''PBKDF2$%'' THEN ''pin'' ELSE '''' END FROM app_user WHERE email IN (''admin@serendib.example'', ''ruwan@serendib.example'', ''chaminda@serendib.example'') ORDER BY email;')
Write-Host "==> Done. Sign in as admin@serendib.example / $AdminPassword, ruwan@serendib.example / PIN $TechnicianPin (technician) or chaminda@serendib.example / PIN $TechnicianPin (supervisor)."
