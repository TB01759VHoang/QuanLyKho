[CmdletBinding()]
param([string]$Server='DESKTOP-SSBCL5L\SQLEXPRESS',
      [string]$SourceDatabase='QuanLyKho_Integration_DepartmentRequests_20261207_Run01',
      [string]$Database=('QuanLyKho_Integration_CountShortage_20261209_'+[guid]::NewGuid().ToString('N').Substring(0,8)))
$ErrorActionPreference='Stop'
if($SourceDatabase -notmatch '^QuanLyKho_Integration_[A-Za-z0-9_]+$' -or $Database -notmatch '^QuanLyKho_Integration_CountShortage_[A-Za-z0-9_]+$' -or $Database -eq $SourceDatabase){throw 'Separate QA source and new count-shortage target required.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$run=Join-Path $PSScriptRoot ('out\count-shortage-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $run | Out-Null
$backup=Join-Path $run 'source-copy.bak'
$backupSql=$backup.Replace("'","''")
$query=@"
SET NOCOUNT ON;
IF DB_ID(N'$Database') IS NOT NULL THROW 52970,'Target must not exist.',1;
IF DB_ID(N'$SourceDatabase') IS NULL THROW 52970,'QA source does not exist.',1;
BACKUP DATABASE [$SourceDatabase] TO DISK=N'$backupSql' WITH COPY_ONLY,INIT,CHECKSUM,STATS=25;
RESTORE VERIFYONLY FROM DISK=N'$backupSql' WITH CHECKSUM;
DECLARE @restore nvarchar(max)=N'RESTORE DATABASE [$Database] FROM DISK=N''$backupSql'' WITH CHECKSUM,RECOVERY';
SELECT @restore+=N', MOVE N'''+REPLACE(name,'''','''''')+N''' TO N'''+
 REPLACE(CONVERT(nvarchar(4000),SERVERPROPERTY(CASE WHEN type=1 THEN 'InstanceDefaultLogPath' ELSE 'InstanceDefaultDataPath' END)),'''','''''')+
 N'$Database' + N'_'+CONVERT(nvarchar(12),file_id)+CASE WHEN type=1 THEN N'.ldf' WHEN file_id=1 THEN N'.mdf' ELSE N'.ndf' END+N''''
FROM sys.master_files WHERE database_id=DB_ID(N'$SourceDatabase');
EXEC sys.sp_executesql @restore;
"@
& sqlcmd -S $Server -E -C -b -I -f 65001 -Q $query *> (Join-Path $run 'clone.log')
if($LASTEXITCODE -ne 0){Get-Content (Join-Path $run 'clone.log') -Tail 10;throw 'Fresh QA clone failed.'}
foreach($pass in 1..2){
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\029_CountShortageWorkflow.sql') *> (Join-Path $run "migration-$pass.log")
 if($LASTEXITCODE -ne 0){Get-Content (Join-Path $run "migration-$pass.log") -Tail 12;throw 'Migration failed.'}
}
& sqlcmd -S $Server -E -C -b -I -d $Database -Q "IF DB_NAME()<>'$Database' THROW 52970,'Target mismatch',1;
IF EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name=N'QLK.CountShortageTarget')
    EXEC sys.sp_updateextendedproperty @name=N'QLK.CountShortageTarget',@value=N'$Database';
ELSE EXEC sys.sp_addextendedproperty @name=N'QLK.CountShortageTarget',@value=N'$Database';
DBCC CHECKDB WITH NO_INFOMSGS;" *> (Join-Path $run 'verify.log')
if($LASTEXITCODE -ne 0){throw 'Count QA verification failed.'}
[ordered]@{Server=$Server;SourceDatabase=$SourceDatabase;Database=$Database;RunDirectory=$run;Backup=$backup;ConnectionString="Server=$Server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $run 'qa.json') -Encoding utf8
Write-Output "QA prepared: $Database"
Write-Output "Evidence: $run"
