[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^QuanLyKho_Integration_Lots_[A-Za-z0-9_]+$')][string]$Database,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$SqlDataDirectory='C:\Program Files\Microsoft SQL Server\MSSQL17.SQLEXPRESS\MSSQL\DATA',
    [string]$SqlBackupDirectory='C:\Program Files\Microsoft SQL Server\MSSQL17.SQLEXPRESS\MSSQL\Backup'
)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$source='QuanLyKho_Integration_Demo'
$recovery=$Database+'_Restore'
if($recovery.Length -gt 128){throw 'Database name is too long.'}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$out=(Resolve-Path -LiteralPath $OutputDirectory).Path
$scriptPath=Join-Path $out 'lot-foundation-rehearsal.sql'
if(Test-Path -LiteralPath $scriptPath){throw 'Choose a fresh output directory. Existing rehearsal is preserved.'}
function SqlLiteral([string]$value){return $value.Replace("'","''")}
$demoBackup=SqlLiteral (Join-Path $SqlBackupDirectory ($Database+'-source.bak'))
$openingBackup=SqlLiteral (Join-Path $SqlBackupDirectory ($Database+'-before-lots.bak'))
$data=SqlLiteral (Join-Path $SqlDataDirectory ($Database+'.mdf'))
$log=SqlLiteral (Join-Path $SqlDataDirectory ($Database+'_log.ldf'))
$recoveryData=SqlLiteral (Join-Path $SqlDataDirectory ($recovery+'.mdf'))
$recoveryLog=SqlLiteral (Join-Path $SqlDataDirectory ($recovery+'_log.ldf'))
$result=Join-Path $out 'lot-foundation-ssms.log'
$parts=[System.Collections.Generic.List[string]]::new()
$parts.Add(@"
:on error exit
:out "$result"
USE master;
GO
SET NOCOUNT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('tempdb..#PreMigrationStock') IS NOT NULL
    OR OBJECT_ID('tempdb..#PreMigrationHolds') IS NOT NULL OR OBJECT_ID('tempdb..#PreMigrationTransit') IS NOT NULL
    OR OBJECT_ID('tempdb..#PostingBefore') IS NOT NULL OR OBJECT_ID('tempdb..#LotConstraintErrors') IS NOT NULL
    OR OBJECT_ID('tempdb..#StockBefore') IS NOT NULL OR OBJECT_ID('tempdb..#HoldsBefore') IS NOT NULL
    OR OBJECT_ID('tempdb..#TransitBefore') IS NOT NULL OR OBJECT_ID('tempdb..#VerifyStockBefore') IS NOT NULL
    OR OBJECT_ID('tempdb..#VerifyHoldsBefore') IS NOT NULL OR OBJECT_ID('tempdb..#VerifyTransitBefore') IS NOT NULL
    THROW 52950,'Use a fresh query connection: prior transaction or rehearsal temp tables remain. No backup submitted.',1;
IF DB_ID(N'$Database') IS NOT NULL OR DB_ID(N'$recovery') IS NOT NULL
    THROW 52940,'Rehearsal database already exists. No database is replaced.',1;
IF DB_ID(N'$source') IS NULL THROW 52941,'Demo source does not exist.',1;
IF (SELECT COUNT(*) FROM sys.master_files WHERE database_id=DB_ID(N'$source'))<>2
    OR NOT EXISTS(SELECT 1 FROM sys.master_files WHERE database_id=DB_ID(N'$source') AND name=N'$source' AND type=0)
    OR NOT EXISTS(SELECT 1 FROM sys.master_files WHERE database_id=DB_ID(N'$source') AND name=N'${source}_log' AND type=1)
    THROW 52942,'Unexpected source file layout; inspect before restoring.',1;
BACKUP DATABASE [$source] TO DISK=N'$demoBackup' WITH COPY_ONLY,CHECKSUM,NOFORMAT,NOINIT;
RESTORE VERIFYONLY FROM DISK=N'$demoBackup' WITH CHECKSUM;
RESTORE DATABASE [$Database] FROM DISK=N'$demoBackup'
    WITH MOVE N'$source' TO N'$data',MOVE N'${source}_log' TO N'$log',CHECKSUM,RECOVERY;
GO
USE [$Database];
GO
IF OBJECT_ID('dbo.TransferLineProgress','V') IS NULL THROW 52943,'Demo source must already be at migration 011.',1;
PRINT 'PASS LOT-REHEARSAL-01 source copied through verified backup; original demo not migrated';
GO
"@)
$parts.Add((Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'sql\lot-foundation-fixture.sql')))
$parts.Add(@"
GO
SELECT * INTO #PreMigrationStock FROM dbo.Stock;
SELECT * INTO #PreMigrationHolds FROM dbo.SalesReservations;
SELECT * INTO #PreMigrationTransit FROM dbo.TransferLineProgress;
SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument')) AS Definition INTO #PostingBefore;
BACKUP DATABASE [$Database] TO DISK=N'$openingBackup' WITH COPY_ONLY,CHECKSUM,NOFORMAT,NOINIT;
RESTORE VERIFYONLY FROM DISK=N'$openingBackup' WITH CHECKSUM;
GO
"@)
foreach($pass in 1..2){
    $parts.Add("PRINT 'Starting lot migration pass $pass';`r`nGO")
    $parts.Add((Get-Content -Raw -LiteralPath (Join-Path $root 'database\012_LotFoundation.sql')))
}
$parts.Add((Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'sql\lot-foundation-tests.sql')))
foreach($pass in 1..2){
    $parts.Add("`r`nGO`r`nPRINT 'Starting opening verification migration pass $pass';`r`nGO")
    $parts.Add((Get-Content -Raw -LiteralPath (Join-Path $root 'database\013_LotOpeningVerification.sql')))
}
$parts.Add((Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'sql\lot-opening-verification-tests.sql')))
$parts.Add(@"
GO
IF EXISTS(SELECT * FROM dbo.Stock EXCEPT SELECT * FROM #PreMigrationStock)
    OR EXISTS(SELECT * FROM #PreMigrationStock EXCEPT SELECT * FROM dbo.Stock)
    OR EXISTS(SELECT * FROM dbo.SalesReservations EXCEPT SELECT * FROM #PreMigrationHolds)
    OR EXISTS(SELECT * FROM #PreMigrationHolds EXCEPT SELECT * FROM dbo.SalesReservations)
    OR EXISTS(SELECT * FROM dbo.TransferLineProgress EXCEPT SELECT * FROM #PreMigrationTransit)
    OR EXISTS(SELECT * FROM #PreMigrationTransit EXCEPT SELECT * FROM dbo.TransferLineProgress)
    THROW 52944,'Migration changed preexisting physical stock, holds or transit.',1;
IF OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'))<>(SELECT Definition FROM #PostingBefore)
    THROW 52945,'Foundation unexpectedly changed posting procedure.',1;
PRINT 'PASS LOT-REHEARSAL-02 both migrations preserve existing stock, holds, transit and posting code';
CREATE TABLE #LotConstraintErrors([Table] nvarchar(512),[Constraint] nvarchar(512),[Where] nvarchar(max));
INSERT #LotConstraintErrors EXEC(N'DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS, NO_INFOMSGS;');
IF EXISTS(SELECT 1 FROM #LotConstraintErrors) THROW 52948,'Migrated database has constraint violations.',1;
GO
USE master;
GO
RESTORE DATABASE [$recovery] FROM DISK=N'$openingBackup'
    WITH MOVE N'$source' TO N'$recoveryData',MOVE N'${source}_log' TO N'$recoveryLog',CHECKSUM,RECOVERY;
GO
USE [$recovery];
GO
IF OBJECT_ID('dbo.ProductLotSettings','U') IS NOT NULL THROW 52946,'Recovery retained post-backup lot schema.',1;
IF EXISTS(SELECT * FROM dbo.Stock EXCEPT SELECT * FROM [$Database].dbo.Stock)
    OR EXISTS(SELECT * FROM [$Database].dbo.Stock EXCEPT SELECT * FROM dbo.Stock)
    OR EXISTS(SELECT * FROM dbo.SalesReservations EXCEPT SELECT * FROM [$Database].dbo.SalesReservations)
    OR EXISTS(SELECT * FROM [$Database].dbo.SalesReservations EXCEPT SELECT * FROM dbo.SalesReservations)
    OR EXISTS(SELECT * FROM dbo.TransferLineProgress EXCEPT SELECT * FROM [$Database].dbo.TransferLineProgress)
    OR EXISTS(SELECT * FROM [$Database].dbo.TransferLineProgress EXCEPT SELECT * FROM dbo.TransferLineProgress)
    THROW 52947,'Restored physical stock, holds or transit differ.',1;
INSERT #LotConstraintErrors EXEC(N'DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS, NO_INFOMSGS;');
IF EXISTS(SELECT 1 FROM #LotConstraintErrors) THROW 52949,'Restored database has constraint violations.',1;
PRINT 'PASS LOT-REHEARSAL-03 pre-migration backup restored to separate database and reconciled';
PRINT 'LOT-FOUNDATION-REHEARSAL-COMPLETE';
SELECT DB_NAME() AS RecoveryDatabase,N'$Database' AS MigratedDatabase,SYSUTCDATETIME() AS CompletedUtc;
GO
:out stdout
"@)
[IO.File]::WriteAllText($scriptPath,($parts -join "`r`n"),[Text.UTF8Encoding]::new($true))
$files=@('database\012_LotFoundation.sql','database\013_LotOpeningVerification.sql','tests\acceptance\sql\lot-foundation-fixture.sql','tests\acceptance\sql\lot-foundation-tests.sql','tests\acceptance\sql\lot-opening-verification-tests.sql')
[pscustomobject]@{Database=$Database;RecoveryDatabase=$recovery;SourceDatabase=$source;Script=$scriptPath;Log=$result;
    ScriptSHA256=(Get-FileHash -LiteralPath $scriptPath -Algorithm SHA256).Hash;
    BuiltAtUtc=[DateTime]::UtcNow.ToString('o');Inputs=@($files|ForEach-Object{
        $p=Join-Path $root $_;[pscustomobject]@{Path=$_;SHA256=(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash}})}|
    ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $out 'manifest.json') -Encoding utf8
Write-Output "Run with Windows SQL access: & '$PSScriptRoot\Invoke-LotRehearsal.ps1' -EvidenceDirectory '$out'"
Write-Output "Alternative: open $scriptPath in SSMS with Query > SQLCMD Mode enabled."
Write-Output "Evidence is written to: $result"
