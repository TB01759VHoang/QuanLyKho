[CmdletBinding()]
param(
    [string]$Server = '.\SQLEXPRESS',
    [string]$Database,
    [string]$SnapshotDirectory = (Join-Path $PSScriptRoot 'snapshots\current')
)
$ErrorActionPreference = 'Stop'
if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) { throw 'Install sqlcmd before restoring the database.' }
$snapshotPath = (Resolve-Path -LiteralPath $SnapshotDirectory).Path
$manifest = Get-Content -LiteralPath (Join-Path $snapshotPath 'manifest.json') -Raw | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($Database)) { $Database = $manifest.databaseName }
if ($Database -notmatch '^[A-Za-z][A-Za-z0-9_]{0,127}$') { throw 'Use a database name containing only letters, numbers and underscores.' }
if ([IO.Path]::GetFileName($manifest.backupFile) -cne $manifest.backupFile) { throw 'Manifest backupFile must be a file name.' }
$backup = (Resolve-Path -LiteralPath (Join-Path $snapshotPath $manifest.backupFile)).Path
if ((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash -cne $manifest.sha256) { throw 'Backup SHA-256 does not match manifest.json.' }
function SqlLiteral([string]$value) { return "N'" + $value.Replace("'", "''") + "'" }
function Invoke-SnapshotSql([string]$Query) {
    $lines = & sqlcmd -S $Server -E -C -b -I -f 65001 -h -1 -W -w 65535 -Q ("SET NOCOUNT ON; " + $Query) 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("SQL operation failed: " + ($lines -join [Environment]::NewLine)) }
    return ($lines -join [Environment]::NewLine).Trim()
}
$major = [int](Invoke-SnapshotSql "SELECT CONVERT(int,SERVERPROPERTY('ProductMajorVersion'));")
if ($major -lt $manifest.sqlServerMajorVersion) { throw "This backup requires SQL Server $($manifest.sqlServerMajorVersion).x or newer (SQL Server 2025+)." }
$target = '[' + $Database + ']'
$exists = [int](Invoke-SnapshotSql ("SELECT CASE WHEN DB_ID(" + (SqlLiteral $Database) + ") IS NULL THEN 0 ELSE 1 END;"))
if ($exists -ne 0) { throw "Database $Database already exists. This script never overwrites a database; choose another -Database name." }
if (-not $manifest.files -or @($manifest.files).Count -eq 0) { throw 'Manifest logical file list is missing.' }
$dataPath = Invoke-SnapshotSql "SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath'));"
$logPath = Invoke-SnapshotSql "SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultLogPath'));"
if ([string]::IsNullOrWhiteSpace($dataPath) -or [string]::IsNullOrWhiteSpace($logPath)) { throw 'SQL Server default data/log paths are unavailable.' }
$moves = @()
foreach ($file in $manifest.files) {
    if ($file.fileType -notin @('D','L') -or [int]$file.fileId -le 0) { throw 'Unsupported logical file in snapshot manifest.' }
    $folder = if ($file.fileType -eq 'L') { $logPath } else { $dataPath }
    $separator = if ($folder.Contains([string][char]92)) { [string][char]92 } else { '/' }
    $extension = if ($file.fileType -eq 'L') { '.ldf' } elseif ([int]$file.fileId -eq 1) { '.mdf' } else { '.ndf' }
    $physical = $folder.TrimEnd([char[]]@(92,47)) + $separator + $Database + '_' + $file.fileId + $extension
    $moves += 'MOVE ' + (SqlLiteral $file.logicalName) + ' TO ' + (SqlLiteral $physical)
}
$device = SqlLiteral $backup
Write-Output (Invoke-SnapshotSql "RESTORE VERIFYONLY FROM DISK=$device WITH CHECKSUM;")
$restore = "IF DB_ID(" + (SqlLiteral $Database) + ") IS NOT NULL THROW 52950,'Target database already exists; restore aborted.',1; " +
    "RESTORE DATABASE $target FROM DISK=$device WITH " + ($moves -join ', ') + ', RECOVERY, CHECKSUM, STATS=10;'
Write-Output (Invoke-SnapshotSql $restore)
Write-Output (Invoke-SnapshotSql "DBCC CHECKDB ($target) WITH NO_INFOMSGS;")
Write-Output "RESTORE COMPLETE: $Database on $Server; SHA-256, backup checksum and CHECKDB passed."
