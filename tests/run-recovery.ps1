$ErrorActionPreference='Stop'
Push-Location -LiteralPath (Split-Path $PSScriptRoot -Parent)
try {
    New-Item -ItemType Directory -Force tests\reader\bin | Out-Null
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:tests\reader\bin\ReaderRecovery.exe /r:System.Windows.Forms.dll tests\ReaderRecovery.cs
    if($LASTEXITCODE){throw 'test compile'}
    & .\tests\reader\bin\ReaderRecovery.exe "$pwd\artifacts\Release\OmenSuperHub.exe" *> tests\reader\recovery.log
    Get-Content tests\reader\recovery.log
    if($LASTEXITCODE){throw 'Recovery tests failed'}
} finally { Pop-Location }
