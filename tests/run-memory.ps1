# Starts only hidden, time-limited probes inside a new isolated run folder.
param([ValidateRange(60,28800)][int]$Seconds=3600)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -lt 7){throw 'Run this test from PowerShell 7.'}
$homeDir=Split-Path $PSScriptRoot -Parent
$dir=New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('memory-'+(Get-Date -Format 'yyyyMMdd-HHmmss')))
$d=$dir.FullName
New-Item -Type Directory -Path "$d\preview","$d\bin" | Out-Null
Copy-Item "$homeDir\artifacts\Preview\*" -Destination "$d\preview"
Copy-Item "$homeDir\artifacts\Release\*" -Destination "$d\bin"
$parentRoot=Split-Path $homeDir -Parent
$baselineTargets=@("$d\*\*.exe")
foreach($cand in (Join-Path $parentRoot 'OmenSuperHub\OmenSuperHub.exe'), (Join-Path $parentRoot 'OmenMonitor\monitor.py')){
    if(Test-Path -LiteralPath $cand){$baselineTargets+=$cand}
}
Get-FileHash $baselineTargets | Select-Object Hash,Path | ConvertTo-Json | Set-Content -Encoding utf8 "$d\baseline.json"
$expectedRel  = (Get-FileHash "$homeDir\artifacts\Release\OmenSuperHub.exe").Hash
$expectedPrev = (Get-FileHash "$homeDir\artifacts\Preview\OmenSuperHub.Preview.exe").Hash
if((Get-FileHash "$d\bin\OmenSuperHub.exe").Hash -ne $expectedRel -or
   (Get-FileHash "$d\preview\OmenSuperHub.Preview.exe").Hash -ne $expectedPrev){
    throw 'Copied binary hash mismatch against current artifacts build.'
}
$probe=Join-Path $d 'bin\MemoryProbe.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$probe" /r:System.Drawing.dll /r:System.Windows.Forms.dll "$PSScriptRoot\MemoryProbe.cs"
if($LASTEXITCODE){throw 'Memory probe compile failed'}
Copy-Item "$PSScriptRoot\replay-source.csv" "$d\source.csv"
$p=Start-Process -FilePath $probe -ArgumentList "$Seconds" -WorkingDirectory "$d\bin" -RedirectStandardError "$d\probe.err" -RedirectStandardOutput "$d\probe.out" -WindowStyle Hidden -PassThru
$observer=Start-Process -FilePath "$PSHOME\pwsh.exe" -ArgumentList @('-NoProfile','-NonInteractive','-File',"$PSScriptRoot\ObservePreview.ps1",'-Run',$d,'-Seconds',"$Seconds") -WindowStyle Hidden -RedirectStandardError "$d\preview.err" -RedirectStandardOutput "$d\preview.out" -PassThru
[pscustomobject]@{Folder=$d; ProbePid=$p.Id; ObserverPid=$observer.Id; Seconds=$Seconds}
