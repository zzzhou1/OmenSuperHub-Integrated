param([int]$Seconds=300)
$ErrorActionPreference='Stop'
$exe=Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\Preview\OmenSuperHub.Preview.exe'
$out=Join-Path $PSScriptRoot ('preview-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
$dir=New-Item -Type Directory -Path $out
Copy-Item -LiteralPath $exe,"$exe.config" -Destination $out
$test=Join-Path $out 'OmenSuperHub.Preview.exe'
Get-FileHash -LiteralPath $test | Format-List | Out-File "$out\result.txt"
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class PreviewStats {
    [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr proc, int flag);
}
"@
$p=Start-Process -FilePath $test -WorkingDirectory $out -WindowStyle Hidden -PassThru
try {
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $p.PriorityClass='BelowNormal'
    do {
        Start-Sleep -Seconds 5
        $p.Refresh()
        if($p.HasExited){throw 'unexpected exit'}
        $s=[ordered]@{Seconds=[int]$watch.Elapsed.TotalSeconds; Responding=$p.Responding; CPUSeconds=[math]::Round($p.TotalProcessorTime.TotalSeconds,3);PrivateMiB=[math]::Round($p.PrivateMemorySize64/1MB,2);Handles=$p.HandleCount;GDI=[PreviewStats]::GetGuiResources($p.Handle,0);UserObjects=[PreviewStats]::GetGuiResources($p.Handle,1);Threads=$p.Threads.Count}
        [pscustomobject]$s | Export-Csv -Path "$out\samples.csv" -NoTypeInformation -Append
        if(!$p.Responding){throw 'hung preview'}
        if((Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id)")){throw 'preview started a child'}
    } while($watch.Elapsed.TotalSeconds -lt $Seconds)
    $data=Import-Csv "$out\samples.csv"
    $data | Select-Object -First 1 | Format-List | Out-File "$out\result.txt" -Append
    $data | Select-Object -Last 1 | Format-List | Out-File "$out\result.txt" -Append
    "PASS $($data.Count) checkpoints, no observed child or hang" | Out-File "$out\result.txt" -Append
    Get-Content "$out\result.txt"
} finally {
    if(!$p.HasExited -and $p.MainModule.FileName -eq $test){
        if(!$p.CloseMainWindow() -or !$p.WaitForExit(3000)){$p.Kill();$p.WaitForExit(3000) | Out-Null}
    }
    $p.Dispose()
}
