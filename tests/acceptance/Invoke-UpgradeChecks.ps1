# Repeatable local checks. Each suite gets a brand new, verified copy.
[CmdletBinding()]
param([string]$Server='.\SQLEXPRESS',[ValidateRange(1024,65535)][int]$TlsPort=51943)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$run=Join-Path $PSScriptRoot ('out\release-checks-'+[guid]::NewGuid().ToString('N'))
$runner=Join-Path $root 'tests\QuanLyKho.IntegrationTests\bin\Release\net10.0\QuanLyKho.IntegrationTests.dll'
if(Get-ChildItem Env: | Where-Object {$_.Name -like 'QLK_*_TESTS' -and $_.Value -eq '1'}){throw 'Deselect existing suites first'}
$oldPassword=$env:QLK_TEST_PASSWORD
$oldConnection=$env:ConnectionStrings__DefaultConnection
function Invoke-CheckedSuite([string]$Name,[string]$Log){
    $key="QLK_$($Name)_TESTS"
    $previous=[Environment]::GetEnvironmentVariable($key)
    try{
        [Environment]::SetEnvironmentVariable($key,'1')
        & dotnet $runner *> (Join-Path $run "$Log.log")
        if($LASTEXITCODE -ne 0){Get-Content -LiteralPath (Join-Path $run "$Log.log") -Tail 8;throw "Failed $Name"}
        Get-Content -LiteralPath (Join-Path $run "$Log.log") -Tail 1
    }finally{
        if($null -eq $previous){Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue}
        else{[Environment]::SetEnvironmentVariable($key,$previous)}
    }
}
New-Item -ItemType Directory -Path $run | Out-Null
"Evidence $run"
Push-Location $root
try{
    & dotnet build tests/QuanLyKho.IntegrationTests/QuanLyKho.IntegrationTests.csproj --no-restore -c Release --nologo -m:1 -p:UseAppHost=false *> (Join-Path $run 'build.log')
    if($LASTEXITCODE -ne 0){throw 'Release test build failed'}
    $web=& (Join-Path $root 'scripts\Build-WarehouseRelease.ps1') -PassThru
    $folder=Split-Path -Parent $web
    $manifest=Get-Content -LiteralPath (Join-Path $folder 'release.json') -Raw | ConvertFrom-Json
    foreach($file in $manifest.files){
        if((Get-FileHash -LiteralPath (Join-Path $web $file.file)).Hash -ne $file.sha256){throw "Release hash mismatch for $($file.file)"}
    }
    $targets=[ordered]@{}
    foreach($suite in 'HTTPS','DEPARTMENT_REQUEST','UPGRADE'){
        $copy=& (Join-Path $PSScriptRoot 'New-UpgradeQa.ps1') -Server $Server
        $targets[$suite]=$copy.Database
        $env:ConnectionStrings__DefaultConnection=$copy.ConnectionString
        if($suite -ne 'UPGRADE'){
            $env:QLK_TEST_PASSWORD=[guid]::NewGuid().ToString('N')
            Invoke-CheckedSuite 'PREPARE_ACCOUNTS' "prepare-$suite"
        }
        if($suite -eq 'HTTPS'){
            & (Join-Path $PSScriptRoot 'Test-ReleaseHttps.ps1') -QaJson (Join-Path $copy.Directory 'qa.json') -ReleaseFolder $folder -Port $TlsPort |
              Tee-Object -FilePath (Join-Path $run 'https.log')
        }else{Invoke-CheckedSuite $suite $suite}
    }
    [ordered]@{Result='PASS';VerifiedWeb=$web;BaseCommit=$manifest.baseCommit;Databases=$targets;FinishedUtc=[DateTime]::UtcNow.ToString('o')} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'results.json') -Encoding utf8
}finally{
    $env:ConnectionStrings__DefaultConnection=$oldConnection
    $env:QLK_TEST_PASSWORD=$oldPassword
    Pop-Location
}
