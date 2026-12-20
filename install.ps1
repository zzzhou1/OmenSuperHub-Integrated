param(
    [switch]$DryRun,
    [switch]$SkipConfirm,
    [switch]$ClearOverlay,
    [string]$TargetDir,
    [string]$MonitorDir,
    [string]$BackupBase
)
$ErrorActionPreference = 'Stop'
$ProjectRoot = $PSScriptRoot
$ParentRoot  = Split-Path $ProjectRoot -Parent
$SourceDir   = Join-Path $ProjectRoot 'artifacts\Release'
$SourceExe   = Join-Path $SourceDir 'OmenSuperHub.exe'
$SourceCfg   = Join-Path $SourceDir 'OmenSuperHub.exe.config'
$PreviewExe  = Join-Path $ProjectRoot 'artifacts\Preview\OmenSuperHub.Preview.exe'
if ([string]::IsNullOrWhiteSpace($TargetDir))  { $TargetDir  = Join-Path $ParentRoot 'OmenSuperHub' }
if ([string]::IsNullOrWhiteSpace($MonitorDir)) { $MonitorDir = Join-Path $ParentRoot 'OmenMonitor' }
if ([string]::IsNullOrWhiteSpace($BackupBase)) { $BackupBase = Join-Path $ParentRoot 'backup' }
$TargetExe   = Join-Path $TargetDir 'OmenSuperHub.exe'
$TargetCfg   = Join-Path $TargetDir 'OmenSuperHub.exe.config'
$PendingCurves = Join-Path $ProjectRoot 'pending-curves-45.json'
$Stamp       = Get-Date -Format 'yyyyMMdd-HHmmss'
$BackupDir   = Join-Path $BackupBase ("OSH-Cutover-$Stamp")
$ManagedTasks = @('OmenMonitor', 'OmenSuperHub_Logon', 'OmenSuperHub_Logon_Delayed', 'OmenSuperHub')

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

function Get-LegacyMonitorProcesses {
    $pids = New-Object 'System.Collections.Generic.HashSet[int]'
    $pidFile = Join-Path $MonitorDir 'monitor.pid'
    if (Test-Path -LiteralPath $pidFile) {
        try {
            $raw = (Get-Content -LiteralPath $pidFile -Raw -ErrorAction Stop).Trim()
            $parsed = 0
            if ([int]::TryParse($raw, [ref]$parsed)) {
                $proc = Get-Process -Id $parsed -ErrorAction SilentlyContinue
                if ($proc -and $proc.ProcessName -like 'python*') { $null = $pids.Add($parsed) }
            }
        } catch { }
    }
    $pyProcs = Get-CimInstance Win32_Process -Filter "Name LIKE 'python%.exe'" -ErrorAction SilentlyContinue
    foreach ($p in $pyProcs) {
        if ($p.CommandLine -and $p.CommandLine -match 'OmenMonitor\\monitor\.py') {
            $null = $pids.Add([int]$p.ProcessId)
        }
    }
    return @($pids)
}

Write-Host '========================================================' -ForegroundColor White
Write-Host '  OmenSuperHub 合并版 · 安全切换安装程序' -ForegroundColor White
Write-Host '========================================================' -ForegroundColor White

foreach ($req in @($SourceExe, $SourceCfg)) {
    if (-not (Test-Path -LiteralPath $req)) {
        throw "缺少必要文件: $req（请先运行 build.ps1 构建产物）"
    }
}

$srcExeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $SourceExe).Hash
$srcCfgHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $SourceCfg).Hash
$hasExisting = Test-Path -LiteralPath $TargetExe
$curExeHash = if ($hasExisting) { (Get-FileHash -Algorithm SHA256 -LiteralPath $TargetExe).Hash } else { '(全新安装)' }
$hadCfg     = Test-Path -LiteralPath $TargetCfg
$sameVersion = ($hasExisting -and ($srcExeHash -eq $curExeHash))

Write-Host "源程序  : $SourceExe"
Write-Host "源哈希  : $srcExeHash"
Write-Host "目标目录: $TargetDir"
Write-Host "现用哈希: $curExeHash$(if($sameVersion){' (与源版本一致)'})"
Write-Host "备份目录: $BackupDir"
Write-Host "当前用户: $env:USERDOMAIN\$env:USERNAME (管理员=$(Test-IsAdmin))"
Write-Host ''

