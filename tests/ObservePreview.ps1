param([string]$Run,[int]$Seconds=3600)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Run).Path
if((Split-Path $root -Parent) -ne $PSScriptRoot){throw 'unexpected run directory'}
$exe=Join-Path $root 'preview\OmenSuperHub.Preview.exe'
$ref=Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\Preview\OmenSuperHub.Preview.exe'
if((Test-Path -LiteralPath $ref) -and (Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath $ref).Hash){throw 'preview hash mismatch against artifacts\Preview'}
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class PreviewMemory {
    [DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr proc, int flags);
}
"@
$p=Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe -Parent) -WindowStyle Hidden -PassThru
try {
    $p.PriorityClass='BelowNormal'
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $next=5
    "$($p.Id) $(Get-Date -Format o)" | Set-Content "$root\preview.pid.txt"
    do {
        $ms=[int](1000*($next-$timer.Elapsed.TotalSeconds))
        if($ms -gt 0){Start-Sleep -Milliseconds $ms}
        $p.Refresh()
        if($p.HasExited){throw 'unexpected exit'}
        $s=[ordered]@{Time=Get-Date -Format o;Seconds=[math]::Round($timer.Elapsed.TotalSeconds,2);Responding=$p.Responding;CPUSeconds=[math]::Round($p.TotalProcessorTime.TotalSeconds,3);PrivateBytes=$p.PrivateMemorySize64;WorkingBytes=$p.WorkingSet64;Handles=$p.HandleCount;GDI=[PreviewMemory]::GetGuiResources($p.Handle,0);UserObjects=[PreviewMemory]::GetGuiResources($p.Handle,1);Threads=$p.Threads.Count}
        [pscustomobject]$s | Export-Csv -Path "$root\preview.csv" -Append
        if($p.PrivateMemorySize64 -gt 512MB -or $s.GDI -gt 1500 -or $s.Handles -gt 4000){throw 'resource guard'}
        if(Test-Path -LiteralPath "$root\stop.preview") {throw 'stopped by request'}
        $next=[math]::Min($Seconds,[int]([math]::Floor($timer.Elapsed.TotalSeconds/10)+1)*10)
    } while($timer.Elapsed.TotalSeconds -lt $Seconds)
    "Completed $(Get-Date -Format o)" | Set-Content "$root\preview.done"
} finally {
    if(!$p.HasExited -and $p.MainModule.FileName -eq $exe) {
        if(!$p.CloseMainWindow() -or !$p.WaitForExit(3000)){$p.Kill(); $null=$p.WaitForExit(3000)}
    }
    $p.Dispose()
}

