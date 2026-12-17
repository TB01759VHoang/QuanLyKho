
param([Parameter(Mandatory)][string]$Database,[string]$Server='lpc:.\SQLEXPRESS')
$ErrorActionPreference='Stop'
$db=$Database
$server=$Server
if($db -notmatch '^QuanLyKho_Integration_[A-Za-z0-9_]+$'){throw 'Isolated database required.'}
$tag=[guid]::NewGuid().ToString('N').Substring(0,12)
sqlcmd -S $server -E -C -b -I -f 65001 -d $db -v "Tag=$tag" -i (Join-Path $PSScriptRoot 'sql\race-prepare.sql')
if($LASTEXITCODE -ne 0){throw 'Preparation failed.'}
$time=(Get-Date).AddSeconds(4).ToString('HH:mm:ss')
$template=Get-Content -Raw (Join-Path $PSScriptRoot 'sql\race-worker.sql')
$jobs=foreach($index in 1..2){
    $file=Join-Path (Get-Location) "work\race-worker-$index.sql"
    $content=$template.Replace('$(Tag)',$tag).Replace('$(Index)',[string]$index).Replace('$(StartTime)',$time)
    Set-Content -LiteralPath $file -Value $content -Encoding utf8
    Start-Job -ArgumentList $server,$db,$file -ScriptBlock {
        param($server,$db,$file)
        sqlcmd -S $server -E -C -b -I -d $db -i $file
        if($LASTEXITCODE -ne 0){throw "Concurrent worker failed: $LASTEXITCODE"}
    }
}
$results=$jobs|Receive-Job -Wait -AutoRemoveJob
$results
if (($results|Where-Object {$_ -eq 'POSTED'}).Count -ne 1 -or
    ($results|Where-Object {$_ -eq 'INSUFFICIENT'}).Count -ne 1){throw 'Unexpected concurrent outcomes.'}
$query=@'
SET NOCOUNT ON;
DECLARE @Product int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='RACE-$(Tag)');
IF (SELECT SUM(Quantity) FROM dbo.Stock WHERE ProductId=@Product)<>2 THROW 52504,'Concurrent closing stock is not 2.',1;
IF (SELECT COUNT(*) FROM dbo.StockPostings p JOIN dbo.ExportReceipts e ON e.ExportId=p.ExportId WHERE e.ExportCode LIKE 'RE-$(Tag)-%')<>1
 THROW 52505,'Concurrent exports posted more than once.',1;
IF EXISTS (
 SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) AS Quantity FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId
 EXCEPT SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock
) OR EXISTS (
 SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock
 EXCEPT SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId
) THROW 52506,'Ledger and balances differ.',1;
PRINT 'OUT-03 two independent SQL sessions passed; one success, one rejection, stock=2';
PRINT 'LEDGER-01 global stock and ledger reconciliation passed';
'@
sqlcmd -S $server -E -C -b -I -d $db -v "Tag=$tag" -Q $query
if($LASTEXITCODE -ne 0){throw 'Concurrency verification failed.'}