if ($DryRun) {
    Write-Step '[预演模式] 检查计划任务与运行中进程（不做任何修改）...'
    foreach ($tn in $ManagedTasks) {
        $t = Get-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue
        if ($t) {
            Write-Host ("  任务 {0,-28} Enabled={1} State={2}" -f $tn, $t.Settings.Enabled, $t.State)
        } else {
            Write-Host ("  任务 {0,-28} (不存在或无权读取)" -f $tn)
        }
    }
    $osh = @(Get-OshProcesses)
    $mon = @(Get-LegacyMonitorProcesses)
    Write-Host "  运行中 OSH 进程数     : $($osh.Count)"
    Write-Host "  运行中 OmenMonitor PID: $(if($mon.Count){$mon -join ', '}else{'无'})"
    if (Test-Path -LiteralPath $PreviewExe) {
        $chk = (& $PreviewExe --check | Out-String).Trim()
        Write-Host "  当前 --check          : $chk"
    }
    if (Test-Path -LiteralPath $PendingCurves) {
        Write-Host "  待合入新曲线          : $PendingCurves (将在部署新版后一次性无损合入 FanCurves.json)"
    }
    Write-Step '[预演模式] 检查完成，未修改任何文件或任务。'
    exit 0
}

if (-not (Test-IsAdmin)) {
    throw '需要管理员权限。请双击运行「安装并切换.cmd」。'
}

if (-not $SkipConfirm) {
    Write-Host '将执行以下操作：' -ForegroundColor Yellow
    Write-Host '  1. 完整备份现用 OmenSuperHub.exe、风扇曲线、注册表和计划任务状态'
    Write-Host '  2. 禁用旧版 OmenMonitor 与 OmenSuperHub_Logon_Delayed 开机任务'
    Write-Host '  3. 停止旧版 OmenMonitor 与 OmenSuperHub（保留全部历史 CSV 与自定义预设）'
    Write-Host '  4. 复制新版 OmenSuperHub.exe 与 OmenSuperHub.exe.config 到目标目录'
    Write-Host '  5. 启动新版并验证进程配对与实时数据（失败时提示一键回退）'
    Write-Host ''
    $ans = Read-Host '确认开始切换？输入 Y 继续，其他键取消'
    if ($ans -notin @('Y', 'y')) {
        Write-Host '已取消，未做任何修改。' -ForegroundColor Yellow
        exit 0
    }
}

# 1. Backup
Write-Step "1/5 创建备份到 $BackupDir ..."
New-Item -ItemType Directory -Path $BackupDir, (Join-Path $BackupDir 'curves'), (Join-Path $BackupDir 'tasks') -Force | Out-Null
$LogFile = Join-Path $BackupDir 'cutover.log'
Start-Transcript -LiteralPath $LogFile -Append | Out-Null
$rollbackNeeded = $false

try {
    New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
    if ($hasExisting) {
        Copy-Item -LiteralPath $TargetExe -Destination (Join-Path $BackupDir 'OmenSuperHub.exe') -Force
    }
    if ($hadCfg) {
        Copy-Item -LiteralPath $TargetCfg -Destination (Join-Path $BackupDir 'OmenSuperHub.exe.config') -Force
    }
    Set-Content -LiteralPath (Join-Path $BackupDir 'had_config.txt') -Value ($hadCfg.ToString().ToLowerInvariant()) -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $BackupDir 'backup_hash.txt') -Value $curExeHash -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $BackupDir 'source_hash.txt') -Value $srcExeHash -Encoding ASCII

    foreach ($cf in @('silent.txt', 'custom.txt', 'cool.txt', 'FanCurves.json')) {
        $cp = Join-Path $TargetDir $cf
        if (Test-Path -LiteralPath $cp) {
            Copy-Item -LiteralPath $cp -Destination (Join-Path $BackupDir "curves\$cf") -Force
        }
    }

    $hasRegKey = Test-Path -LiteralPath 'HKCU:\Software\OmenSuperHub'
    if ($hasRegKey) {
        & reg.exe export 'HKCU\Software\OmenSuperHub' (Join-Path $BackupDir 'HKCU_OmenSuperHub.reg') /y | Out-Null
        if ($ClearOverlay -and ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath (Join-Path $BackupDir 'HKCU_OmenSuperHub.reg')))) {
            throw '未能备份当前用户的 OSH 设置，已中止切换。'
        }
    } elseif ($ClearOverlay) {
        Write-Host '  当前用户尚无 HKCU\Software\OmenSuperHub 注册表项，跳过导出。'
    }

    $taskRecords = @()
    foreach ($tn in $ManagedTasks) {
        $t = Get-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue
        if ($t) {
            $xml = Export-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue
            if ($xml) {
                [IO.File]::WriteAllText((Join-Path $BackupDir "tasks\$tn.xml"), $xml, [Text.UTF8Encoding]::new($true))
            }
            $taskRecords += [pscustomobject]@{
                TaskName = $tn
                Exists   = $true
                Enabled  = [bool]$t.Settings.Enabled
                State    = $t.State.ToString()
            }
        } else {
            $taskRecords += [pscustomobject]@{
                TaskName = $tn
                Exists   = $false
                Enabled  = $false
                State    = 'Missing'
            }
        }
    }
    $taskRecords | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $BackupDir 'tasks.json') -Encoding UTF8

    $localRollbackCmd = @"
