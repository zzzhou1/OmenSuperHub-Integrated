param(
    [string]$BackupDir,
    [switch]$SkipConfirm,
    [string]$TargetDir,
    [string]$MonitorDir,
    [string]$BackupBase
)
$ErrorActionPreference = 'Stop'
$ProjectRoot = $PSScriptRoot
$ParentRoot  = Split-Path $ProjectRoot -Parent
$PreviewExe  = Join-Path $ProjectRoot 'artifacts\Preview\OmenSuperHub.Preview.exe'
if ([string]::IsNullOrWhiteSpace($TargetDir))  { $TargetDir  = Join-Path $ParentRoot 'OmenSuperHub' }
if ([string]::IsNullOrWhiteSpace($MonitorDir)) { $MonitorDir = Join-Path $ParentRoot 'OmenMonitor' }
if ([string]::IsNullOrWhiteSpace($BackupBase)) { $BackupBase = Join-Path $ParentRoot 'backup' }
$TargetExe   = Join-Path $TargetDir 'OmenSuperHub.exe'
$TargetCfg   = Join-Path $TargetDir 'OmenSuperHub.exe.config'

function Write-Step([string]$msg) {
    Write-Host "[$(Get-Date -Format 'HH:mm:ss')] $msg" -ForegroundColor Cyan
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p  = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-OshProcesses {
    Get-CimInstance Win32_Process -Filter "Name='OmenSuperHub.exe'" -ErrorAction SilentlyContinue |
        Where-Object {
            (-not $_.ExecutablePath) -or
            [string]::Equals($_.ExecutablePath, $TargetExe, [StringComparison]::OrdinalIgnoreCase)
        }
}

Write-Host '========================================================' -ForegroundColor White
Write-Host '  OmenSuperHub · 回退到切换前旧版' -ForegroundColor White
Write-Host '========================================================' -ForegroundColor White

if ([string]::IsNullOrWhiteSpace($BackupDir)) {
    $latest = Get-ChildItem -LiteralPath $BackupBase -Directory -Filter 'OSH-Cutover-*' -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $latest) {
        throw "未在 $BackupBase 找到任何 OSH-Cutover-* 备份目录。"
    }
    $BackupDir = $latest.FullName
}

$bakExe = Join-Path $BackupDir 'OmenSuperHub.exe'
$bakCfg = Join-Path $BackupDir 'OmenSuperHub.exe.config'
$hadCfgFile = Join-Path $BackupDir 'had_config.txt'
$bakHashFile = Join-Path $BackupDir 'backup_hash.txt'
$tasksFile = Join-Path $BackupDir 'tasks.json'

if (-not (Test-Path -LiteralPath $bakExe)) {
    throw "备份文件不存在: $bakExe"
}

Write-Host "使用备份: $BackupDir"
Write-Host "说明    : 将保留你当前的 HKCU 预设、风扇曲线与 OmenMonitor 历史记录。"
Write-Host "          （如需手动还原旧预设/曲线，备份在 $BackupDir 下）"
Write-Host ''

if (-not (Test-IsAdmin)) {
    throw '需要管理员权限。请双击运行「回退到旧版.cmd」。'
}

if (-not $SkipConfirm) {
    $ans = Read-Host '确认回退到该备份？输入 Y 继续，其他键取消'
    if ($ans -notin @('Y', 'y')) {
        Write-Host '已取消。' -ForegroundColor Yellow
        exit 0
    }
}

Write-Step '1/4 停止当前 OmenSuperHub 进程 ...'
foreach ($op in @(Get-OshProcesses)) {
    Stop-Process -Id ([int]$op.ProcessId) -Force -ErrorAction SilentlyContinue
}
$sw = [Diagnostics.Stopwatch]::StartNew()
while ($sw.ElapsedMilliseconds -lt 8000 -and (@(Get-OshProcesses).Count -gt 0)) {
    Start-Sleep -Milliseconds 200
}
if (@(Get-OshProcesses).Count -gt 0) {
    throw '仍有 OmenSuperHub.exe 未能退出，请先在托盘手动退出后重试。'
}
foreach ($lf in @('monitor.pid', 'monitor.lock', 'stop.flag')) {
    $lp = Join-Path $MonitorDir $lf
    if (Test-Path -LiteralPath $lp) { Remove-Item -LiteralPath $lp -Force -ErrorAction SilentlyContinue }
}

Write-Step '2/4 恢复旧版 OmenSuperHub.exe 与配置状态 ...'
Copy-Item -LiteralPath $bakExe -Destination $TargetExe -Force
if (Test-Path -LiteralPath $bakHashFile) {
    $expected = (Get-Content -LiteralPath $bakHashFile -Raw).Trim()
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $TargetExe).Hash
    if ($expected -and $actual -ne $expected) {
        throw "回退后文件哈希不一致！期望 $expected，实际 $actual"
    }
    Write-Host "  已恢复 OmenSuperHub.exe（SHA-256: $actual）"
}
$hadCfg = $false
if (Test-Path -LiteralPath $hadCfgFile) {
    $hadCfg = ((Get-Content -LiteralPath $hadCfgFile -Raw).Trim() -eq 'true')
}
if ($hadCfg -and (Test-Path -LiteralPath $bakCfg)) {
    Copy-Item -LiteralPath $bakCfg -Destination $TargetCfg -Force
    Write-Host '  已恢复旧版 OmenSuperHub.exe.config'
} elseif (Test-Path -LiteralPath $TargetCfg) {
    Remove-Item -LiteralPath $TargetCfg -Force
    Write-Host '  已移除切换时新增的 OmenSuperHub.exe.config'
}

Write-Step '3/4 恢复计划任务启用状态 ...'
$restoreMonitor = $false
if (Test-Path -LiteralPath $tasksFile) {
    $records = Get-Content -LiteralPath $tasksFile -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($rec in $records) {
        if (-not $rec.Exists) { continue }
        $t = Get-ScheduledTask -TaskName $rec.TaskName -ErrorAction SilentlyContinue
        if (-not $t) { continue }
        if ($rec.Enabled) {
            Enable-ScheduledTask -TaskName $rec.TaskName | Out-Null
            Write-Host "  已启用任务: $($rec.TaskName)"
            if ($rec.TaskName -eq 'OmenMonitor') { $restoreMonitor = $true }
        } else {
            Disable-ScheduledTask -TaskName $rec.TaskName | Out-Null
            Write-Host "  保持禁用: $($rec.TaskName)"
        }
    }
}

Write-Step '4/4 重新启动旧版 OmenSuperHub 与 OmenMonitor ...'
Start-Process -FilePath $TargetExe -WorkingDirectory $TargetDir
Start-Sleep -Seconds 2
if ($restoreMonitor) {
    Start-ScheduledTask -TaskName 'OmenMonitor' -ErrorAction SilentlyContinue
}
Start-Sleep -Seconds 3
$oshCount = @(Get-OshProcesses).Count
Write-Host "  当前 OmenSuperHub.exe 进程数: $oshCount"
if (Test-Path -LiteralPath $PreviewExe) {
    $chk = (& $PreviewExe --check | Out-String).Trim()
    Write-Host "  当前 --check: $chk"
}
Write-Host ''
Write-Host '回退完成！' -ForegroundColor Green
