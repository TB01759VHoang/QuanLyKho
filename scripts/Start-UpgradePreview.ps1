# Fresh local preview. This script never deploys outside the current machine.
[CmdletBinding()]
param([string]$Server='.\SQLEXPRESS',[ValidateRange(1024,65535)][int]$Port=51968)
$ErrorActionPreference='Stop'
if(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue){throw "Port $Port is already in use"}
$root=Split-Path -Parent $PSScriptRoot
$web=& (Join-Path $PSScriptRoot 'Build-WarehouseRelease.ps1') -PassThru
$qa=& (Join-Path $root 'tests\acceptance\New-UpgradeQa.ps1') -Server $Server
& (Join-Path $root 'tests\acceptance\Start-DepartmentDemo.ps1') -Database $qa.Database -Server $Server -Port $Port -Configuration Release -PublishedWeb $web
Write-Output "Local preview database $($qa.Database). Configuration $($qa.Directory)\qa.json"
Write-Output "Published application $web"