@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -Verb RunAs -FilePath 'powershell.exe' -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-NoExit','-File','$ProjectRoot\rollback.ps1','-BackupDir','$BackupDir')"
"@
    [IO.File]::WriteAllText((Join-Path $BackupDir '一键回退到此备份.cmd'), $localRollbackCmd, [Text.UTF8Encoding]::new($false))
    Write-Host "  备份完成（旧哈希 $curExeHash）"

    # 2. Disable legacy / redundant tasks
    Write-Step '2/5 调整开机计划任务（保留备份，可随时还原）...'
    foreach ($tn in @('OmenMonitor', 'OmenSuperHub_Logon_Delayed')) {
        $t = Get-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue
        if ($t -and $t.Settings.Enabled) {
            Disable-ScheduledTask -TaskName $tn | Out-Null
            Write-Host "  已禁用任务: $tn"
        } elseif ($t) {
            Write-Host "  任务本已禁用: $tn"
        } else {
            Write-Host "  任务不存在，跳过: $tn"
        }
    }

    # Ensure OmenSuperHub_Logon has WorkingDirectory set
    $logonTask = Get-ScheduledTask -TaskName 'OmenSuperHub_Logon' -ErrorAction SilentlyContinue
    if ($logonTask -and $logonTask.Actions.Count -gt 0) {
        $act = $logonTask.Actions[0]
        if ([string]::IsNullOrWhiteSpace($act.WorkingDirectory)) {
            $newAct = New-ScheduledTaskAction -Execute $TargetExe -Argument $act.Arguments -WorkingDirectory $TargetDir
            Set-ScheduledTask -TaskName 'OmenSuperHub_Logon' -Action $newAct | Out-Null
            Write-Host "  已补充 OmenSuperHub_Logon 工作目录: $TargetDir"
        }
    }

    # 3. Stop legacy OmenMonitor & old OSH
    Write-Step '3/5 停止旧版 OmenMonitor 与 OmenSuperHub ...'
    $monPids = @(Get-LegacyMonitorProcesses)
    if ($monPids.Count -gt 0) {
        $stopFlag = Join-Path $MonitorDir 'stop.flag'
        [IO.File]::WriteAllText($stopFlag, "cutover $Stamp", [Text.UTF8Encoding]::new($false))
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.ElapsedMilliseconds -lt 5000 -and (@(Get-LegacyMonitorProcesses).Count -gt 0)) {
            Start-Sleep -Milliseconds 200
        }
        foreach ($mp in @(Get-LegacyMonitorProcesses)) {
            Write-Host "  OmenMonitor PID $mp 未在 5 秒内退出，执行终止..."
            Stop-Process -Id $mp -Force -ErrorAction SilentlyContinue
        }
        Start-Sleep -Milliseconds 500
        Remove-Item -LiteralPath $stopFlag -Force -ErrorAction SilentlyContinue
        Write-Host '  旧版 OmenMonitor 已停止。'
    } else {
        Write-Host '  未检测到运行中的旧版 OmenMonitor。'
    }

    $oshProcs = @(Get-OshProcesses)
    if ($oshProcs.Count -gt 0) {
        foreach ($op in $oshProcs) {
            Stop-Process -Id ([int]$op.ProcessId) -Force -ErrorAction SilentlyContinue
        }
        $sw = [Diagnostics.Stopwatch]::StartNew()
        while ($sw.ElapsedMilliseconds -lt 8000 -and (@(Get-OshProcesses).Count -gt 0)) {
            Start-Sleep -Milliseconds 200
        }
        $remain = @(Get-OshProcesses)
        if ($remain.Count -gt 0) {
            throw "仍有 OmenSuperHub.exe 进程未能退出: $(($remain | ForEach-Object {$_.ProcessId}) -join ', ')"
        }
        Write-Host '  旧版 OmenSuperHub 已停止。'
    } else {
        Write-Host '  未检测到运行中的 OmenSuperHub。'
    }

    # Remove orphaned pid/lock if any (only after processes are stopped)
    foreach ($lf in @('monitor.pid', 'monitor.lock')) {
        $lp = Join-Path $MonitorDir $lf
        if (Test-Path -LiteralPath $lp) {
            Remove-Item -LiteralPath $lp -Force -ErrorAction SilentlyContinue
        }
    }

    # 4. Deploy new binaries
    Write-Step '4/5 部署新版 OmenSuperHub.exe 与 OmenSuperHub.exe.config ...'
    $rollbackNeeded = $true
    Copy-Item -LiteralPath $SourceExe -Destination $TargetExe -Force
    Copy-Item -LiteralPath $SourceCfg -Destination $TargetCfg -Force
    $deployedExeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $TargetExe).Hash
    $deployedCfgHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $TargetCfg).Hash
    if ($deployedExeHash -ne $srcExeHash -or $deployedCfgHash -ne $srcCfgHash) {
        throw '部署后文件哈希校验不一致！'
    }
    Write-Host "  部署校验通过（SHA-256: $deployedExeHash）"

    # Merge one-time pending curves (4/5 presets) only after backup & new binary deployment.
    if (Test-Path -LiteralPath $PendingCurves) {
        $liveCurvesPath = Join-Path $TargetDir 'FanCurves.json'
        $seed = [IO.File]::ReadAllText($PendingCurves, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json
        if (Test-Path -LiteralPath $liveCurvesPath) {
            $doc = [IO.File]::ReadAllText($liveCurvesPath, [Text.UTF8Encoding]::new($false)) | ConvertFrom-Json
        } else {
            $doc = [pscustomobject]@{ Version = 1; Curves = @(); Bindings = [pscustomobject]@{} }
        }
        $curvesList = New-Object System.Collections.ArrayList
        foreach ($c in @($doc.Curves)) { if ($c) { [void]$curvesList.Add($c) } }
        $existingIds = @($curvesList | ForEach-Object { $_.Id })
        $existingNames = @($curvesList | ForEach-Object { $_.Name.ToLowerInvariant() })
        $addedCurves = 0
        foreach ($sc in @($seed.Curves)) {
            if (($existingIds -notcontains $sc.Id) -and ($existingNames -notcontains $sc.Name.ToLowerInvariant())) {
                [void]$curvesList.Add($sc)
                $existingIds += $sc.Id
                $existingNames += $sc.Name.ToLowerInvariant()
                $addedCurves++
            }
        }
        $bindingsMap = [ordered]@{}
        if ($doc.Bindings) {
            foreach ($prop in $doc.Bindings.PSObject.Properties) {
                $bindingsMap[$prop.Name] = $prop.Value
            }
        }
        $addedBindings = 0
        if ($seed.Bindings) {
            foreach ($prop in $seed.Bindings.PSObject.Properties) {
                if (-not $bindingsMap.Contains($prop.Name)) {
                    $targetId = $prop.Value
                    if ($existingIds -contains $targetId) {
                        $bindingsMap[$prop.Name] = $targetId
                        $addedBindings++
                    }
                }
            }
        }
        $merged = [ordered]@{
            Version  = 1
            Curves   = @($curvesList)
            Bindings = $bindingsMap
        }
        $mergedJson = $merged | ConvertTo-Json -Depth 6 -Compress
        $tmpCurves = Join-Path $TargetDir ("FanCurves.tmp." + [Guid]::NewGuid().ToString('N'))
        try {
            [IO.File]::WriteAllText($tmpCurves, $mergedJson, [Text.UTF8Encoding]::new($false))
            Move-Item -LiteralPath $tmpCurves -Destination $liveCurvesPath -Force
        } finally {
            if (Test-Path -LiteralPath $tmpCurves) { Remove-Item -LiteralPath $tmpCurves -Force -ErrorAction SilentlyContinue }
        }
        Move-Item -LiteralPath $PendingCurves -Destination (Join-Path $BackupDir 'applied-curves-45.json') -Force
        Write-Host "  已无损合入第 4/5 档专属风扇曲线（新增曲线 $addedCurves 条，新增绑定 $addedBindings 项）。"
    }

    # Apply this opt-in only after the original settings have been backed up.
    if ($ClearOverlay) {
        Set-ItemProperty -LiteralPath 'HKCU:\Software\OmenSuperHub' -Name 'IntegratedFloatingBarBg' -Value 'clear'
        Write-Host '  已将当前用户的浮窗设为清透单行亮字。'
    }

    # 5. Start and verify
    Write-Step '5/5 启动新版并等待自检（最多 25 秒）...'
    Start-Process -FilePath $TargetExe -WorkingDirectory $TargetDir

    $verified = $false
    $lastCheck = $null
    $lastCount = 0
    $lockHeld = $false
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 25000) {
        Start-Sleep -Milliseconds 1000
        $lastCount = @(Get-OshProcesses).Count
        $lockHeld = Test-Path -LiteralPath (Join-Path $MonitorDir 'monitor.lock')
        if (Test-Path -LiteralPath $PreviewExe) {
            $raw = (& $PreviewExe --check | Out-String).Trim()
            if ($raw) {
                try { $lastCheck = $raw | ConvertFrom-Json } catch { }
            }
        }
        if ($lastCount -eq 2 -and $lockHeld -and $lastCheck -and $lastCheck.controller -eq $true -and $lastCheck.fresh -eq $true) {
            $verified = $true
            break
        }
        Write-Host ("  等待中... ({0:0}s) 进程数={1}, 锁={2}, fresh={3}" -f $sw.Elapsed.TotalSeconds, $lastCount, $lockHeld, $(if($lastCheck){$lastCheck.fresh}else{'?'}))
    }

    if (-not $verified) {
        throw "启动自检未通过（进程数=$lastCount，锁=$lockHeld，check=$($lastCheck | ConvertTo-Json -Compress)）。"
    }

    $rollbackNeeded = $false
    Write-Host ''
    Write-Host '========================================================' -ForegroundColor Green
    Write-Host '  切换成功！新版 OmenSuperHub 合并版已接管运行' -ForegroundColor Green
    Write-Host '========================================================' -ForegroundColor Green
    Write-Host "  进程数    : $lastCount (1 主控 + 1 采集子进程)"
    Write-Host "  当前预设  : $($lastCheck.preset)"
    Write-Host "  实时快照  : CPU=$($lastCheck.osh_power.cpu_temp)°C $($lastCheck.osh_power.cpu_power)W | GPU=$($lastCheck.osh_power.gpu_temp)°C $($lastCheck.osh_power.gpu_power)W | FAN=$($lastCheck.osh_power.fan_rpm) RPM | RAM=$($lastCheck.ram)%"
    Write-Host "  数据延迟  : $($lastCheck.age_seconds) 秒"
    Write-Host "  备份路径  : $BackupDir"
    Write-Host ''
    Write-Host '建议现在顺手核对：' -ForegroundColor White
    Write-Host '  - 右上角透明悬浮窗是否正常显示且鼠标穿透'
    Write-Host '  - 左击托盘图标可打开「OSH 控制中心」，中击切换浮窗显隐，右击打开完整菜单'
    Write-Host '  - 动态壁纸 CPU/GPU/风扇读数是否继续更新'
    Write-Host '  - 如需回退，双击「回退到旧版.cmd」或备份目录中的「一键回退到此备份.cmd」'
} catch {
    Write-Host ''
    Write-Host "[错误] $($_.Exception.Message)" -ForegroundColor Red
    if ($rollbackNeeded) {
        Write-Host ''
        if ($hasExisting) {
            $rb = Read-Host '是否立即自动回退到切换前的旧版？输入 Y 立即回退，其他键保留现场'
            if ($rb -in @('Y', 'y')) {
                Stop-Transcript | Out-Null
                & (Join-Path $ProjectRoot 'rollback.ps1') -BackupDir $BackupDir -SkipConfirm -TargetDir $TargetDir -MonitorDir $MonitorDir -BackupBase $BackupBase
                exit 1
            }
        } else {
            Write-Host '首次安装未能完成自检，已停止操作；你可以检查报错后重试，或手动删除目标目录中的新文件。' -ForegroundColor Yellow
        }
    }
    Write-Host "备份保留在: $BackupDir" -ForegroundColor Yellow
    exit 1
} finally {
    try { Stop-Transcript | Out-Null } catch { }
}
