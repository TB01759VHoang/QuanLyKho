[CmdletBinding()]
param(
 [string]$Database=('QuanLyKho_Integration_Acceptance_'+[guid]::NewGuid().ToString('N')),
 [string]$Server='lpc:.\SQLEXPRESS',
 [Parameter(Mandatory)][string]$NodePath,
 [Parameter(Mandatory)][string]$PlaywrightModule,
 [string]$EdgePath='C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
 [securestring]$DemoPassword,
 [switch]$FixedDemoPassword,
 [switch]$ReuseTestDatabase
)
$ErrorActionPreference='Stop'
if($Database -notmatch '^QuanLyKho_Integration_Acceptance(_[A-Za-z0-9_]+)?$'){throw 'Only QuanLyKho_Integration_Acceptance* databases are allowed.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if(-not (Test-Path -LiteralPath $NodePath) -or -not (Test-Path -LiteralPath $PlaywrightModule) -or -not(Test-Path -LiteralPath $EdgePath)){throw 'Node, Playwright and Edge paths must exist.'}
$run=Join-Path $PSScriptRoot ('out\'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path (Join-Path $run 'work') -Force | Out-Null
$oldLocation=Get-Location
$envKeys=@('ASPNETCORE_ENVIRONMENT','ConnectionStrings__DefaultConnection','QLK_TEST_PASSWORD','QLK_TEST_WAREHOUSE_A',
 'QLK_TEST_WAREHOUSE_B','QLK_TEST_SALES_ORDER','QLK_TEST_RECOVERY_COUNT','QLK_EDGE_PATH','Logging__LogLevel__Default')
$prior=@{}
foreach($key in $envKeys){$prior[$key]=[Environment]::GetEnvironmentVariable($key)}
$proc=$null
function New-RandomTestPassword {
 $bytes=New-Object byte[] 32
 $generator=[System.Security.Cryptography.RandomNumberGenerator]::Create()
 try{$generator.GetBytes($bytes); return [Convert]::ToBase64String($bytes)}
 finally{$generator.Dispose()}
}
$script:loginWindow=[datetime]::MinValue
$script:loginCount=0
function Invoke-SqlFile([string]$Name){
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $PSScriptRoot "sql\$Name.sql") 2>&1 |
  Tee-Object -FilePath (Join-Path $run "$Name.log")
 if($LASTEXITCODE -ne 0){throw "SQL test failed: $Name"}
}
function Scalar([string]$Query){
 $value=& sqlcmd -S $Server -E -C -b -I -h -1 -W -d $Database -Q "SET NOCOUNT ON;$Query"
 if($LASTEXITCODE -ne 0){throw 'SQL query failed.'}
 return ($value -join '').Trim()
}
function Browser([string]$Name){
 $logins=switch($Name){'agile-stage1-smoke'{3};'inventory-ui-test'{2};'admin-dashboard-ui-test'{2};'price-role-ui-test'{2};'final-ui-test'{2};default{1}}
 if(((Get-Date)-$script:loginWindow).TotalSeconds -ge 61){$script:loginWindow=Get-Date;$script:loginCount=0}
 if($script:loginCount+$logins -gt 10){
  Write-Host 'Waiting for the real login rate-limit window before the next browser scenario.'
  while(((Get-Date)-$script:loginWindow).TotalSeconds -lt 61){Start-Sleep -Milliseconds 500}
  $script:loginWindow=Get-Date;$script:loginCount=0
 }
 $script:loginCount+=$logins
 & $NodePath (Join-Path $PSScriptRoot "browser\$Name.cjs") $PlaywrightModule 2>&1 |
  Tee-Object -FilePath (Join-Path $run "$Name.log")
 if($LASTEXITCODE -ne 0){throw "Browser test failed: $Name"}
}
try{
 Set-Location $root
 dotnet --info | Out-File (Join-Path $run 'sdk.log')
 dotnet restore QuanLyKho.sln --ignore-failed-sources -p:NuGetAudit=false 2>&1 | Tee-Object -FilePath (Join-Path $run 'restore.log')
 if($LASTEXITCODE -ne 0){throw 'Restore failed.'}
 dotnet build QuanLyKho.sln --no-restore -m:1 2>&1 | Tee-Object -FilePath (Join-Path $run 'build.log')
 if($LASTEXITCODE -ne 0){throw 'Build failed.'}
 $exists=& sqlcmd -S $Server -E -C -b -h -1 -W -d master -Q "SET NOCOUNT ON;SELECT COUNT(*) FROM sys.databases WHERE name=N'$Database';"
 if($LASTEXITCODE -ne 0){throw 'Cannot inspect SQL Server.'}
 $fresh=(($exists -join '').Trim() -eq '0')
 if(-not $fresh -and -not $ReuseTestDatabase){throw 'Test database exists. Use a fresh name or explicit -ReuseTestDatabase. No database is dropped by this runner.'}
 if($fresh){
  $installer=(Get-Content -Raw (Join-Path $root 'database\WarehouseManagement_Detailed_Full.sql')).Replace('WarehouseManagement_Detailed',$Database)
  $installPath=Join-Path $run 'install.sql'
  Set-Content -LiteralPath $installPath -Value $installer -Encoding utf8
  & sqlcmd -S $Server -E -C -b -I -f 65001 -d master -i $installPath 2>&1 | Tee-Object -FilePath (Join-Path $run 'install.log')
  if($LASTEXITCODE -ne 0){throw 'Clean schema installation failed.'}
 }
 $credentialFile=Join-Path $PSScriptRoot 'out\demo.credential'
 if($FixedDemoPassword){
  $credential=[pscredential]::new('admin',(ConvertTo-SecureString '123456' -AsPlainText -Force))
  $credential|Export-Clixml -LiteralPath $credentialFile
 }elseif(Test-Path -LiteralPath $credentialFile){
  $credential=Import-Clixml -LiteralPath $credentialFile
 }else{
  if(-not $DemoPassword){$DemoPassword=ConvertTo-SecureString ((New-RandomTestPassword)) -AsPlainText -Force}
  $credential=[pscredential]::new('admin',$DemoPassword)
  $credential|Export-Clixml -LiteralPath $credentialFile
 }
 $env:ASPNETCORE_ENVIRONMENT='Development'
 $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
 $env:QLK_TEST_PASSWORD=$credential.GetNetworkCredential().Password
 $env:QLK_EDGE_PATH=$EdgePath
 $env:Logging__LogLevel__Default='Warning'
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\005_DemoAccountNames.sql')
 if($LASTEXITCODE -ne 0){throw 'Demo account rename failed.'}
 if((Scalar "SELECT COUNT(*) FROM dbo.Users WHERE UserName='admin';") -eq '0'){
  $env:WarehouseBootstrap__Username='admin'; $env:WarehouseBootstrap__Password=if($env:QLK_TEST_PASSWORD.Length -ge 12){$env:QLK_TEST_PASSWORD}else{(New-RandomTestPassword)}
  try{
   dotnet (Join-Path $root 'bin\Debug\net10.0\QuanLyKho.dll') --contentRoot $root --create-admin
   if($LASTEXITCODE -ne 0){throw 'Bootstrap failed.'}
  }finally{Remove-Item Env:WarehouseBootstrap__Username,Env:WarehouseBootstrap__Password -ErrorAction SilentlyContinue}
 }
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\002_AutomaticCodes.sql')
 if($LASTEXITCODE -ne 0){throw 'Code migration failed.'}
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\003_SupplierWorkspace.sql')
 if($LASTEXITCODE -ne 0){throw 'Supplier migration failed.'}
 Invoke-SqlFile 'fixtures'
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\004_SalesWorkspace.sql')
 if($LASTEXITCODE -ne 0){throw 'Sales migration failed.'}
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
 Invoke-SqlFile 'fixture-list-price'
 dotnet (Join-Path $root 'tests\QuanLyKho.DemoTools\bin\Debug\net10.0\QuanLyKho.DemoTools.dll') --set-demo-password
 if($LASTEXITCODE -ne 0){throw 'Demo password synchronization failed.'}
 $env:QLK_TEST_WAREHOUSE_A=Scalar "SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A';"
 $env:QLK_TEST_WAREHOUSE_B=Scalar "SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B';"
 $url='http://127.0.0.1:51863'
 if(Get-NetTCPConnection -LocalPort 51863 -State Listen -ErrorAction SilentlyContinue){throw 'Port 51863 is already in use.'}
 $proc=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('bin\Debug\net10.0\QuanLyKho.dll','--urls',$url) -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run 'web.log') -RedirectStandardError (Join-Path $run 'web.err')
 Set-Location $run
 $ready=$false
 foreach($attempt in 1..30){
  if($proc.HasExited){break}
  try{$null=Invoke-WebRequest "$url/Account/Login" -UseBasicParsing -TimeoutSec 2; $ready=$true; break}catch{Start-Sleep -Milliseconds 250}
 }
 if(-not $ready){throw 'Application did not start.'}
 Browser 'autocode-ui-test'
 & (Join-Path $PSScriptRoot 'Run-Concurrency.ps1') -Database $Database -Server $Server 2>&1 | Tee-Object -FilePath (Join-Path $run 'concurrency.log')
 Invoke-SqlFile 'stage23-db-tests'
 Invoke-SqlFile 'negative-stock'
 dotnet (Join-Path $root 'tests\QuanLyKho.IntegrationTests\bin\Debug\net10.0\QuanLyKho.IntegrationTests.dll') 2>&1 | Tee-Object -FilePath (Join-Path $run 'integration.log')
 if($LASTEXITCODE -ne 0){throw 'Integration tests failed.'}
 if($fresh){
  foreach($migration in 28..59){
   $path=Get-ChildItem -LiteralPath (Join-Path $root 'database') -Filter ('{0:000}_*.sql' -f $migration) -File
   if(@($path).Count -ne 1){throw "Missing or duplicate migration $migration"}
   & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i $path.FullName *> (Join-Path $run ($path.BaseName+'.log'))
   if($LASTEXITCODE -ne 0){throw "Clean migration failed $migration"}
  }
  if((Scalar "SELECT CASE WHEN OBJECT_ID('dbo.ConfirmedPurchaseBalance','V') IS NOT NULL AND OBJECT_ID('dbo.AssertCountShortageReady','P') IS NOT NULL AND OBJECT_ID('dbo.PostDepartmentBatchItem','P') IS NOT NULL AND OBJECT_ID('dbo.StockBands','V') IS NOT NULL AND OBJECT_ID('dbo.ReceiptActions','U') IS NOT NULL AND OBJECT_ID('dbo.ReferenceValues','V') IS NOT NULL AND OBJECT_ID('dbo.DepartmentHandoffs','U') IS NOT NULL THEN 1 ELSE 0 END") -ne '1'){throw 'Missing release schema'}
 }
 [pscustomobject]@{Database=$Database;UpgradedSchema=$fresh;Contract='Automatic business codes';CompletedAt=(Get-Date).ToString('o');AutomaticCodeFlow='PASS';Concurrency='PASS';DatabaseRules='PASS';Integration='PASS'}|
  ConvertTo-Json|Set-Content -LiteralPath (Join-Path $run 'results.json') -Encoding utf8
 Write-Host "Automatic-code acceptance passed. Evidence: $run"
}catch{
 $_|Out-String|Set-Content -LiteralPath (Join-Path $run 'failure.log') -Encoding utf8
 throw
}finally{
 if($proc -and -not $proc.HasExited){Stop-Process -Id $proc.Id}
 foreach($key in $envKeys){if($null -eq $prior[$key]){Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue}else{[Environment]::SetEnvironmentVariable($key,$prior[$key])}}
 Set-Location $oldLocation
}






