$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $fw="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    $compiler=Get-ChildItem .build\sdk\sdk\*\Roslyn\bincore\csc.dll | Select-Object -First 1
    $refs=@('mscorlib','System','System.Core','System.Windows.Forms','System.Drawing') | ForEach-Object {"/r:$fw\$_.dll"}
    & .\.build\sdk\dotnet.exe $compiler.FullName /nologo /nostdlib /out:tests\history\Recheck.exe @refs tests\history\Test.cs src\MonitorHistoryForm.cs
    if($LASTEXITCODE){throw 'history compile'}
    & .\tests\history\Recheck.exe *> tests\history\recheck.log
    Get-Content tests\history\recheck.log -Tail 16
    if($LASTEXITCODE){throw 'history test'}
} finally { Pop-Location }
