# One-machine TLS smoke test. Isolated SQL only, never binds public interfaces.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$QaJson,[Parameter(Mandatory)][string]$ReleaseFolder,[int]$Port=51943)
$ErrorActionPreference='Stop'
$qa=Get-Content -LiteralPath $QaJson -Raw | ConvertFrom-Json
if($qa.Database -cnotmatch '^QuanLyKho_Integration_Upgrade_[a-f0-9]{32}$' -or $qa.Database -cne ('QuanLyKho_Integration_Upgrade_'+$qa.RunId)){throw 'Require new QA copy'}
if($qa.ConnectionString -cne "Server=$($qa.Server);Database=$($qa.Database);Integrated Security=true;Encrypt=true;TrustServerCertificate=true"){throw 'QA connection mismatch'}
& sqlcmd -S $qa.Server -E -C -b -d $qa.Database -Q "IF NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='QLK.UpgradeRun' AND CONVERT(nvarchar(32),value)='$($qa.RunId)') THROW 53110,'Missing matching QA property',1;"
if($LASTEXITCODE -ne 0){throw 'Isolated QA copy required'}
if(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue){throw 'TLS port already in use'}
$web=(Resolve-Path -LiteralPath (Join-Path $ReleaseFolder 'web')).Path
$tmp=Join-Path $qa.Directory ('smoke-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
$certPath=Join-Path $tmp 'local.pfx'
$key=[Security.Cryptography.RSA]::Create(2048)
$csr=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost',$key,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
$hostNames=[Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
$hostNames.AddIpAddress([System.Net.IPAddress]::Loopback)
$csr.CertificateExtensions.Add($hostNames.Build())
$cert=$csr.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-2),[DateTimeOffset]::UtcNow.AddHours(1))
$pw=[guid]::NewGuid().ToString('N')
[IO.File]::WriteAllBytes($certPath,$cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx,$pw))
$base="https://127.0.0.1:$Port"
$variables=@{
    DOTNET_ENVIRONMENT='Staging'; ASPNETCORE_ENVIRONMENT='Staging'
    Kestrel__Certificates__Default__Path=$certPath; Kestrel__Certificates__Default__Password=$pw
    CountShortages__Enabled='true'; DepartmentRequests__Enabled='true'; DemoQuickLogin__Enabled='false'
    ConnectionStrings__DefaultConnection=$qa.ConnectionString
}
$old=@{}
foreach($name in $variables.Keys){$old[$name]=[Environment]::GetEnvironmentVariable($name);[Environment]::SetEnvironmentVariable($name,$variables[$name])}
try{
    foreach($scenario in 'ready','sql-unavailable'){
        if($scenario -eq 'sql-unavailable'){
            $env:ConnectionStrings__DefaultConnection=$qa.ConnectionString.Replace($qa.Database,($qa.Database+'_Missing'))+';Connect Timeout=2'
        }
        $process=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('QuanLyKho.dll','--urls',$base) -WorkingDirectory $web -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $tmp "$scenario.log") -RedirectStandardError (Join-Path $tmp "$scenario.err")
        try{
            $up=$false
            foreach($n in 1..35){
                if($process.HasExited){throw "Cannot start isolated host. See $tmp"}
                try{
                    $live=Invoke-WebRequest "$base/health/live" -TimeoutSec 3 -SkipCertificateCheck
                    if($live.StatusCode -eq 200){$up=$true;break}
                }catch{Start-Sleep -Milliseconds 200}
            }
            if(!$up){throw 'Host not live'}
            $expected=if($scenario -eq 'ready'){200}else{503}
            $ready=Invoke-WebRequest "$base/health/ready" -SkipCertificateCheck -SkipHttpErrorCheck
            if($ready.StatusCode -ne $expected -or $ready.Content.Length -gt 16){throw 'Readiness response mismatch'}
            if($scenario -eq 'ready'){
                $login=Invoke-WebRequest "$base/Account/Login" -SkipCertificateCheck
                $quick=Invoke-WebRequest "$base/DemoAccounts" -SkipCertificateCheck -SkipHttpErrorCheck
                if($login.StatusCode -ne 200 -or $login.Content -match 'data-demo-open' -or $quick.StatusCode -ne 404){throw 'Unexpected demo login availability'}
                if($env:QLK_TEST_PASSWORD){
                    foreach($account in 'admin','linh.ketoan'){
                        $page=Invoke-WebRequest "$base/Account/Login" -SessionVariable client -SkipCertificateCheck
                        $token=[Net.WebUtility]::HtmlDecode([regex]::Match($page.Content,'name="__RequestVerificationToken"[^>]*value="([^"]+)"').Groups[1].Value)
                        $body=@{UserName=$account;Password=$env:QLK_TEST_PASSWORD;__RequestVerificationToken=$token}
                        $response=Invoke-WebRequest "$base/Account/Login" -WebSession $client -Method Post -Body $body -SkipCertificateCheck
                        $sessionCookie=$client.Cookies.GetCookies([uri]$base)['QuanLyKho.Session']
                        if(!$sessionCookie.Secure -or !$sessionCookie.HttpOnly -or $response.BaseResponse.RequestMessage.RequestUri.AbsolutePath -eq '/Account/Login'){throw 'No secure authenticated session'}
                        $probe=Invoke-WebRequest "$base/Inventory/Balance" -WebSession $client -SkipCertificateCheck -SkipHttpErrorCheck
                        $path=$probe.BaseResponse.RequestMessage.RequestUri.AbsolutePath
                        if(($account -eq 'admin' -and ($probe.StatusCode -ne 200 -or $path -ne '/Inventory/Balance')) -or
                            ($account -ne 'admin' -and $path -ne '/Account/Denied')){throw 'HTTPS access scope mismatch'}
                    }
                    'PASS two local HTTPS password sessions with Secure HttpOnly cookies and scoped reports'
                }
            }
            "PASS TLS loopback, $scenario, live=200 ready=$expected"
        }finally{if(!$process.HasExited){$process.Kill();$process.WaitForExit()};$process.Dispose()}
    }
}finally{
    foreach($name in $old.Keys){
        if($null -eq $old[$name]){Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue}
        else{[Environment]::SetEnvironmentVariable($name,$old[$name])}
    }
    $cert.Dispose()
    $key.Dispose()
    [IO.File]::Delete($certPath)
}
