[CmdletBinding()]
param([switch]$PassThru)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$run=Join-Path $root ('output\releases\'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
$web=Join-Path $run 'web'
New-Item -Path $web -ItemType Directory | Out-Null
Push-Location $root
try{
    & dotnet publish QuanLyKho.csproj --no-restore -c Release -m:1 --nologo -p:UseAppHost=false -o $web | Out-Host
    if($LASTEXITCODE -ne 0){throw 'Publish failed'}
    $files=Get-ChildItem -LiteralPath $web -Recurse -File
    $excluded=$files | Where-Object { $_.Extension -in '.bak','.sql','.log','.ps1','.credential','.pfx','.pem','.key' -or $_.Name -match 'Development\.json|\.local\.json|^\.env' }
    if($excluded){throw "Unexpected release content $($excluded.Name)"}
    $config=Get-Content -LiteralPath (Join-Path $web 'appsettings.json') -Raw | ConvertFrom-Json
    if($config.DemoQuickLogin.Enabled -or $config.ConnectionStrings.DefaultConnection){throw 'Provide connection at runtime. No demo sign-in.'}
    $hashes=foreach($f in $files){[ordered]@{file=$f.FullName.Substring($web.Length+1);sha256=(Get-FileHash -LiteralPath $f.FullName).Hash}}
    $scripts=Get-ChildItem database -Filter '0*.sql' -File | Sort-Object Name | ForEach-Object { [ordered]@{file=$_.Name;sha256=(Get-FileHash -LiteralPath $_.FullName).Hash} }
    $source=git ls-files --cached --others --exclude-standard -- Controllers Data Models Views wwwroot Program.cs QuanLyKho.csproj appsettings.json | ForEach-Object {
        if(Test-Path -LiteralPath $_ -PathType Leaf){[ordered]@{file=$_;sha256=(Get-FileHash -LiteralPath $_).Hash}}
    }
    [ordered]@{utc=[datetime]::UtcNow.ToString('o');baseCommit=(git rev-parse HEAD);changes=@(git status --short);sdk=(dotnet --version);files=$hashes;source=$source;sqlInventory=$scripts;defaultFlags=[ordered]@{CountShortages=[bool]$config.CountShortages.Enabled;DepartmentRequests=[bool]$config.DepartmentRequests.Enabled;DemoQuickLogin=$false};environment='Production'} |
        ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $run 'release.json') -Encoding utf8
    Write-Host "Verified $($files.Count) files in $web"
    if($PassThru){Write-Output $web}
}finally{Pop-Location}
