[CmdletBinding()]
param([string]$Server='.\SQLEXPRESS',[switch]$WithLots)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$id=[guid]::NewGuid().ToString('N')
$database=if($WithLots){'QuanLyKho_Integration_Lots_Upgrade_'+$id}else{'QuanLyKho_Integration_Upgrade_'+$id}
$run=Join-Path $PSScriptRoot ('out\upgrade-'+$id)
New-Item -ItemType Directory -Path $run | Out-Null
& (Join-Path $root 'database\Restore-CurrentDatabase.ps1') -Server $Server -Database $database *> (Join-Path $run 'restore.log')
if($WithLots){
    foreach($n in 12..27){
        $file=Get-ChildItem -LiteralPath (Join-Path $root 'database') -Filter ('{0:000}_*.sql' -f $n) -File
        if(@($file).Count -ne 1){throw "Missing or duplicate migration $n"}
        $log=Join-Path $run ($file.BaseName+'.log')
        & sqlcmd -S $Server -E -C -b -I -f 65001 -d $database -i $file.FullName *> $log
        if($LASTEXITCODE -ne 0){Get-Content -LiteralPath $log -Tail 10 | Write-Warning;throw "Failed lot schema $n"}
    }
}
$files=foreach($n in 29..59) {
    $file=Get-ChildItem -LiteralPath (Join-Path $root 'database') -Filter ('{0:000}_*.sql' -f $n) -File
    if(@($file).Count -ne 1){throw "Missing or duplicate migration $n"}
    $file
}
foreach($pass in 1..2) {
    foreach($file in $files) {
        $log=Join-Path $run ("migration-$pass-"+$file.BaseName+'.log')
        & sqlcmd -S $Server -E -C -b -I -f 65001 -d $database -i $file.FullName *> $log
        if($LASTEXITCODE -ne 0){Get-Content -LiteralPath $log -Tail 10 | Write-Warning; throw "Migration failed on new copy. See $log"}
    }
}
& sqlcmd -S $Server -E -C -b -I -d $database -Q "IF DB_NAME() <> '$database' THROW 53001, 'Unexpected QA target',1; EXEC sys.sp_addextendedproperty @name=N'QLK.UpgradeRun',@value=N'$id'; DBCC CHECKDB WITH NO_INFOMSGS;" *> (Join-Path $run 'check.log')
if($LASTEXITCODE -ne 0){throw "Verification failed. See $run"}
$result=[ordered]@{Server=$Server;Database=$database;RunId=$id;Directory=$run;ConnectionString="Server=$Server;Database=$database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"}
$result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'qa.json') -Encoding utf8
[pscustomobject]$result
