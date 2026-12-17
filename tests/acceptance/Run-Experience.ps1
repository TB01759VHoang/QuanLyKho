[CmdletBinding()]
param(
 [string]$BaseUrl='http://localhost:5164',
 [Parameter(Mandatory)][string]$NodePath,
 [Parameter(Mandatory)][string]$PlaywrightModule,
 [string]$EdgePath='C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
)
$ErrorActionPreference='Stop'
$target=[uri]$BaseUrl
if(-not $target.IsLoopback -or $target.Scheme -notin @('http','https')){throw 'Desktop test requires a local demo URL.'}
foreach($file in @($NodePath,$PlaywrightModule,$EdgePath)){if(-not(Test-Path -LiteralPath $file)){throw "Missing dependency path: $file"}}
$script=Join-Path $PSScriptRoot 'browser\experience-ui-test.cjs'
$out=Join-Path $PSScriptRoot ('out\desktop-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $out -Force|Out-Null
$previousLocation=Get-Location
$previousUrl=$env:QLK_DEMO_URL
$previousEdge=$env:QLK_EDGE_PATH
try{
 $null=Invoke-WebRequest ($BaseUrl.TrimEnd('/')+'/Account/Login') -TimeoutSec 5
 $env:QLK_DEMO_URL=$BaseUrl.TrimEnd('/')
 $env:QLK_EDGE_PATH=$EdgePath
 Set-Location $out
 & $NodePath $script $PlaywrightModule 2>&1|Tee-Object -FilePath (Join-Path $out 'experience-desktop.log')
 if($LASTEXITCODE -ne 0){throw 'Desktop experience test failed.'}
 Write-Host "Desktop UX passed. Evidence: $out"
}finally{
 Set-Location $previousLocation
 $env:QLK_DEMO_URL=$previousUrl
 $env:QLK_EDGE_PATH=$previousEdge
}

