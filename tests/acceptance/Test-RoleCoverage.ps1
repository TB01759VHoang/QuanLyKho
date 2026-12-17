[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$RoleId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$RecallId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{32}$')][string]$BrowserId
)
$ErrorActionPreference='Stop'
$docs=Join-Path $PSScriptRoot '../../docs'
$cases=Import-Csv (Join-Path $docs 'TinhHuong_TheoVaiTro_20261214.csv')
$matrix=Get-Content (Join-Path $docs 'NghiemThu_81_TinhHuong.md') | Where-Object {$_ -match '^\| [ABC] \| '}
if($cases.Count -ne 81 -or $matrix.Count -ne 81 -or ($cases.'Mã'|Sort-Object -Unique).Count -ne 81){throw 'Expected 81 distinct scenarios'}
$roles=Get-Content (Join-Path $PSScriptRoot "out/upgrade-$RoleId/roles.log")
$lots=Get-Content (Join-Path $PSScriptRoot "out/upgrade-$RecallId/roles.log")
$browser=Get-Content (Join-Path $PSScriptRoot "out/roles-$BrowserId/browser.json") -Raw | ConvertFrom-Json
if($roles[-1] -ne 'PASS roles 252 checks' -or $lots[-1] -ne 'PASS recalls 8 checks'){throw 'Incomplete suites'}
if(!$browser.completed -or $browser.pageErrors.Count -gt 0){throw 'Browser checks incomplete'}
foreach($screen in 'edit-390','batch-1366','batch-390','split-390','report-390','receipts-390','supply-390'){
    $layout=@($browser.layouts|Where-Object name -EQ $screen)
    $audit=@($browser.axe|Where-Object name -EQ $screen)
    if($layout.Count -ne 1 -or $layout[0].overflow -ne 0 -or $audit.Count -ne 1 -or $audit[0].result.Count -ne 0){throw "Review $screen"}
}
$prior=$env:QLK_LOT_UNIT_TESTS
$env:QLK_LOT_UNIT_TESTS='1'
try {
    $offline=& dotnet (Join-Path $PSScriptRoot '../QuanLyKho.IntegrationTests/bin/Release/net10.0/QuanLyKho.IntegrationTests.dll')
    if($LASTEXITCODE -ne 0 -or !($offline -match '^PASS T09-FEFO-')){throw 'FEFO'}
} finally { $env:QLK_LOT_UNIT_TESTS=$prior }
foreach($case in $cases){
    $key=$case.'Mã'
    $prefix='| '+$case.'Ưu tiên'[0]+' | '+$key+' | '
    $row=@($matrix|Where-Object {$_.StartsWith($prefix)})
    if($row.Count -ne 1){throw "Priority or missing row $key"}
    $description=$row[0].Split('|')[4].Trim()
    $source=if($key -eq 'KK05'){$lots}else{$roles}
    $references=[regex]::Matches(([regex]::Match($description,'ROLE-\d{3}(?:–\d{3})?(?:(?:, | và )\d{3}(?:–\d{3})?)*')).Value,'(?<!\d)(\d{3})(?:–(\d{3}))?(?!\d)')
    if(!$references.Count -and $key -notin 'KK04','XK04'){throw "Missing evidence $key"}
    foreach($ref in $references){
        $first=[int]$ref.Groups[1].Value
        $last=if($ref.Groups[2].Success){[int]$ref.Groups[2].Value}else{$first}
        foreach($number in $first..$last){
            $pattern='^PASS ROLE-{0:000} ' -f $number
            if(!($source -match $pattern)){throw "Missing $pattern in $key"}
        }
    }
}
'PASS 81 scenario references, 252 role checks, 8 recall checks, FEFO and 7 browser audits'
