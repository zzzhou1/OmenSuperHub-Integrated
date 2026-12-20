$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $dir=New-Item -Type Directory -Path (Join-Path $PSScriptRoot ('curves-'+[Guid]::NewGuid().ToString('N')))
    $siblingInstall = Join-Path (Split-Path $PWD -Parent) 'OmenSuperHub'
    foreach($name in 'silent','custom','cool') {
        $src = Join-Path $siblingInstall "$name.txt"
        $dst = Join-Path $dir.FullName "$name.txt"
        if (Test-Path -LiteralPath $src) {
            Copy-Item -LiteralPath $src -Destination $dst
        } else {
            @("40 1200","60 2400","80 4000","95 5200","---","40 1200","60 2400","80 4000","90 5000") | Set-Content -LiteralPath $dst -Encoding ASCII
        }
    }
    $exe=Join-Path $dir.FullName 'CurveCheck.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" tests\CurveCheck.cs
    if($LASTEXITCODE){throw 'curve test compile failed'}
    & $exe "$pwd\artifacts\Release\OmenSuperHub.exe" | Tee-Object -FilePath tests\curves.log
    if($LASTEXITCODE){throw 'curve test failed'}
} finally { Pop-Location }
