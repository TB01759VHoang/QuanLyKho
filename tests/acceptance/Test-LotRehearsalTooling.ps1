[CmdletBinding()]
param([Parameter(Mandatory)][string]$WorkDirectory)
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Path $WorkDirectory -Force|Out-Null
$work=(Resolve-Path -LiteralPath $WorkDirectory).Path
$builder=Join-Path $PSScriptRoot 'Build-LotFoundationRehearsal.ps1'
$runner=Join-Path $PSScriptRoot 'Invoke-LotRehearsal.ps1'
$script:checks=0
$script:bundles=0
$script:sqlCalls=[Collections.Generic.List[object]]::new()
$script:mockMode='FailPreflight'
$global:LotRehearsalToolingState=@{Calls=$script:sqlCalls;Mode='FailPreflight';CurrentFolder=$null}
function Assert([bool]$Condition,[string]$Message){if(-not $Condition){throw $Message}}
function ExpectFailure([scriptblock]$Action,[string]$Pattern){
    try{& $Action|Out-Null}catch{if($_.Exception.Message -match $Pattern){return};throw}
    throw "Expected failure: $Pattern"
}
function Check([string]$Name,[scriptblock]$Action){& $Action; $script:checks++;Write-Output "PASS TOOLING $Name"}
function Bundle {
    $script:bundles++
    $folder=Join-Path $work ('case-'+$script:bundles)
    & $builder -Database ('QuanLyKho_Integration_Lots_Tooling_'+$script:bundles) -OutputDirectory $folder|Out-Null
    return $folder
}
function ChangeManifest([string]$Folder,[scriptblock]$Edit){
    $p=Join-Path $Folder 'manifest.json'
    $m=Get-Content -Raw -LiteralPath $p|ConvertFrom-Json
    & $Edit $m
    $m|ConvertTo-Json -Depth 6|Set-Content -LiteralPath $p -Encoding utf8
}
# This test deliberately substitutes sqlcmd. It tests runner guards, NOT SQL Server behavior.
function sqlcmd {
    $global:LotRehearsalToolingState.Calls.Add(@($args))
    if($global:LotRehearsalToolingState.Mode -eq 'NativeError'){
        Write-Error 'Synthetic native stderr: credentials unavailable.'
        $global:LASTEXITCODE=1
        return
    }
    if($global:LotRehearsalToolingState.Mode -eq 'FailPreflight'){
        $global:LASTEXITCODE=1
        Write-Output 'Synthetic tooling test: authentication unavailable.'
    }else{
        $global:LASTEXITCODE=0
        if($args -contains '-i'){
            $mode=$global:LotRehearsalToolingState.Mode
            $receipts=@('Synthetic tooling fixture only; SQL Server was not exercised.')
            if($mode -in @('CompleteReceipt','MissingOne','DuplicateReceipt','NoCompletion','FailedReceipt')){
                $ids=@(1..22|ForEach-Object {'LOT-DB-{0:D2}' -f $_})+
                    @(1..12|ForEach-Object {'LOT-VERIFY-{0:D2}' -f $_})+
                    @(1..3|ForEach-Object {'LOT-REHEARSAL-{0:D2}' -f $_})+@('LOT-FIXTURE')
                $receipts+=@($ids|Where-Object {$mode -ne 'MissingOne' -or $_ -ne 'LOT-VERIFY-12'}|ForEach-Object {"PASS $_ synthetic"})
                if($mode -eq 'DuplicateReceipt'){$receipts+='PASS LOT-DB-01 synthetic duplicate'}
                if($mode -eq 'FailedReceipt'){$receipts+='FAIL LOT-DB-01 synthetic failure'}
                if($mode -ne 'NoCompletion'){$receipts+='LOT-FOUNDATION-REHEARSAL-COMPLETE'}
            }
            if($mode -eq 'FailScript'){$global:LASTEXITCODE=1}
            Set-Content -LiteralPath (Join-Path $global:LotRehearsalToolingState.CurrentFolder 'lot-foundation-ssms.log') -Value $receipts
        }
    }
}
Check 'reject-invalid-database-name' {
    ExpectFailure {& $builder -Database 'WarehouseManagement_Detailed' -OutputDirectory (Join-Path $work 'forbidden')} 'validate|pattern'
    Assert (-not(Test-Path -LiteralPath (Join-Path $work 'forbidden'))) 'Invalid name created output.'
}
Check 'generated-script-and-input-hashes-match' {
    $folder=Bundle
    $m=Get-Content -Raw -LiteralPath (Join-Path $folder 'manifest.json')|ConvertFrom-Json
    Assert ($m.ScriptSHA256 -eq (Get-FileHash -LiteralPath $m.Script).Hash) 'Script hash mismatch.'
    Assert ($m.Inputs.Count -eq 5) 'Expected both migrations and three SQL test inputs.'
    $sql=Get-Content -Raw -LiteralPath $m.Script
    Assert (([regex]::Matches($sql,'CREATE OR ALTER PROCEDURE dbo.VerifyLotOpening')).Count -eq 2) 'Migration 013 must run twice.'
    Assert ($sql.Contains('RESTORE VERIFYONLY') -and $sql.Contains('LOT-FOUNDATION-REHEARSAL-COMPLETE')) 'Backup/restore receipt absent.'
    Assert ($sql.Contains('THROW 52950') -and $sql.IndexOf('THROW 52950') -lt $sql.IndexOf('BACKUP DATABASE')) 'Fresh connection guard must precede backup.'
}
Check 'reject-existing-output-without-overwrite' {
    $folder=Bundle
    $before=(Get-FileHash -LiteralPath (Join-Path $folder 'lot-foundation-rehearsal.sql')).Hash
    ExpectFailure {& $builder -Database 'QuanLyKho_Integration_Lots_Tooling_Repeat' -OutputDirectory $folder} 'fresh output directory'
    Assert ($before -eq (Get-FileHash -LiteralPath (Join-Path $folder 'lot-foundation-rehearsal.sql')).Hash) 'Existing script overwritten.'
}
Check 'reject-tampered-script-before-sql' {
    $folder=Bundle
    Add-Content -LiteralPath (Join-Path $folder 'lot-foundation-rehearsal.sql') -Value '-- changed'
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'script hash differs'
    Assert ($script:sqlCalls.Count -eq 0) 'Tampered script reached SQL.'
}
Check 'reject-input-outside-project-before-sql' {
    $folder=Bundle
    ChangeManifest $folder {param($m) $m.Inputs[0].Path='..\outside.sql'}
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'escapes project root'
    Assert ($script:sqlCalls.Count -eq 0) 'Escaping input reached SQL.'
}
Check 'reject-source-drift-before-sql' {
    $folder=Bundle
    ChangeManifest $folder {param($m) $m.Inputs[0].SHA256=('0'*64)}
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'Source changed'
    Assert ($script:sqlCalls.Count -eq 0) 'Stale source reached SQL.'
}
Check 'preserve-prior-execution-evidence' {
    $folder=Bundle
    Set-Content -LiteralPath (Join-Path $folder 'lot-foundation-ssms.log') -Value 'preserve prior receipt'
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'log already exists'
    Assert ($script:sqlCalls.Count -eq 0) 'Existing receipt reached SQL.'
}
Check 'failed-authentication-sends-only-read-preflight' {
    $folder=Bundle
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'authentication preflight failed'
    Assert ($script:sqlCalls.Count -eq 1) 'Expected exactly one read preflight.'
    Assert ($script:sqlCalls[0] -contains '-Q') 'Preflight was not a read query.'
    Assert (-not($script:sqlCalls[0] -contains '-i')) 'Migration script was submitted after failed auth.'
    Assert (-not(Test-Path -LiteralPath (Join-Path $folder 'result.json'))) 'Failed auth reported success.'
}
Check 'reject-success-exit-with-missing-test-receipts' {
    $script:currentFolder=Bundle
    $global:LotRehearsalToolingState.CurrentFolder=$script:currentFolder
    $global:LotRehearsalToolingState.Mode='EmptyReceipt'
    ExpectFailure {& $runner -EvidenceDirectory $script:currentFolder} 'Missing test receipt'
    Assert (-not(Test-Path -LiteralPath (Join-Path $script:currentFolder 'result.json'))) 'Missing receipts reported success.'
}
Check 'native-error-stream-preserves-preflight-failure-receipt' {
    $folder=Bundle
    $before=$script:sqlCalls.Count
    $global:LotRehearsalToolingState.Mode='NativeError'
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'authentication preflight failed'
    Assert ($script:sqlCalls.Count -eq $before+1) 'Failed preflight submitted the script.'
    $attempt=Get-Content -LiteralPath (Join-Path $folder 'attempt.json') -Raw|ConvertFrom-Json
    Assert ($attempt.Status -eq 'PreflightFailed' -and -not $attempt.ScriptSubmissionAttempted) 'Missing accurate failure receipt.'
    Assert (-not(Test-Path -LiteralPath (Join-Path $folder 'result.json'))) 'Native failure reported success.'
}
Check 'reject-missing-manifest-inputs-before-sql' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    ChangeManifest $folder {param($m) $m.Inputs=@()}
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'exactly the five required inputs'
    Assert ($script:sqlCalls.Count -eq $before) 'Empty input manifest reached SQL.'
}
Check 'reject-duplicate-manifest-input-before-sql' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    ChangeManifest $folder {param($m) $m.Inputs[4]=$m.Inputs[0]}
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'exactly the five required inputs'
    Assert ($script:sqlCalls.Count -eq $before) 'Duplicate manifest input reached SQL.'
}
Check 'reject-wrong-source-before-sql' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    ChangeManifest $folder {param($m) $m.SourceDatabase='WarehouseManagement_Detailed'}
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'Unexpected rehearsal source'
    Assert ($script:sqlCalls.Count -eq $before) 'Wrong source manifest reached SQL.'
}
Check 'reject-marker-without-replaying-or-overwriting' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    $marker=Join-Path $folder 'attempt.json'
    Set-Content -LiteralPath $marker -Value 'interrupted attempt; preserve even if JSON is incomplete'
    $hash=(Get-FileHash -LiteralPath $marker).Hash
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'Prior attempt evidence exists'
    Assert ($script:sqlCalls.Count -eq $before -and (Get-FileHash -LiteralPath $marker).Hash -eq $hash) 'Prior marker replayed or changed.'
}
Check 'reject-old-preflight-without-marker' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    Set-Content -LiteralPath (Join-Path $folder 'preflight-previous.log') -Value 'legacy evidence'
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'Prior attempt evidence exists'
    Assert ($script:sqlCalls.Count -eq $before) 'Legacy preflight bundle replayed.'
}
Check 'reject-second-run-after-failed-preflight' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    $global:LotRehearsalToolingState.Mode='FailPreflight'
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'authentication preflight failed'
    $hash=(Get-FileHash -LiteralPath (Join-Path $folder 'attempt.json')).Hash
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'Prior attempt evidence exists'
    Assert ($script:sqlCalls.Count -eq $before+1 -and (Get-FileHash -LiteralPath (Join-Path $folder 'attempt.json')).Hash -eq $hash) 'Failed run was replayed or changed.'
}
Check 'failed-script-retains-uncertain-submission-state' {
    $folder=Bundle;$before=$script:sqlCalls.Count
    $global:LotRehearsalToolingState.Mode='FailScript';$global:LotRehearsalToolingState.CurrentFolder=$folder
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'Rehearsal failed'
    $a=Get-Content -LiteralPath (Join-Path $folder 'attempt.json') -Raw|ConvertFrom-Json
    Assert ($script:sqlCalls.Count -eq $before+2 -and $a.Status -eq 'ExecutionFailed' -and $a.ScriptSubmissionAttempted -and $a.ScriptExitCode -eq 1) 'Lost uncertain database outcome.'
    Assert (-not(Test-Path -LiteralPath (Join-Path $folder 'result.json'))) 'Failed submission reported success.'
}
foreach($case in @(@('MissingOne','Missing test receipt'),@('DuplicateReceipt','Duplicate test receipt'),
    @('NoCompletion','completed backup/restore rehearsal receipt'),@('FailedReceipt','Failed test receipt'))){
    Check ('reject-'+$case[0]) {
        $folder=Bundle
        $global:LotRehearsalToolingState.Mode=$case[0];$global:LotRehearsalToolingState.CurrentFolder=$folder
        ExpectFailure {& $runner -EvidenceDirectory $folder} $case[1]
        $a=Get-Content -LiteralPath (Join-Path $folder 'attempt.json') -Raw|ConvertFrom-Json
        Assert ($a.Status -eq 'EvidenceFailed' -and $a.ScriptSubmissionAttempted) 'Incorrect evidence failure state.'
        Assert (-not(Test-Path -LiteralPath (Join-Path $folder 'result.json'))) 'Invalid receipts reported success.'
    }
}
Check 'complete-synthetic-receipts-produce-linked-result' {
    $folder=Bundle
    $global:LotRehearsalToolingState.Mode='CompleteReceipt';$global:LotRehearsalToolingState.CurrentFolder=$folder
    & $runner -EvidenceDirectory $folder|Out-Null
    $a=Get-Content -LiteralPath (Join-Path $folder 'attempt.json') -Raw|ConvertFrom-Json
    $r=Get-Content -LiteralPath (Join-Path $folder 'result.json') -Raw|ConvertFrom-Json
    Assert ($a.Status -eq 'Passed' -and $r.Checks -eq 38 -and $r.AttemptId -eq $a.AttemptId) 'Synthetic result not linked to attempt.'
    Assert ($r.EvidenceLogSHA256 -eq (Get-FileHash -LiteralPath (Join-Path $folder 'lot-foundation-ssms.log')).Hash) 'Synthetic log hash differs.'
    $before=$script:sqlCalls.Count
    ExpectFailure {& $runner -EvidenceDirectory $folder} 'log already exists'
    Assert ($script:sqlCalls.Count -eq $before) 'Completed bundle replayed.'
}
Write-Output "Tooling guards passed: $script:checks. SQL Server was not exercised by these tests."
$global:LASTEXITCODE=0
