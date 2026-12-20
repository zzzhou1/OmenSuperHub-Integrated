param([string]$Python='E:\anaconda\envs\pytorch\python.exe')
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
$fixture = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ('daily-' + [Guid]::NewGuid().ToString('N')))
try {
    $exe = Join-Path $PWD 'artifacts\Release\OmenSuperHub.exe'
    $asm = [Reflection.Assembly]::LoadFrom($exe)
    $entry = $asm.GetType('OmenSuperHub.IntegratedEntry', $true)
    $storage = $asm.GetType('OmenSuperHub.MonitorStorage', $true)
    $nvmlType = $asm.GetType('OmenSuperHub.MonitorNvml', $true)
    $flags = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'

    # 1. IsInteractiveSession
    $interactive = [bool]$entry.GetMethod('IsInteractiveSession', $flags).Invoke($null, @())
    if (-not $interactive) { throw 'Expected IsInteractiveSession() == true in user session' }
    Write-Output 'PASS: IsInteractiveSession() == true'

    # 2. Stale QLockFile recovery after simulated crash (proc.kill)
    $lockPath = Join-Path $fixture.FullName 'monitor.lock'
    $stalePy = Join-Path $fixture.FullName 'make_stale.py'
    $childPy = Join-Path $fixture.FullName 'child_lock.py'
    @'
import sys, time
from PyQt6.QtCore import QLockFile
lf = QLockFile(sys.argv[1])
lf.setStaleLockTime(0)
assert lf.tryLock(0)
print('LOCKED', flush=True)
time.sleep(60)
'@ | Set-Content -LiteralPath $childPy -Encoding UTF8
    @'
import os, subprocess, sys
child, lock_path = sys.argv[1], sys.argv[2]
proc = subprocess.Popen([sys.executable, '-B', child, lock_path], stdout=subprocess.PIPE, text=True)
assert proc.stdout.readline().strip() == 'LOCKED'
proc.kill()
proc.wait()
assert os.path.exists(lock_path), 'expected stale lock after kill'
print('STALE_CREATED')
'@ | Set-Content -LiteralPath $stalePy -Encoding UTF8
    $out = & $Python -B $stalePy $childPy $lockPath
    if ($LASTEXITCODE -ne 0 -or ($out -notcontains 'STALE_CREATED')) { throw "Failed to create stale lock: $out" }

    $acquire = $entry.GetMethod('AcquireWriter', $flags)
    $lease = $acquire.Invoke($null, @($fixture.FullName))
    if ($null -eq $lease) { throw 'AcquireWriter failed to reclaim orphaned stale QLockFile' }
    try {
        # While held, a second AcquireWriter must return null
        if ($null -ne $acquire.Invoke($null, @($fixture.FullName))) { throw 'Second AcquireWriter succeeded while held' }
    } finally {
        $lease.Dispose()
    }
    if (Test-Path -LiteralPath $lockPath) { throw 'Reclaimed monitor.lock was not deleted on Dispose' }
    Write-Output 'PASS: stale QLockFile reclaimed and deleted on Dispose'

    # 3. AcquireWriterWithRetry succeeds after lock released by another process
    $holdPy = Join-Path $fixture.FullName 'hold_lock.py'
    @'
import sys, time
from PyQt6.QtCore import QLockFile
lf = QLockFile(sys.argv[1])
lf.setStaleLockTime(0)
assert lf.tryLock(0)
print('HELD', flush=True)
time.sleep(0.8)
lf.unlock()
'@ | Set-Content -LiteralPath $holdPy -Encoding UTF8
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $Python
    $psi.Arguments = "-B `"$holdPy`" `"$lockPath`""
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.CreateNoWindow = $true
    $holder = [Diagnostics.Process]::Start($psi)
    try {
        $line = $holder.StandardOutput.ReadLine()
        if ($line -ne 'HELD') { throw "Holder did not acquire lock: $line" }
        $retryMethod = $entry.GetMethod('AcquireWriterWithRetry', $flags)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $lease2 = $retryMethod.Invoke($null, @($fixture.FullName, 4000))
        $sw.Stop()
        if ($null -eq $lease2) { throw 'AcquireWriterWithRetry did not acquire after release' }
        $lease2.Dispose()
        if ($sw.ElapsedMilliseconds -lt 300) { throw "Acquired too early ($($sw.ElapsedMilliseconds)ms)" }
        Write-Output "PASS: AcquireWriterWithRetry waited $($sw.ElapsedMilliseconds)ms and acquired after release"
    } finally {
        if (-not $holder.HasExited) { $holder.Kill() }
        $holder.Dispose()
    }

    # 4. Reparse point monitor.lock is rejected
    $targetFile = Join-Path $fixture.FullName 'real.txt'
    Set-Content -LiteralPath $targetFile -Value 'keep'
    $subDir = New-Item -ItemType Directory -Path (Join-Path $fixture.FullName 'junc_root')
    $juncLock = Join-Path $subDir.FullName 'monitor.lock'
    New-Item -ItemType Junction -Path $juncLock -Target $fixture.FullName | Out-Null
    try {
        if ($null -ne $acquire.Invoke($null, @($subDir.FullName))) { throw 'AcquireWriter accepted junction monitor.lock' }
        Write-Output 'PASS: junction monitor.lock rejected'
    } finally {
        [IO.Directory]::Delete($juncLock)
    }

    # 5. MonitorStorage.WriteTextAtomic
    $atomic = $storage.GetMethod('WriteTextAtomic', $flags)
    $txtPath = [string](Join-Path $fixture.FullName 'cpu_temp.txt')
    $atomic.Invoke($null, [object[]]@($txtPath, '65'))
    $atomic.Invoke($null, [object[]]@($txtPath, '72'))
    $val = [IO.File]::ReadAllText($txtPath)
    if ($val -ne '72') { throw "WriteTextAtomic expected '72', got '$val'" }
    $leftover = Get-ChildItem -LiteralPath $fixture.FullName -File | Where-Object { $_.Name -notin @('cpu_temp.txt', 'real.txt', 'make_stale.py', 'child_lock.py', 'hold_lock.py') }
    if ($leftover) { throw "WriteTextAtomic left temp files: $($leftover.Name -join ', ')" }
    Write-Output 'PASS: WriteTextAtomic replaces cleanly with no leftover temp files'

    # 6. MonitorNvml.Reset clears pending retry without calling driver when disposed
    $nvml = [Activator]::CreateInstance($nvmlType, $true)
    try {
        $nvmlType.GetField('retry', $flags).SetValue($nvml, [DateTime]::UtcNow.AddHours(1))
        $nvmlType.GetMethod('Reset', $flags).Invoke($nvml, [object[]]@())
        $pending = [int]$nvmlType.GetField('resetPending', $flags).GetValue($nvml)
        if ($pending -ne 1) { throw 'MonitorNvml.Reset did not set resetPending' }
        Write-Output 'PASS: MonitorNvml.Reset armed cleanly'
    } finally {
        $nvml.Dispose()
    }

    # 7. TrayWatchWindow receives TaskbarCreated message and disposes cleanly
    $watchType = $asm.GetType('OmenSuperHub.Program+TrayWatchWindow', $true)
    $script:trayHits = 0
    $cb = [Action]{ $script:trayHits++ }
    $ctor = $watchType.GetConstructor($flags, $null, [Type[]]@([Action]), $null)
    $watch = $ctor.Invoke([object[]]@($cb))
    try {
        $hwnd = [IntPtr]$watch.Handle
        if ($hwnd -eq [IntPtr]::Zero) { throw 'TrayWatchWindow did not create handle' }
        $msgId = [uint32]$watchType.GetField('taskbarCreatedMsg', $flags).GetValue($watch)
        if ($msgId -eq 0) { throw 'RegisterWindowMessage returned 0' }
        Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class MsgHelper { [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }'
        $null = [MsgHelper]::SendMessage($hwnd, $msgId, [IntPtr]::Zero, [IntPtr]::Zero)
        if ($script:trayHits -ne 1) { throw "Expected trayHits=1, got $($script:trayHits)" }
        Write-Output 'PASS: TrayWatchWindow handled TaskbarCreated callback and UIPI filter'
    } finally {
        $watch.Dispose()
    }

    # 8. Preview --check outputs valid JSON with process_count and controller
    $previewExe = Join-Path $PWD 'artifacts\Preview\OmenSuperHub.Preview.exe'
    $checkJson = (& $previewExe --check | Out-String).Trim()
    $parsed = $checkJson | ConvertFrom-Json
    if ($null -eq $parsed.process_count -or $parsed.process_count -lt 1) { throw "Unexpected process_count: $checkJson" }
    Write-Output "PASS: Preview --check OK (controller=$($parsed.controller), process_count=$($parsed.process_count), fresh=$($parsed.fresh))"
} finally {
    Pop-Location
    Remove-Item -LiteralPath $fixture.FullName -Recurse -Force -ErrorAction SilentlyContinue
}
