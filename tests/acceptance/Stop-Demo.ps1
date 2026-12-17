$ErrorActionPreference='Stop'
$file=Join-Path $PSScriptRoot 'out\demo-process.json'
if(-not(Test-Path -LiteralPath $file)){throw 'No demo process record exists.'}
$record=Get-Content -Raw $file|ConvertFrom-Json
$proc=Get-Process -Id $record.ProcessId -ErrorAction SilentlyContinue
if(-not $proc){Write-Host 'Demo is already stopped.';return}
$expected=([datetime]$record.StartedAt).ToUniversalTime().ToString('o')
if($proc.ProcessName -ne 'dotnet' -or $proc.StartTime.ToUniversalTime().ToString('o') -ne $expected){
 throw 'Process identity changed. Refusing to stop an unrelated process.'
}
Stop-Process -Id $proc.Id
Write-Host 'Demo stopped.'

