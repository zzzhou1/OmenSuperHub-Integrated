$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    New-Item -ItemType Directory -Path tests\reader\bin -Force | Out-Null
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:tests\reader\bin\BadFrame.exe /r:System.Windows.Forms.dll tests\BadFrame.cs
    if($LASTEXITCODE){throw 'compile'}
    & .\tests\reader\bin\BadFrame.exe "$pwd\artifacts\Release\OmenSuperHub.exe"
    if($LASTEXITCODE){throw 'bad frame test failed'}
} finally { Pop-Location }
