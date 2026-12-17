[CmdletBinding()]
param([string]$Server='lpc:.\SQLEXPRESS')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$db='QuanLyKho_Integration_Demo'
$exists=sqlcmd -S $Server -E -C -b -h -1 -W -d master -Q "SET NOCOUNT ON;SELECT COUNT(*) FROM sys.databases WHERE name='$db';"
if($LASTEXITCODE -ne 0){throw 'Cannot inspect server.'}
if(($exists -join '').Trim() -eq '0'){
 $file=Join-Path ([System.IO.Path]::GetTempPath()) ('qlk-demo-'+[guid]::NewGuid().ToString('N')+'.sql')
 (Get-Content -Raw (Join-Path $PSScriptRoot 'WarehouseManagement_Detailed_Full.sql')).Replace('WarehouseManagement_Detailed',$db)|Set-Content -LiteralPath $file -Encoding utf8
 sqlcmd -S $Server -E -C -b -I -f 65001 -d master -i $file
 if($LASTEXITCODE -ne 0){throw 'Schema install failed.'}
}
sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '002_AutomaticCodes.sql')
if($LASTEXITCODE -ne 0){throw 'Code migration failed.'}
sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '003_SupplierWorkspace.sql')
if($LASTEXITCODE -ne 0){throw 'Supplier migration failed.'}
$count=sqlcmd -S $Server -E -C -b -h -1 -W -d $db -Q 'SET NOCOUNT ON;SELECT COUNT(*) FROM dbo.Products;'
if($LASTEXITCODE -ne 0){throw 'Cannot inspect demo data.'}
dotnet build (Join-Path $root 'QuanLyKho.sln') -m:1
if($LASTEXITCODE -ne 0){throw 'Build failed.'}
$oldConnection=$env:ConnectionStrings__DefaultConnection;$oldPassword=$env:QLK_TEST_PASSWORD;$oldEnv=$env:ASPNETCORE_ENVIRONMENT
try{
 $env:ASPNETCORE_ENVIRONMENT='Development'
 $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$db;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
 $env:QLK_TEST_PASSWORD='123456'
 if(($count -join '').Trim() -eq '0'){
 dotnet (Join-Path $root 'tests\QuanLyKho.DemoTools\bin\Debug\net10.0\QuanLyKho.DemoTools.dll') --create-commercial-users
 if($LASTEXITCODE -ne 0){throw 'Demo identity failed.'}
 foreach($name in @('Demo_Commercial_Data.sql','Demo_Commercial_Operations.sql','Demo_SupplierWorkspace.sql')){
  sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot $name)
  if($LASTEXITCODE -ne 0){throw "Demo seed failed: $name"}
 }
 }
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '004_SalesWorkspace.sql')
 if($LASTEXITCODE -ne 0){throw 'Sales migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '006_SalesCustomerCreate.sql')
 if($LASTEXITCODE -ne 0){throw 'Sales customer permission migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '007_ProductListPrices.sql')
 if($LASTEXITCODE -ne 0){throw 'Product list price migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '008_WarehousePilot.sql')
 if($LASTEXITCODE -ne 0){throw 'Warehouse pilot migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '009_ProductUnits.sql')
 if($LASTEXITCODE -ne 0){throw 'Product units migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '010_ReceiptQuality.sql')
 if($LASTEXITCODE -ne 0){throw 'Receipt quality migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '011_TransferTransit.sql')
 if($LASTEXITCODE -ne 0){throw 'Transfer transit migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot 'Demo_Commercial_Prices.sql')
 if($LASTEXITCODE -ne 0){throw 'Demo prices failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i (Join-Path $PSScriptRoot '005_DemoAccountNames.sql')
 if($LASTEXITCODE -ne 0){throw 'Demo account rename failed.'}
 dotnet (Join-Path $root 'tests\QuanLyKho.DemoTools\bin\Debug\net10.0\QuanLyKho.DemoTools.dll') --create-sales-user
 if($LASTEXITCODE -ne 0){throw 'Sales demo identity failed.'}
 $out=Join-Path $root 'tests\acceptance\out'
 New-Item -ItemType Directory -Path $out -Force|Out-Null
 [pscredential]::new('admin',(ConvertTo-SecureString '123456' -AsPlainText -Force))|Export-Clixml (Join-Path $out 'demo.credential')
}finally{$env:ConnectionStrings__DefaultConnection=$oldConnection;$env:QLK_TEST_PASSWORD=$oldPassword;$env:ASPNETCORE_ENVIRONMENT=$oldEnv}
Write-Host 'Commercial demo ready. Log in as sales with password 123456 to test sales.'


