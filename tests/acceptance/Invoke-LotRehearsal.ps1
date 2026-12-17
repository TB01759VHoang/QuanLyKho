[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$Server='lpc:.\SQLEXPRESS'
)
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dir=(Resolve-Path -LiteralPath $EvidenceDirectory).Path
$manifest=Get-Content -Raw -LiteralPath (Join-Path $dir 'manifest.json')|ConvertFrom-Json
if($manifest.SourceDatabase -ne 'QuanLyKho_Integration_Demo'){throw 'Unexpected rehearsal source database.'}
if($manifest.Database -notmatch '^QuanLyKho_Integration_Lots_[A-Za-z0-9_]+$' -or
    $manifest.RecoveryDatabase -ne ($manifest.Database+'_Restore')){throw 'Invalid isolated rehearsal database scope.'}
$scriptPath=Join-Path $dir 'lot-foundation-rehearsal.sql'
$logPath=Join-Path $dir 'lot-foundation-ssms.log'
if($manifest.Script -ne $scriptPath -or $manifest.Log -ne $logPath){throw 'Manifest paths differ from the selected evidence directory.'}
if(-not $manifest.ScriptSHA256 -or (Get-FileHash -LiteralPath $scriptPath -Algorithm SHA256).Hash -ne $manifest.ScriptSHA256){throw 'Rehearsal script hash differs from its build manifest.'}
$requiredInputs=@('database\012_LotFoundation.sql','database\013_LotOpeningVerification.sql',
    'tests\acceptance\sql\lot-foundation-fixture.sql','tests\acceptance\sql\lot-foundation-tests.sql',
    'tests\acceptance\sql\lot-opening-verification-tests.sql')
