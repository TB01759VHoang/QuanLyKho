[CmdletBinding()]
param([string]$Database='QuanLyKho_Integration_DepartmentRequests_20261207_Run01',[string]$Server='DESKTOP-SSBCL5L\SQLEXPRESS',[int]$Port=51866,[ValidateSet('Debug','Release')][string]$Configuration='Debug',[string]$PublishedWeb)
$ErrorActionPreference='Stop'
if($Database -notmatch '^QuanLyKho_Integration_[A-Za-z0-9_]+$'){throw 'This preview launcher only permits QA databases.'}
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue){throw "Port $Port is already in use."}
& sqlcmd -S $Server -E -C -b -d $Database -Q "SET NOCOUNT ON; IF OBJECT_ID('dbo.PostDepartmentIssue','P') IS NULL OR OBJECT_ID('dbo.DepartmentRequests','U') IS NULL THROW 52800,'Apply and verify 028 on QA first.',1; IF OBJECT_ID('dbo.DepartmentBatches','U') IS NOT NULL AND OBJECT_ID('dbo.DepartmentProtectedBatches','V') IS NULL THROW 55900,'Apply and verify 059 on QA first.',1;"
if($LASTEXITCODE -ne 0){throw 'QA schema readiness failed; no web process started.'}
$shortageSchema=(& sqlcmd -S $Server -E -C -b -h -1 -W -d $Database -Q "SET NOCOUNT ON; SELECT CASE WHEN OBJECT_ID('dbo.AssertCountShortageReady','P') IS NOT NULL THEN 1 ELSE 0 END;").Trim()
if($LASTEXITCODE -ne 0){throw 'Cannot inspect shortage workflow schema.'}
$run=Join-Path $PSScriptRoot ('out\department-preview-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $run -ErrorAction Stop | Out-Null
$working=$root
$dll="bin\$Configuration\net10.0\QuanLyKho.dll"
if($PublishedWeb){
 $working=(Resolve-Path -LiteralPath $PublishedWeb).Path
 $dll='QuanLyKho.dll'
 if(!(Test-Path -LiteralPath (Join-Path $working $dll))){throw 'Published app missing'}
}
$keys=@('DOTNET_ENVIRONMENT','ASPNETCORE_ENVIRONMENT','ConnectionStrings__DefaultConnection','DepartmentRequests__Enabled','DemoQuickLogin__Enabled','CountShortages__Enabled','LotIntegration__EnableDocumentLotHttp','LotIntegration__EnableReturnLotDraftHttp')
$prior=@{};foreach($key in $keys){$prior[$key]=[Environment]::GetEnvironmentVariable($key)}
$proc=$null
try{
 $env:DOTNET_ENVIRONMENT='Development';$env:ASPNETCORE_ENVIRONMENT='Development';$env:DepartmentRequests__Enabled='true'
 $env:DemoQuickLogin__Enabled='true'
 $env:CountShortages__Enabled=if($shortageSchema -eq '1'){'true'}else{'false'}
 $env:ConnectionStrings__DefaultConnection="Server=$Server;Database=$Database;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
 $env:LotIntegration__EnableDocumentLotHttp='false';$env:LotIntegration__EnableReturnLotDraftHttp='false'
 $url="http://127.0.0.1:$Port"
 $proc=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @($dll,'--urls',$url) -WorkingDirectory $working -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run 'web.log') -RedirectStandardError (Join-Path $run 'web.err')
 [ordered]@{ProcessId=$proc.Id;StartedUtc=$proc.StartTime.ToUniversalTime().ToString('o');Url=$url;Database=$Database}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $run 'process.json') -Encoding utf8
 $ready=$false
 foreach($attempt in 1..30){if($proc.HasExited){break};try{$response=Invoke-WebRequest "$url/Account/Login" -TimeoutSec 2 -UseBasicParsing;if($response.StatusCode -eq 200){$ready=$true;break}}catch{Start-Sleep -Milliseconds 200}}
 if(-not $ready){throw 'QA web did not become ready.'}
 Write-Output "QA ready: $url | metadata: $(Join-Path $run 'process.json')"
}catch{if($proc -and -not $proc.HasExited){Stop-Process -Id $proc.Id};throw}
finally{foreach($key in $keys){if($null -eq $prior[$key]){Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue}else{[Environment]::SetEnvironmentVariable($key,$prior[$key])}}}
