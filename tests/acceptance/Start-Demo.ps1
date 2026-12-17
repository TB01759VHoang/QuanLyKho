[CmdletBinding()]
param([string]$Database='QuanLyKho_Integration_Demo',[string]$Server='lpc:.\SQLEXPRESS',[int]$Port=51864,[switch]$CopyPassword)
$ErrorActionPreference='Stop'
if($Database -notmatch '^QuanLyKho_Integration_[A-Za-z0-9_]+$'){throw 'This launcher only runs the isolated demo database.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$credentialFile=Join-Path $PSScriptRoot 'out\demo.credential'
if(-not(Test-Path -LiteralPath $credentialFile)){throw 'Run Run-Acceptance.ps1 to prepare demo data and credentials first.'}
$credential=Import-Clixml -LiteralPath $credentialFile
$out=Join-Path $PSScriptRoot 'out'
$url="http://127.0.0.1:$Port"
if(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue){throw "Port $Port is already in use."}
$oldConnection=$env:ConnectionStrings__DefaultConnection
$oldEnvironment=$env:ASPNETCORE_ENVIRONMENT
$proc=$null
try{
 $env:ASPNETCORE_ENVIRONMENT='Development'
 $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\005_DemoAccountNames.sql')
 if($LASTEXITCODE -ne 0){throw 'Demo account rename failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\006_SalesCustomerCreate.sql')
 if($LASTEXITCODE -ne 0){throw 'Sales customer permission migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\007_ProductListPrices.sql')
 if($LASTEXITCODE -ne 0){throw 'Product list price migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\008_WarehousePilot.sql')
 if($LASTEXITCODE -ne 0){throw 'Warehouse pilot migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\009_ProductUnits.sql')
 if($LASTEXITCODE -ne 0){throw 'Product units migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\010_ReceiptQuality.sql')
 if($LASTEXITCODE -ne 0){throw 'Receipt quality migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\011_TransferTransit.sql')
 if($LASTEXITCODE -ne 0){throw 'Transfer transit migration failed.'}
 if($Database -eq 'QuanLyKho_Integration_Demo'){
  & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\Demo_Commercial_Prices.sql')
 if($LASTEXITCODE -ne 0){throw 'Demo prices failed.'}
 }
 $proc=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('bin\Debug\net10.0\QuanLyKho.dll','--urls',$url) -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $out 'demo-web.log') -RedirectStandardError (Join-Path $out 'demo-web.err')
 $ready=$false
 foreach($attempt in 1..30){
  if($proc.HasExited){break}
  try{$null=Invoke-WebRequest "$url/Account/Login" -UseBasicParsing -TimeoutSec 2;$ready=$true;break}catch{Start-Sleep -Milliseconds 250}
 }
 if(-not $ready){throw 'Demo web did not respond.'}
 [pscustomobject]@{ProcessId=$proc.Id;StartedAt=$proc.StartTime.ToUniversalTime().ToString('o');Url=$url;Database=$Database} |
  ConvertTo-Json | Set-Content (Join-Path $out 'demo-process.json') -Encoding utf8
 if($CopyPassword){Set-Clipboard -Value $credential.GetNetworkCredential().Password;Write-Host 'Demo password copied to clipboard.'}
 Write-Host "Demo ready: $url | accounts: admin, manager, operator, operator-b, sales | process: $($proc.Id)"
}catch{
 if($proc -and -not $proc.HasExited){Stop-Process -Id $proc.Id}
 throw
}finally{
 $env:ConnectionStrings__DefaultConnection=$oldConnection
 $env:ASPNETCORE_ENVIRONMENT=$oldEnvironment
}


