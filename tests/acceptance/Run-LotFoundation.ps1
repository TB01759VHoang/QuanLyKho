[CmdletBinding()]
param([Parameter(Mandatory)][string]$Database,[string]$Server='lpc:.\SQLEXPRESS')
$ErrorActionPreference='Stop'
if($Database -notmatch '^QuanLyKho_Integration_Lots_[A-Za-z0-9_]+$'){
    throw 'Only a dedicated QuanLyKho_Integration_Lots_* database is allowed.'
}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out=Join-Path $PSScriptRoot ('out\lots-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
# Fail before any write if Windows authentication cannot connect or the DB is absent.
& sqlcmd -S $Server -E -C -b -d $Database -Q 'SET NOCOUNT ON;SELECT DB_NAME() AS TestDatabase;' 2>&1 |
    Tee-Object (Join-Path $out 'preflight.log')
if($LASTEXITCODE -ne 0){throw "SQL preflight failed. No migration applied. See $out"}
foreach($pass in 1..2){
    & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\012_LotFoundation.sql') 2>&1 |
        Tee-Object (Join-Path $out "migration-$pass.log")
    if($LASTEXITCODE -ne 0){throw "Migration pass $pass failed. Inspect the database before retrying."}
}
& sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $PSScriptRoot 'sql\lot-foundation-tests.sql') 2>&1 |
    Tee-Object (Join-Path $out 'foundation-db-tests.log')
if($LASTEXITCODE -ne 0){throw "Foundation SQL tests failed. See $out"}
Write-Output "Foundation SQL tests passed. Evidence: $out"
