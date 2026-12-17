[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Database,
    [Parameter(Mandatory)][string]$PlaywrightModule,
    [string]$Server='lpc:.\SQLEXPRESS',
    [string]$NodePath=(Get-Command node.exe).Source,
    [int]$Port=51867,
    [switch]$UsePreparedDatabase,
    [switch]$OperatingUpgrade,
    [string]$WebPath,
    [string]$DemoToolsPath
)
$ErrorActionPreference='Stop'
if($Database -notmatch '^QuanLyKho_Integration_SalesB_[A-Za-z0-9_]+$'){throw 'Use an isolated SalesB database.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if(!$WebPath){$WebPath=Join-Path $root 'bin\Debug\net10.0\QuanLyKho.dll'}
if(!$DemoToolsPath){$DemoToolsPath=Join-Path $root 'tests\QuanLyKho.DemoTools\bin\Debug\net10.0\QuanLyKho.DemoTools.dll'}
$out=Join-Path $PSScriptRoot ('out\sales-b-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $out | Out-Null
$url="http://127.0.0.1:$Port"
$keys='ConnectionStrings__DefaultConnection','ASPNETCORE_ENVIRONMENT','WarehouseBootstrap__Username','WarehouseBootstrap__Password',
    'QLK_TEST_PASSWORD','QLK_SALES_TEST_URL','QLK_SALES_TEST_DATABASE','QLK_SALES_TEST_SERVER','QLK_SALES_TEST_OUT'
$previous=@{}
foreach($key in $keys){$previous[$key]=[Environment]::GetEnvironmentVariable($key)}
$process=$null

function Run-Sql($db, $file){
    & sqlcmd -S $Server -E -C -b -I -f 65001 -d $db -i $file
    if($LASTEXITCODE -ne 0){throw "SQL failed for $file"}
}
try{
    $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
    $env:ASPNETCORE_ENVIRONMENT='Development'
    $env:QLK_TEST_PASSWORD='123456'
    $env:QLK_SALES_TEST_URL=$url
    $env:QLK_SALES_TEST_DATABASE=$Database
    $env:QLK_SALES_TEST_SERVER=$Server
    $env:QLK_SALES_TEST_OUT=$out

    if(!$UsePreparedDatabase){
        $exists=& sqlcmd -S $Server -E -C -b -h -1 -W -d master -Q "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.databases WHERE name=N'$Database';"
        if($LASTEXITCODE -ne 0 -or ($exists -join '').Trim() -ne '0'){throw 'The database must be a new test database.'}
        $file=Join-Path $out 'install.sql'
        (Get-Content -LiteralPath (Join-Path $root 'database\WarehouseManagement_Detailed_Full.sql') -Encoding UTF8 -Raw).Replace('WarehouseManagement_Detailed',$Database) |
            Set-Content -LiteralPath $file -Encoding UTF8
        Run-Sql master $file
        foreach($name in '002_AutomaticCodes.sql','003_SupplierWorkspace.sql'){Run-Sql $Database (Join-Path $root "database\$name")}
        $env:WarehouseBootstrap__Username='admin'
        $env:WarehouseBootstrap__Password=[guid]::NewGuid().ToString('N')
        dotnet $WebPath --contentRoot $root --create-admin
        if($LASTEXITCODE -ne 0){throw 'Bootstrap failed.'}
        [Environment]::SetEnvironmentVariable('WarehouseBootstrap__Username',$null)
        [Environment]::SetEnvironmentVariable('WarehouseBootstrap__Password',$null)
        Run-Sql $Database (Join-Path $PSScriptRoot 'sql\fixtures.sql')
        $migration=Join-Path $root 'database\004_SalesWorkspace.sql'
        Run-Sql $Database $migration
        Run-Sql $Database $migration
        foreach($command in '--set-demo-password','--create-sales-user'){
            dotnet $DemoToolsPath $command
            if($LASTEXITCODE -ne 0){throw "Demo setup failed: $command"}
        }
    }
    Run-Sql $Database (Join-Path $root 'database\005_DemoAccountNames.sql')
    Run-Sql $Database (Join-Path $root 'database\006_SalesCustomerCreate.sql')
    Run-Sql $Database (Join-Path $root 'database\007_ProductListPrices.sql')
    Run-Sql $Database (Join-Path $root 'database\008_WarehousePilot.sql')
    Run-Sql $Database (Join-Path $root 'database\009_ProductUnits.sql')
    Run-Sql $Database (Join-Path $root 'database\010_ReceiptQuality.sql')
    Run-Sql $Database (Join-Path $root 'database\011_TransferTransit.sql')
    Run-Sql $Database (Join-Path $PSScriptRoot 'sql\fixture-list-price.sql')
    if(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue){throw 'Test port is already in use.'}
    function Start-TestWeb([string]$name){
    $script:process=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @(('"'+$WebPath+'"'),'--urls',$url) -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $out "$name.log") -RedirectStandardError (Join-Path $out "$name.err")
    $ready=$false
    foreach($attempt in 1..30){
        if($process.HasExited){break}
        try{Invoke-WebRequest "$url/Account/Login" -UseBasicParsing -TimeoutSec 2 | Out-Null; $ready=$true; break}
        catch{Start-Sleep -Milliseconds 300}
    }
    if(!$ready){throw "Web startup failed. Logs: $out"}
    }
    Start-TestWeb 'web'
    & $NodePath (Join-Path $PSScriptRoot 'browser\sales-workspace-ui-test.cjs') $PlaywrightModule
    if($LASTEXITCODE -ne 0){throw "Browser tests failed. Logs: $out"}
    & $NodePath (Join-Path $PSScriptRoot 'browser\sales-customer-ui-test.cjs') $PlaywrightModule
    if($LASTEXITCODE -ne 0){throw "Customer creation test failed. Logs: $out"}
    & $NodePath (Join-Path $PSScriptRoot 'browser\sales-list-price-ui-test.cjs') $PlaywrightModule
    if($LASTEXITCODE -ne 0){throw "List price test failed. Logs: $out"}
    if($OperatingUpgrade){
        foreach($test in 'warehouse-pilot-ui-test','product-units-ui-test','receipt-quality-ui-test','transfer-transit-ui-test'){
            if(!$process.HasExited){Stop-Process -Id $process.Id; $process.WaitForExit()}
            if($test -eq 'product-units-ui-test'){
                & sqlcmd -S $Server -E -C -b -d $Database -Q "DECLARE @pilot int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'); EXEC dbo.SetSalesReservationMode @Mode=1,@WarehouseId=@pilot;"
                if($LASTEXITCODE -ne 0){throw 'Could not reset the test warehouse mode.'}
            }
            Start-TestWeb $test
            & $NodePath (Join-Path $PSScriptRoot "browser\$test.cjs") $PlaywrightModule | Tee-Object -FilePath (Join-Path $out "$test.txt")
            if($LASTEXITCODE -ne 0){throw "Upgrade test $test failed. Logs: $out"}
        }
    }
    Write-Host "Evidence: $out"
}finally{
    if($process -and !$process.HasExited){Stop-Process -Id $process.Id}
    foreach($key in $keys){[Environment]::SetEnvironmentVariable($key,$previous[$key])}
}
