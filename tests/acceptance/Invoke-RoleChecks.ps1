[CmdletBinding()]
param([string]$Server='.\SQLEXPRESS',[switch]$WithLots)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if(Get-ChildItem Env: | Where-Object {$_.Name -like 'QLK_*_TESTS' -and $_.Value -eq '1'}){throw 'Deselect existing suites first'}
$oldConnection=$env:ConnectionStrings__DefaultConnection
$oldRole=$env:QLK_ROLES_TESTS
$oldLots=$env:QLK_ROLES_WITH_LOTS
Push-Location $root
try{
    & dotnet build tests/QuanLyKho.IntegrationTests/QuanLyKho.IntegrationTests.csproj --no-restore -c Release -m:1 --nologo -p:UseAppHost=false
    if($LASTEXITCODE -ne 0){throw 'Build failed'}
    $qa=& (Join-Path $PSScriptRoot 'New-UpgradeQa.ps1') -Server $Server -WithLots:$WithLots
    Write-Host "QA evidence $($qa.Directory)"
    $env:ConnectionStrings__DefaultConnection=$qa.ConnectionString
    $env:QLK_ROLES_WITH_LOTS=if($WithLots){'1'}else{'0'}
    $env:QLK_ROLES_TESTS='1'
    & dotnet .\tests\QuanLyKho.IntegrationTests\bin\Release\net10.0\QuanLyKho.IntegrationTests.dll 2>&1 |
        Tee-Object -FilePath (Join-Path $qa.Directory 'roles.log')
    if($LASTEXITCODE -ne 0){throw 'Role checks failed'}
}finally{
    $env:ConnectionStrings__DefaultConnection=$oldConnection
    $env:QLK_ROLES_WITH_LOTS=$oldLots
    $env:QLK_ROLES_TESTS=$oldRole
    Pop-Location
}
