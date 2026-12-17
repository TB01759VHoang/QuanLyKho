[CmdletBinding()]
param([string]$Database='QuanLyKho_Integration_Demo',[string]$Server='lpc:.\SQLEXPRESS')
$ErrorActionPreference='Stop'
if($Database -notmatch '^QuanLyKho_Integration_[A-Za-z0-9_]+$'){throw 'Only an isolated demo database is allowed.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$project=Join-Path $root 'tests\QuanLyKho.DemoTools\QuanLyKho.DemoTools.csproj'
$keys=@('ASPNETCORE_ENVIRONMENT','ConnectionStrings__DefaultConnection','QLK_TEST_PASSWORD')
$previous=@{}
foreach($key in $keys){$previous[$key]=[Environment]::GetEnvironmentVariable($key)}
try{
 dotnet restore $project --ignore-failed-sources -p:NuGetAudit=false
 if($LASTEXITCODE -ne 0){throw 'Demo tool restore failed.'}
 dotnet build $project --no-restore -m:1 -p:BuildProjectReferences=false
 if($LASTEXITCODE -ne 0){throw 'Demo tool build failed.'}
 $env:ASPNETCORE_ENVIRONMENT='Development'
 $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
 $env:QLK_TEST_PASSWORD='123456'
 & sqlcmd -S $Server -E -C -b -I -f 65001 -d $Database -i (Join-Path $root 'database\005_DemoAccountNames.sql')
 if($LASTEXITCODE -ne 0){throw 'Demo account rename failed.'}
 dotnet (Join-Path $root 'tests\QuanLyKho.DemoTools\bin\Debug\net10.0\QuanLyKho.DemoTools.dll') --set-demo-password
 if($LASTEXITCODE -ne 0){throw 'Password update failed.'}
 $out=Join-Path $PSScriptRoot 'out'
 New-Item -ItemType Directory -Path $out -Force|Out-Null
 [pscredential]::new('admin',(ConvertTo-SecureString '123456' -AsPlainText -Force)) |
  Export-Clixml -LiteralPath (Join-Path $out 'demo.credential')
 Write-Host 'Demo passwords are now 123456 for admin, manager, operator, operator-b and sales (when present).'
}finally{
 foreach($key in $keys){[Environment]::SetEnvironmentVariable($key,$previous[$key])}
}


