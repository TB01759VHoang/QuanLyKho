[CmdletBinding()]
param([string]$Server='.\SQLEXPRESS',[string]$Database,[ValidateRange(1024,65535)][int]$Port=51866)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$manifest=Get-Content -Raw -LiteralPath (Join-Path $root 'database\snapshots\current\manifest.json') | ConvertFrom-Json
if([string]::IsNullOrWhiteSpace($Database)){$Database=$manifest.databaseName}
if($Database -notmatch '^QuanLyKho_Integration_[A-Za-z0-9_]+$'){throw 'The current demo launcher only accepts an isolated QA database.'}
if(-not (Test-Path -LiteralPath (Join-Path $root 'bin\Debug\net10.0\QuanLyKho.dll'))){throw 'Run dotnet restore and dotnet build QuanLyKho.csproj first.'}
& (Join-Path $root 'tests\acceptance\Start-DepartmentDemo.ps1') -Server $Server -Database $Database -Port $Port
