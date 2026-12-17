[CmdletBinding()]
param([Parameter(Mandatory)][string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dir=(Resolve-Path -LiteralPath $EvidenceDirectory).Path
$manifest=Get-Content -LiteralPath (Join-Path $dir 'manifest.json') -Raw|ConvertFrom-Json
$scriptPath=Join-Path $dir 'stage-rehearsal.sql'
$stageLog=Join-Path $dir 'stage-ssms.log'
$binary=Join-Path $root 'tests\QuanLyKho.IntegrationTests\bin\Debug\net10.0\QuanLyKho.IntegrationTests.dll'
$appBinary=Join-Path $root 'bin\Debug\net10.0\QuanLyKho.dll'
if($manifest.Stage -ne 'ReceiptDraft' -or $manifest.Database -notmatch '^QuanLyKho_Integration_Lots_ReceiptDraft_[A-Za-z0-9_]+$' -or
    $manifest.SourceDatabase -ne 'QuanLyKho_Integration_Lots_20261201_Run05' -or
    $manifest.Server -ne 'DESKTOP-SSBCL5L\SQLEXPRESS'){
    throw 'Dedicated ReceiptDraft rehearsal scope and verified Run05 source required. No SQL sent.'
}
if($manifest.Script -ne $scriptPath -or $manifest.Log -ne $stageLog -or
    $manifest.ScriptSHA256 -notmatch '^[A-Fa-f0-9]{64}$' -or
    (Get-FileHash -LiteralPath $scriptPath).Hash -ne $manifest.ScriptSHA256){throw 'Stage script/path/hash differs. No SQL sent.'}
if(@($manifest.Inputs).Count -ne 1 -or $manifest.Inputs[0].Path -ne 'database\014_LotReceiptDrafts.sql' -or
    (Get-FileHash -LiteralPath (Join-Path $root $manifest.Inputs[0].Path)).Hash -ne $manifest.Inputs[0].SHA256){
    throw 'Stage migration inputs differ. No SQL sent.'
}
if($manifest.TestBinarySHA256 -notmatch '^[A-Fa-f0-9]{64}$' -or $manifest.AppBinarySHA256 -notmatch '^[A-Fa-f0-9]{64}$' -or
    (Get-FileHash -LiteralPath $binary).Hash -ne $manifest.TestBinarySHA256 -or
    (Get-FileHash -LiteralPath $appBinary).Hash -ne $manifest.AppBinarySHA256){throw 'Reviewed test/application binary hashes differ. No SQL sent.'}
if(@(Get-ChildItem -LiteralPath $dir -File|Where-Object {$_.Name -match '^(attempt\.json|result\.json|stage-ssms\.log|adapter-tests\.log|preflight\.log|stage-console\.log)$'}).Count){
    throw 'Prior attempt evidence exists; preserve it and inspect the trial database. No SQL sent.'
}
$attemptPath=Join-Path $dir 'attempt.json'
$attempt=[ordered]@{AttemptId=[Guid]::NewGuid().ToString('D');Method='WindowsConsole-Sqlcmd-Dotnet';Status='PreflightRunning';
    Database=$manifest.Database;SourceDatabase=$manifest.SourceDatabase;StartedUtc=[DateTime]::UtcNow.ToString('o');
    SqlScriptSubmissionAttempted=$false;AdapterTestsStarted=$false;Phase='Preflight';LastExitCode=$null;Error=$null}
$stream=[IO.File]::Open($attemptPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try{$bytes=[Text.Encoding]::UTF8.GetBytes(($attempt|ConvertTo-Json));$stream.Write($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
function SaveAttempt {[IO.File]::WriteAllText($attemptPath,($attempt|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))}
function InvokeLogged([string]$Executable,[string[]]$Arguments,[string]$Log){
    $ErrorActionPreference='Continue';$PSNativeCommandUseErrorActionPreference=$false
    $null=Get-Command $Executable -ErrorAction Stop
    $global:LASTEXITCODE=0
    & $Executable @Arguments 2>&1|Tee-Object -FilePath $Log -ErrorAction Stop|Out-Host
    return $LASTEXITCODE
}
$flags=@('QLK_LOT_UNIT_TESTS','QLK_LOT_DRAFT_SQL_TESTS','QLK_LOT_SUPPLIER_DRAFT_SQL_TESTS',
    'QLK_LOT_COUNT_DRAFT_SQL_TESTS','QLK_LOT_COUNT_APPROVAL_SQL_TESTS','QLK_LOT_COUNT_POST_SQL_TESTS',
    'QLK_LOT_TRANSFER_DRAFT_SQL_TESTS','QLK_LOT_TRANSFER_POST_SQL_TESTS','QLK_LOT_TRANSFER_RECEIVE_DRAFT_SQL_TESTS',
    'QLK_LOT_TRANSFER_RECEIVE_POST_SQL_TESTS','QLK_LOT_RECEIVE_HTTP_TESTS','QLK_LOT_RECEIVE_UI_TESTS','QLK_LOT_SOURCE_HTTP_TESTS',
    'ConnectionStrings__DefaultConnection')
$saved=@{};foreach($name in $flags){$saved[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
try{
    $attempt.LastExitCode=InvokeLogged 'sqlcmd' @('-S',$manifest.Server,'-E','-C','-b','-l','5','-d','master','-Q',
        'SET NOCOUNT ON; SELECT @@SERVERNAME AS ServerName, ORIGINAL_LOGIN() AS LoginName;') (Join-Path $dir 'preflight.log')
    if($attempt.LastExitCode -ne 0){throw 'Windows SQL authentication preflight failed; stage SQL and adapter tests were not submitted.'}
    $attempt.Phase='Stage';$attempt.Status='StageRunning';$attempt.SqlScriptSubmissionAttempted=$true;SaveAttempt
    $attempt.LastExitCode=InvokeLogged 'sqlcmd' @('-S',$manifest.Server,'-E','-C','-b','-I','-f','65001','-d','master','-i',$scriptPath) (Join-Path $dir 'stage-console.log')
    if($attempt.LastExitCode -ne 0){throw 'Stage SQL failed; inspect state and retain this attempt. Do not rerun.'}
    $log=Get-Content -LiteralPath $stageLog -Raw
    foreach($receipt in @('LOT-STAGE-COPY','LOT-014-PASS-1','LOT-014-PASS-2','LOT-014-SCHEMA','LOT-STAGE-CONSERVATION')){
        if([regex]::Matches($log,('(?m)^PASS '+[regex]::Escape($receipt)+'(?:\s|$)')).Count -ne 1){throw "Missing or duplicate stage receipt: $receipt"}
    }
    if([regex]::Matches($log,'(?m)^LOT-STAGE-ReceiptDraft-COMPLETE\s*$').Count -ne 1 -or $log -match '(?m)^FAIL |An error was encountered'){
        throw 'Stage completion evidence invalid.'
    }
    foreach($name in $flags){if($name -ne 'ConnectionStrings__DefaultConnection'){[Environment]::SetEnvironmentVariable($name,'0','Process')}}
    $env:QLK_LOT_DRAFT_SQL_TESTS='1'
    $env:ConnectionStrings__DefaultConnection="Server=$($manifest.Server);Database=$($manifest.Database);Integrated Security=True;Encrypt=False;TrustServerCertificate=True"
    $attempt.Phase='Adapter';$attempt.Status='AdapterRunning';$attempt.AdapterTestsStarted=$true;SaveAttempt
    $testLog=Join-Path $dir 'adapter-tests.log'
    $attempt.LastExitCode=InvokeLogged 'dotnet' @($binary) $testLog
    if($attempt.LastExitCode -ne 0){throw 'Receipt adapter SQL tests failed; retain logs and trial database.'}
    $tests=Get-Content -LiteralPath $testLog -Raw
    foreach($number in 1..11){if([regex]::Matches($tests,('(?m)^PASS LOT-DRAFT-SQL-{0:D2}(?:\s|$)' -f $number)).Count -ne 1){throw "Missing or duplicate adapter receipt: $number"}}
    if($tests -notmatch 'Draft SQL adapter tests: 11/11\.' -or $tests -match '(?m)^FAIL |Unhandled exception'){throw 'Adapter completion evidence invalid.'}
    [ordered]@{Status='Passed';AttemptId=$attempt.AttemptId;Method=$attempt.Method;Database=$manifest.Database;
        SqlSchemaAppliedTwice=$true;AdapterSqlChecks=11;ClaimsPrincipalsAreSynthetic=$true;RealSqlServerUsed=$true;
        CompletedUtc=[DateTime]::UtcNow.ToString('o');ScriptSHA256=$manifest.ScriptSHA256;TestBinarySHA256=$manifest.TestBinarySHA256;
        StageLogSHA256=(Get-FileHash -LiteralPath $stageLog).Hash;AdapterLogSHA256=(Get-FileHash -LiteralPath $testLog).Hash;
        FullAcceptanceOrGoalComplete=$false}|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $dir 'result.json') -Encoding utf8
    $attempt.Status='Passed';SaveAttempt
    Write-Output 'Receipt adapter verification passed: 11 real SQL service checks. This is not full T01-T11 or PO acceptance.'
    $global:LASTEXITCODE=0
}catch{
    $attempt.Status=if($attempt.Phase -eq 'Preflight'){'PreflightFailed'}elseif($attempt.Phase -eq 'Stage'){'StageFailed'}else{'AdapterFailed'}
    $attempt.Error=$_.Exception.Message;SaveAttempt
    throw
}finally{
    foreach($name in $flags){if($null -eq $saved[$name]){[Environment]::SetEnvironmentVariable($name,[NullString]::Value,'Process')}else{[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}}
}