if(@($manifest.Inputs).Count -ne $requiredInputs.Count){
    throw 'Manifest must contain exactly the five required inputs, without duplicates.'
}
foreach($inputFile in $manifest.Inputs){
    $full=[IO.Path]::GetFullPath((Join-Path $root $inputFile.Path))
    if(-not $full.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){
        throw 'Manifest input escapes project root.'
    }
    if((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -ne $inputFile.SHA256){throw "Source changed: $($inputFile.Path). Build a fresh rehearsal."}
}
if(@(Compare-Object $requiredInputs @($manifest.Inputs|ForEach-Object {$_.Path}) -CaseSensitive).Count -ne 0){
    throw 'Manifest must contain exactly the five required inputs, without duplicates.'
}
if(Test-Path -LiteralPath $logPath){throw 'A rehearsal log already exists. Inspect the previous database state; do not replay this script.'}
if(@(Get-ChildItem -LiteralPath $dir -File|Where-Object {
    $_.Name -match '^(attempt\.json|result\.json|runner-status\.(txt|json)|preflight-.*\.log|console-.*\.log)$'
}).Count){throw 'Prior attempt evidence exists. Preserve it, inspect database state and build a fresh rehearsal.'}
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$attemptPath=Join-Path $dir 'attempt.json'
$attempt=[ordered]@{AttemptId=[Guid]::NewGuid().ToString('D');Status='PreflightRunning';
    Database=$manifest.Database;RecoveryDatabase=$manifest.RecoveryDatabase;Server=$Server;
    StartedUtc=[DateTime]::UtcNow.ToString('o');UpdatedUtc=$null;ScriptSHA256=$manifest.ScriptSHA256;
    PreflightLog="preflight-$stamp.log";ConsoleLog=$null;PreflightExitCode=$null;ScriptExitCode=$null;
    ScriptSubmissionAttempted=$false;Error=$null}
# CreateNew also rejects two runners racing for the same bundle. Never remove this marker on failure.
$reservation=[IO.File]::Open($attemptPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try{
    $bytes=[Text.Encoding]::UTF8.GetBytes(($attempt|ConvertTo-Json -Depth 4))
    $reservation.Write($bytes,0,$bytes.Length)
}finally{$reservation.Dispose()}
function SaveAttempt {
    $attempt.UpdatedUtc=[DateTime]::UtcNow.ToString('o')
    [IO.File]::WriteAllText($attemptPath,($attempt|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
}
function InvokeRecordedSqlcmd([string[]]$SqlArguments,[string]$OutputPath){
    # Capture native stderr without letting the caller's Stop preference skip exit-code handling.
    $ErrorActionPreference='Continue'
    $PSNativeCommandUseErrorActionPreference=$false
    $null=Get-Command sqlcmd -ErrorAction Stop
    $global:LASTEXITCODE=0
    & sqlcmd @SqlArguments 2>&1|Tee-Object -FilePath $OutputPath -ErrorAction Stop|Out-Host
    return $LASTEXITCODE
}
try{
    $attempt.PreflightExitCode=InvokeRecordedSqlcmd @('-S',$Server,'-E','-C','-b','-l','5','-d','master','-Q',
        'SET NOCOUNT ON; SELECT @@SERVERNAME AS ServerName,ORIGINAL_LOGIN() AS LoginName;') (Join-Path $dir $attempt.PreflightLog)
    if($attempt.PreflightExitCode -ne 0){throw 'SQL authentication preflight failed. No backup, migration or test statement was sent.'}
    # Persist before submission: a crash from this point has an uncertain database outcome.
    $attempt.Status='ScriptSubmissionStarted';$attempt.ScriptSubmissionAttempted=$true
    $attempt.ConsoleLog="console-$stamp.log";SaveAttempt
    $attempt.ScriptExitCode=InvokeRecordedSqlcmd @('-S',$Server,'-E','-C','-b','-I','-f','65001','-d','master','-i',$scriptPath) (Join-Path $dir $attempt.ConsoleLog)
    if($attempt.ScriptExitCode -ne 0){throw 'Rehearsal failed. Preserve logs and inspect database state before further writes.'}
    $attempt.Status='VerifyingEvidence';SaveAttempt
    if(-not(Test-Path -LiteralPath $logPath)){throw 'Rehearsal did not produce its evidence log.'}
    $log=Get-Content -Raw -LiteralPath $logPath
    $required=@(1..22|ForEach-Object{'LOT-DB-{0:D2}' -f $_})+
        @(1..12|ForEach-Object{'LOT-VERIFY-{0:D2}' -f $_})+
        @(1..3|ForEach-Object{'LOT-REHEARSAL-{0:D2}' -f $_})+@('LOT-FIXTURE')
    foreach($case in $required){
        $count=[regex]::Matches($log,('(?m)^PASS '+[regex]::Escape($case)+'(?:\s|$)')).Count
        if($count -eq 0){throw "Missing test receipt: $case"}
        if($count -ne 1){throw "Duplicate test receipt: $case"}
    }
    if($log -match '(?m)^FAIL(?:\s|$)'){throw 'Failed test receipt in evidence log.'}
    if([regex]::Matches($log,'(?m)^LOT-FOUNDATION-REHEARSAL-COMPLETE\s*$').Count -ne 1){throw 'Missing or duplicate completed backup/restore rehearsal receipt.'}
    [pscustomobject]@{Status='Passed';AttemptId=$attempt.AttemptId;Database=$manifest.Database;RecoveryDatabase=$manifest.RecoveryDatabase;
        Checks=$required.Count;CompletedUtc=[DateTime]::UtcNow.ToString('o');ScriptSHA256=$manifest.ScriptSHA256;
        EvidenceLogSHA256=(Get-FileHash -LiteralPath $logPath -Algorithm SHA256).Hash}|
        ConvertTo-Json|Set-Content -LiteralPath (Join-Path $dir 'result.json') -Encoding utf8
    $attempt.Status='Passed';SaveAttempt
    Write-Output "Passed $($required.Count) checks and backup/restore rehearsal. Evidence: $dir"
}catch{
    $attempt.Error=$_.Exception.Message
    $attempt.Status=if(-not $attempt.ScriptSubmissionAttempted){'PreflightFailed'}elseif($attempt.Status -eq 'VerifyingEvidence'){'EvidenceFailed'}else{'ExecutionFailed'}
    SaveAttempt
    throw
}
