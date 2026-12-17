[CmdletBinding()]
param(
 [string]$Server='lpc:.\SQLEXPRESS',
 [Parameter(Mandatory=$true)][string]$NodePath,
 [Parameter(Mandatory=$true)][string]$PlaywrightModule,
 [string]$PythonPath='python',
 [switch]$UseRunningQaServer
)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$database='QuanLyKho_Integration_Acceptance'
$run=Join-Path $PSScriptRoot ('out\supplier-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $run -Force|Out-Null
$keys=@('ASPNETCORE_ENVIRONMENT','ConnectionStrings__DefaultConnection','QLK_SUPPLIER_TAG','QLK_SUPPLIER_FIXTURES')
$prior=@{};foreach($key in $keys){$prior[$key]=[Environment]::GetEnvironmentVariable($key)}
$proc=$null;$location=Get-Location
try{
 if(-not $UseRunningQaServer){
  if(Get-NetTCPConnection -LocalPort 51863 -State Listen -ErrorAction SilentlyContinue){throw 'QA port51863 already in use.'}
  dotnet build (Join-Path $root 'QuanLyKho.sln') --no-restore -m:1
  if($LASTEXITCODE -ne 0){throw 'Build failed.'}
 }
 foreach($file in @((Join-Path $root 'database\003_SupplierWorkspace.sql'),(Join-Path $PSScriptRoot 'sql\supplier-reader-fixture.sql'))){
  sqlcmd -S $Server -E -C -b -I -f 65001 -d $database -i $file
  if($LASTEXITCODE -ne 0){throw 'Supplier test migration/fixture failed.'}
 }
 $env:QLK_SUPPLIER_TAG=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds().ToString();$env:QLK_SUPPLIER_FIXTURES=$run
 & $PythonPath (Join-Path $PSScriptRoot 'browser\supplier-xlsx-fixtures.py') $run $env:QLK_SUPPLIER_TAG
 if($LASTEXITCODE -ne 0){throw 'Excel test file preparation failed.'}
 if(-not $UseRunningQaServer){
  $env:ASPNETCORE_ENVIRONMENT='Development';$env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
  $proc=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('bin\Debug\net10.0\QuanLyKho.dll','--urls','http://127.0.0.1:51863') -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run 'web.log') -RedirectStandardError (Join-Path $run 'web.err')
  $ready=$false;foreach($attempt in 1..40){try{$null=Invoke-WebRequest 'http://127.0.0.1:51863/Account/Login' -TimeoutSec 2;$ready=$true;break}catch{if($proc.HasExited){break};Start-Sleep -Milliseconds 250}}
  if(-not $ready){throw 'QA server did not start.'}
 }
 Set-Location $run
 & $NodePath (Join-Path $PSScriptRoot 'browser\supplier-workspace-test.cjs') $PlaywrightModule 2>&1|Tee-Object -FilePath (Join-Path $run 'browser.log')
 if($LASTEXITCODE -ne 0){throw 'Supplier browser test failed.'}
 Write-Host "Supplier tests PASS: $run"
}finally{
 Set-Location $location
 if($proc -and -not $proc.HasExited){Stop-Process -Id $proc.Id}
 foreach($key in $keys){[Environment]::SetEnvironmentVariable($key,$prior[$key])}
}
