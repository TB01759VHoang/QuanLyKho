[CmdletBinding()]
param([string]$Server='.\SQLEXPRESS',[ValidateSet('Count','Transfer')][string]$Stage='Count')
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$id=[guid]::NewGuid().ToString('N')
$db="QuanLyKho_Integration_Lots_"+$Stage+"Posting_"+$id
$run=Join-Path $PSScriptRoot ('out\upgrade-lots-'+$id)
New-Item -ItemType Directory -Path $run | Out-Null
Write-Output "QA evidence $run"
$runner=Join-Path $root 'tests\QuanLyKho.IntegrationTests\bin\Release\net10.0\QuanLyKho.IntegrationTests.dll'
if(!(Test-Path -LiteralPath $runner)){throw 'Build integration tests first.'}
if(Get-ChildItem Env: | Where-Object {$_.Name -like 'QLK_*_TESTS' -and $_.Value -eq '1'}){throw 'Deselect any suite before running.'}
function Invoke-StageSql([string]$Path){
    $log=Join-Path $run ([IO.Path]::GetFileNameWithoutExtension($Path)+'.log')
    & sqlcmd -S $Server -E -C -I -b -f 65001 -d $db -i $Path *> $log
    if($LASTEXITCODE -ne 0){Get-Content -LiteralPath $log -Tail 12;throw "Failed stage. Inspect $log"}
    "PASS $([IO.Path]::GetFileName($Path))"
}
function Invoke-StageSuite([string]$Suite){
    $log=Join-Path $run ($Suite+'.log')
    $old=$env:ConnectionStrings__DefaultConnection
    try{
        $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$db;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
        [Environment]::SetEnvironmentVariable($Suite,'1')
        & dotnet $runner *> $log
        if($LASTEXITCODE -ne 0){Get-Content -LiteralPath $log -Tail 10;throw "Failed $Suite"}
        Get-Content -LiteralPath $log -Tail 2
    }finally{
        [Environment]::SetEnvironmentVariable($Suite,$null)
        $env:ConnectionStrings__DefaultConnection=$old
    }
}
& (Join-Path $root 'database\Restore-CurrentDatabase.ps1') -Server $Server -Database $db *> (Join-Path $run 'restore.log')
Invoke-StageSql (Join-Path $PSScriptRoot 'sql\lot-foundation-fixture.sql')
$checks=@{12='foundation';13='opening-verification';15='import-posting';16='availability';17='export-draft-schema';18='export-posting';19='customer-return';20='supplier-return'}
$last=if($Stage -eq 'Count'){23}else{25}
foreach($n in 12..$last){
    $file=Get-ChildItem -LiteralPath (Join-Path $root 'database') -Filter ('{0:000}_*.sql' -f $n)
    Invoke-StageSql $file.FullName
    if($Stage -eq 'Count' -and $checks.ContainsKey($n)){Invoke-StageSql (Join-Path $PSScriptRoot ("sql\lot-"+$checks[$n]+"-tests.sql"))}
}
if($Stage -eq 'Count'){
    Invoke-StageSuite 'QLK_LOT_COUNT_POST_SQL_TESTS'
}else{
    Invoke-StageSuite 'QLK_LOT_TRANSFER_POST_SQL_TESTS'
    $receive='QuanLyKho_Integration_Lots_ReceivePosting_'+$id
    $backup=(Join-Path $run 'posted.bak').Replace("'","''")
    $query=@"
SET NOCOUNT ON;
IF DB_ID(N'$receive') IS NOT NULL THROW 53101,'Target exists',1;
BACKUP DATABASE [$db] TO DISK=N'$backup' WITH COPY_ONLY,CHECKSUM;
RESTORE VERIFYONLY FROM DISK=N'$backup' WITH CHECKSUM;
DECLARE @restore nvarchar(max)=N'RESTORE DATABASE [$receive] FROM DISK=N''$backup'' WITH CHECKSUM,RECOVERY';
SELECT @restore+=N', MOVE N'''+REPLACE(name,'''','''''')+N''' TO N'''+
 REPLACE(CONVERT(nvarchar(4000),SERVERPROPERTY(CASE WHEN type=1 THEN 'InstanceDefaultLogPath' ELSE 'InstanceDefaultDataPath' END)),'''','''''')+
 N'$receive' + N'_'+CONVERT(nvarchar(12),file_id)+CASE WHEN type=1 THEN N'.ldf' WHEN file_id=1 THEN N'.mdf' ELSE N'.ndf' END+N''''
FROM sys.master_files WHERE database_id=DB_ID(N'$db');
EXEC sys.sp_executesql @restore;
"@
    & sqlcmd -S $Server -E -C -b -d master -Q $query *> (Join-Path $run 'receive-restore.log')
    if($LASTEXITCODE -ne 0){throw 'Receiver copy failed.'}
    $db=$receive
    Invoke-StageSql (Join-Path $root 'database\026_LotTransferReceiveDrafts.sql')
    Invoke-StageSql (Join-Path $root 'database\027_LotTransferReceivePosting.sql')
    Invoke-StageSuite 'QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS'
    Invoke-StageSql (Join-Path $PSScriptRoot 'sql\lot-adapter-transaction-guards.sql')
}
& sqlcmd -S $Server -E -C -b -d $db -Q "SET NOCOUNT ON; DBCC CHECKDB WITH NO_INFOMSGS; IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53102,'Unexpected active tracking',1; IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THROW 53103,'Tracking guard',1; SELECT DB_NAME() AS Passed;"
if($LASTEXITCODE -ne 0){throw 'Final pilot guard verification failed.'}
