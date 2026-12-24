using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using HP.Omen.Core.Common.NVidiaApi;
using static HP.Omen.Core.Model.Device.Models.GraphicsSwitcherHelper;
using static OmenSuperHub.GpuAppManager;
using static OmenSuperHub.OmenHardware;

namespace OmenSuperHub {
  static partial class Program {
    static readonly object fanCommandLock = new object();
    static readonly object tppWriteLock = new object();
    static readonly object fpsWriteLock = new object();
    static int presetSwitchVersion;
    static int cpuWriteVersion;
    static int gpuWriteVersion;
    static int tppWriteVersion;
    static int fpsApplyVersion;
    static int fanCleanBusy;
    static int fanCleaningFlag;
    static volatile bool cleanCreekLegacyActive;
    static volatile bool cleanCreekAbortedByProtect;
    static Form activeCleanCreekForm;
    static string lastFpsWriteError;
    static int bootGfxModeCode = -1;
    static int pendingGfxModeCode = -1;
    static int trayUiSyncDepth;
    static event EventHandler ControlStateChanged;
    static IControlActions liveControlActions;
    static DeviceInfoSnapshot cachedDeviceInfo;
    static int cachedAdapterPower = -1;
    static string cachedCpuModel, cachedGpuModel;
    static string cachedOmenAppPathChecked;
    static bool cachedOmenAppAvailable;
    static Dictionary<string, string> cachedPresetSubtitles;
    static volatile bool presetSubtitlesDirty = true;

    internal static bool IsTrayUiSyncing => trayUiSyncDepth > 0;
    internal static bool IsFanCleaning => Volatile.Read(ref fanCleaningFlag) != 0;

    sealed class TrayUiSyncScope : IDisposable {
      bool disposed;
      public void Dispose() {
        if (disposed) return;
        disposed = true;
        if (trayUiSyncDepth > 0) trayUiSyncDepth--;
      }
    }

    internal static IDisposable BeginTrayUiSync() {
      trayUiSyncDepth++;
      return new TrayUiSyncScope();
    }

    static void SyncTraySlider(ToolStripTrackBar bar, ToolStripMenuItem label, int rawValue, Func<int, string> format = null) {
      if (bar == null) return;
      int clamped = Math.Max(bar.Minimum, Math.Min(bar.Maximum, rawValue));
      using (BeginTrayUiSync()) {
        bar.Value = clamped;
        if (label != null && format != null)
          label.Text = string.Format(Strings.CurrentSliderValueTemp, format(clamped));
      }
    }

    static void NotifyControlStateChanged() {
      presetSubtitlesDirty = true;
      var handler = ControlStateChanged;
      if (handler == null || monitorClosing) return;
      var ctx = uiContext;
      if (ctx != null) {
        try { ctx.Post(_ => { if (!monitorClosing) ControlStateChanged?.Invoke(null, EventArgs.Empty); }, null); }
        catch { }
      } else {
        try { handler(null, EventArgs.Empty); } catch { }
      }
    }

    static int GfxModeToCode(GraphicsSwitcherMode mode) {
      switch (mode) {
        case GraphicsSwitcherMode.Discrete: return 1;
        case GraphicsSwitcherMode.Optimus: return 2;
        case GraphicsSwitcherMode.UMAMode: return 3;
        default: return 0;
      }
    }

    static GraphicsSwitcherMode CodeToGfxMode(int code) {
      switch (code) {
        case 1: return GraphicsSwitcherMode.Discrete;
        case 2: return GraphicsSwitcherMode.Optimus;
        case 3: return GraphicsSwitcherMode.UMAMode;
        default: return GraphicsSwitcherMode.Hybrid;
      }
    }

    static string GfxModeRawName(GraphicsSwitcherMode mode) {
      switch (mode) {
        case GraphicsSwitcherMode.Discrete: return "Discrete";
        case GraphicsSwitcherMode.Optimus: return "NVIDIA Advanced Optimus";
        case GraphicsSwitcherMode.UMAMode: return "UMA";
        default: return "Hybrid";
      }
    }

    static string GfxModeFriendlyName(int code) {
      switch (code) {
        case 1: return "独显直连";
        case 2: return "Advanced Optimus";
        case 3: return "仅集显 (UMA)";
        case 0: return "混合模式";
        default: return "—";
      }
    }

    static ScreenOption[] BuildScreenOptions() {
      var screens = Screen.AllScreens
        .OrderBy(sc => sc.Primary ? 0 : 1)
        .ThenBy(sc => sc.Bounds.Left)
        .ToArray();
      var list = new ScreenOption[screens.Length];
      for (int i = 0; i < screens.Length; i++) {
        var sc = screens[i];
        string label = $"{Strings.FloatingScreen} {i + 1}" + (sc.Primary ? $"（{Strings.FloatingScreenPrimary}）" : "");
        list[i] = new ScreenOption { DeviceName = sc.DeviceName, Label = label, Primary = sc.Primary };
      }
      return list;
    }

    static FanControlMode ParseFanControlMode(out int manualRpm) {
      manualRpm = 0;
      if (string.IsNullOrEmpty(fanControl) || fanControl == "auto") return FanControlMode.Auto;
      if (fanControl.Contains("max")) return FanControlMode.Max;
      if (TryParseSuffixedInt(fanControl, " RPM", 0, 12000, out int rpm)) {
        manualRpm = rpm;
        return FanControlMode.Manual;
      }
      return FanControlMode.Auto;
    }

    static int? ParseCpuPowerWatts() {
      if (string.IsNullOrEmpty(cpuPower) || cpuPower == "null") return null;
      if (cpuPower == "max") return 254;
      if (TryParseSuffixedInt(cpuPower, " W", 5, 254, out int w)) return w;
      return null;
    }

    static int? ParseTppPowerWatts() {
      if (string.IsNullOrEmpty(tppPower) || tppPower == "null") return null;
      if (tppPower == "max") return 254;
      if (TryParseSuffixedInt(tppPower, " W", 20, 254, out int w)) return w;
      return null;
    }

    static bool GetCachedOmenKeyAppAvailable() {
      string p = omenKeyAppPath ?? "";
      if (string.Equals(cachedOmenAppPathChecked, p, StringComparison.Ordinal)) return cachedOmenAppAvailable;
      cachedOmenAppAvailable = IsOmenKeyAppTargetAvailable();
      cachedOmenAppPathChecked = p;
      return cachedOmenAppAvailable;
    }

    static void InvalidateOmenKeyAppCache() {
      cachedOmenAppPathChecked = null;
    }

    static void QueueMaxFrameRateWrite(int targetFps) {
      int ver = Interlocked.Increment(ref fpsApplyVersion);
      int capturedEpoch = Volatile.Read(ref powerEpoch);
      lastFpsWriteError = null;
      Task.Run(() => {
        string err = null;
        lock (fpsWriteLock) {
          if (monitorClosing || monitorSleeping || capturedEpoch != Volatile.Read(ref powerEpoch) || ver != Volatile.Read(ref fpsApplyVersion))
            return;
          try {
            NvApiWrapper.NVAPI_SetMaxFrameRate(targetFps);
          } catch (Exception ex) {
            err = "驱动写入限帧失败：" + ex.Message;
            Logger.Error("NVAPI_SetMaxFrameRate failed: " + ex.Message);
          }
        }
        if (ver == Volatile.Read(ref fpsApplyVersion)) {
          lastFpsWriteError = err;
          if (err != null) NotifyControlStateChanged();
        }
      });
    }

    static void CloseFanCleanIfOpen() {
      var f = activeCleanCreekForm;
      if (f == null || f.IsDisposed) return;
      try {
        if (f.InvokeRequired) {
          if (f.IsHandleCreated) f.BeginInvoke(new Action(() => { if (!f.IsDisposed) f.Close(); }));
        } else {
          f.Close();
        }
      } catch { }
    }

    // Synchronous idempotent hardware stop for Suspend / Shutdown paths (does not rely on UI message queue).
    static void AbortFanCleanForSuspendOrExit() {
      bool wasCleaning = false;
      lock (fanCommandLock) {
        if (Volatile.Read(ref fanCleaningFlag) != 0) {
          wasCleaning = true;
          if (cleanCreekLegacyActive) {
            try { SetLegacyCleanCreek(false); } catch { }
            cleanCreekLegacyActive = false;
          }
          try { SetMaxFanSpeedOff(); } catch { }
          Interlocked.Exchange(ref fanCleaningFlag, 0);
        }
      }
      if (wasCleaning) CloseFanCleanIfOpen();
    }

    // Called inside High-Temp Auto-Protect: stops CleanCreek hardware synchronously under fanCommandLock
    // BEFORE restoring Auto + Cool so there is zero unprotected handoff window.
    static void StopCleanCreekHardwareForProtectionLocked() {
      if (Volatile.Read(ref fanCleaningFlag) != 0) {
        cleanCreekAbortedByProtect = true;
        if (cleanCreekLegacyActive) {
          try { SetLegacyCleanCreek(false); } catch { }
          cleanCreekLegacyActive = false;
        }
        Interlocked.Exchange(ref fanCleaningFlag, 0);
      }
    }

    // ── Shared Live Actions (called by BOTH ControlCenter and Tray Menu) ──

    static CommandResult ApplyFanAutoShared() {
      if (IsFanCleaning) return CommandResult.Fail("正在执行风扇反转除尘，请先等待或停止除尘。");
      if (monitorSleeping || monitorClosing) return CommandResult.Fail("当前状态不可调整风扇。");
      if (!monitorCPU && !monitorGPU)
        return CommandResult.Fail("自动风扇需要至少开启 CPU 或 GPU 监控，请先在「系统与设置」开启监控。");
      lock (fanCommandLock) {
        fanControl = "auto";
        ClearCommandedFanLevel();
        SetMaxFanSpeedOff();
        fanControlTimer?.Change(0, 1000);
      }
      UpdateCheckedState("fanControlGroup", Strings.FanAuto);
      SaveConfig("FanControl");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyFanMaxShared() {
      if (IsFanCleaning) return CommandResult.Fail("正在执行风扇反转除尘，请先等待或停止除尘。");
      if (monitorSleeping || monitorClosing) return CommandResult.Fail("当前状态不可调整风扇。");
      lock (fanCommandLock) {
        fanControl = "max";
        ClearCommandedFanLevel();
        SetMaxFanSpeedOn();
        fanControlTimer?.Change(Timeout.Infinite, Timeout.Infinite);
      }
      UpdateCheckedState("fanControlGroup", Strings.FanMax);
      SaveConfig("FanControl");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyFanManualRpmShared(int rpm, bool persist = true) {
      if (IsFanCleaning) return CommandResult.Fail("正在执行风扇反转除尘，请先等待或停止除尘。");
      if (monitorSleeping || monitorClosing) return CommandResult.Fail("当前状态不可调整风扇。");
      int maxLevel = platformMaxFanSpeed > 0 ? (int)(platformMaxFanSpeed * 1.1 / 100) : 64;
      int level = Math.Max(0, Math.Min(maxLevel, (int)Math.Round(rpm / 100.0)));
      int actualRpm = level * 100;
      lock (fanCommandLock) {
        fanControl = actualRpm + " RPM";
        SetMaxFanSpeedOff();
        fanControlTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        if (TrySetFanLevel((byte)level, (byte)level, Is3FanNb))
          RecordCommandedFanLevel(level, level);
        else
          ClearCommandedFanLevel();
      }
      SyncTraySlider(fanTrackBar, fanValueLabel, level, v => $"{v * 100} RPM");
      UpdateCheckedState("fanControlGroup", Strings.SetFanSpeedSlider);
      if (persist) SaveConfig("FanControl");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyFanTableShared(string table, string expectedPreset = null, int? expectedPresetVersion = null, string expectedCurveId = null, bool enforceExpectedCurveId = false) {
      if (IsFanCleaning) return CommandResult.Fail("正在执行风扇反转除尘，请先等待或停止除尘。");
      if (monitorSleeping || monitorClosing) return CommandResult.Fail("当前状态不可切换风扇曲线。");
      if (expectedPreset != null && !string.Equals(currentPreset, expectedPreset, StringComparison.Ordinal))
        return CommandResult.Fail("当前预设已变更，本次切换已取消。");
      if (expectedPresetVersion.HasValue && Volatile.Read(ref presetSwitchVersion) != expectedPresetVersion.Value)
        return CommandResult.Fail("当前预设已变更，本次切换已取消。");

      string fileName, modeText;
      if (table == "silent") { fileName = "silent.txt"; modeText = Strings.FanSilentMode; }
      else if (table == "cool") { fileName = "cool.txt"; modeText = Strings.FanCoolMode; }
      else if (table == "custom") { fileName = "custom.txt"; modeText = Strings.FanCustomMode; }
      else return CommandResult.Fail("未知曲线模式。");

      // Step 1: Pure read-only validation of target original curve before mutating any persisted binding or registry key.
      if (!TryReadValidatedOriginalCurve(fileName, out FanCurveProfile loadedProfile, out bool needsLegacyMigration, out string readErr))
        return CommandResult.Fail(readErr ?? "无法加载目标原版曲线。");

      string slot = currentPreset;
      string oldFanTable = fanTable;
      CurveEntry oldActiveCurve = activeCurve;
      string oldCurveError = curveError;
      string oldOriginalCurveWarning = originalCurveWarning;

      // Step 2: Check persisted binding identity & unbind if bound.
      if (!TrySelectOriginalCurve(out string unbindErr, out string previousCurveId, expectedCurveId, enforceExpectedCurveId))
        return CommandResult.Fail(string.IsNullOrWhiteSpace(unbindErr) ? "无法解除当前曲线库绑定。" : "无法解除当前曲线库绑定：" + unbindErr);

      // Step 3: Persist FanTable to registry with explicit error checking & verified compensating rollback on failure (P1-05-B).
      if (!TrySaveFanTable(slot, table, out string regErr)) {
        fanTable = oldFanTable;
        originalCurveWarning = oldOriginalCurveWarning;
        if (!string.IsNullOrEmpty(previousCurveId)) {
          bool bindingRestored = TryRestoreCurveBindingCompensation(slot, previousCurveId, out string rbErr);
          if (bindingRestored) {
            activeCurve = oldActiveCurve;
            curveError = oldCurveError;
            NotifyControlStateChanged();
            return CommandResult.Fail("保存风扇曲线配置失败，已恢复原绑定：" + regErr);
          }
          activeCurve = null;
          curveError = "保存风扇曲线配置失败且原绑定未能恢复：" + rbErr;
          NotifyControlStateChanged();
          return CommandResult.Fail($"保存风扇曲线配置失败（{regErr}），且原曲线绑定未能恢复（{rbErr}）。");
        }
        activeCurve = oldActiveCurve;
        curveError = oldCurveError;
        NotifyControlStateChanged();
        return CommandResult.Fail("保存风扇曲线配置失败：" + regErr);
      }

      // Step 4: All persistence succeeded — activate in memory first, migrate legacy CSV atomically if needed, and update UI.
      fanTable = table;
      originalCurveWarning = null;
      LoadFanConfigFromProfile(loadedProfile);
      if (needsLegacyMigration)
        TryAtomicMigrateLegacyCurve(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, fileName), loadedProfile);
      UpdateCheckedState("fanTableGroup", modeText);
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyFanResponseShared(string sensitivity) {
      if (monitorSleeping || monitorClosing) return CommandResult.Fail("当前状态不可修改响应速度。");
      string label;
      switch (sensitivity) {
        case "realtime": tempSensitivity = "realtime"; respondSpeed = 1f; label = Strings.FanRespRealtime; break;
        case "high": tempSensitivity = "high"; respondSpeed = 0.4f; label = Strings.FanRespHigh; break;
        case "medium": tempSensitivity = "medium"; respondSpeed = 0.1f; label = Strings.FanRespMedium; break;
        case "low": tempSensitivity = "low"; respondSpeed = 0.04f; label = Strings.FanRespLow; break;
        default: return CommandResult.Fail("未知响应速度档位。");
      }
      UpdateCheckedState("tempSensitivityGroup", label);
      SaveConfig("TempSensitivity");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyAutoFanProtectShared(bool enabled) {
      if (monitorSleeping || monitorClosing) return CommandResult.Fail("当前状态不可修改高温保护。");
      autoFanProtect = enabled ? "on" : "off";
      UpdateCheckedState("autoFanProtectGroup", enabled ? Strings.FanAutoProtectOn : Strings.FanAutoProtectOff);
      SaveConfig("AutoFanProtect");
      NotifyControlStateChanged();
      return CommandResult.Success(enabled ? "高温自动保护已开启" : "高温自动保护已关闭（请留意手动转速与温度）");
    }

    static CommandResult StartFanCleanShared(IWin32Window owner) {
      if (!isFanCleanSupported && !isFanLegacyCleanSupported)
        return CommandResult.Fail("当前机型不支持风扇反转除尘。");
      if (platformSettings == null)
        return CommandResult.Fail("未读取到平台散热参数，暂不可执行除尘。");
      if (monitorSleeping || monitorClosing)
        return CommandResult.Fail("当前状态不可执行除尘。");
      // fanCleanBusy only prevents duplicate dialogs; auto-fan continues running normally until user confirms!
      if (Interlocked.CompareExchange(ref fanCleanBusy, 1, 0) != 0)
        return CommandResult.Fail("风扇反转除尘正在进行中或等待确认。");

      bool controlTaken = false;
      bool cleanedUp = false;
      bool restoreFailed = false;
      int capturedEpoch = Volatile.Read(ref powerEpoch);

      Action cleanup = () => {
        if (cleanedUp) return;
        cleanedUp = true;
        try {
          if (controlTaken) {
            bool legacyStopFailed = false;
            lock (fanCommandLock) {
              if (cleanCreekLegacyActive) {
                try {
                  if (!SetLegacyCleanCreek(false)) legacyStopFailed = true;
                } catch { legacyStopFailed = true; }
                cleanCreekLegacyActive = false;
              }
              Interlocked.Exchange(ref fanCleaningFlag, 0);
            }
            if (legacyStopFailed) Logger.Error("CleanCreek legacy stop returned false.");
            if (!cleanCreekAbortedByProtect && !monitorClosing && !monitorSleeping) {
              try {
                RestoreFanControl();
              } catch (Exception ex) {
                restoreFailed = true;
                Logger.Error("CleanCreek restore failed: " + ex.Message);
              }
            }
          }
        } finally {
          if (fanControlMenu != null) fanControlMenu.Enabled = true;
          activeCleanCreekForm = null;
          Interlocked.Exchange(ref fanCleaningFlag, 0);
          Interlocked.Exchange(ref fanCleanBusy, 0);
          NotifyControlStateChanged();
          TryReplayDeferredPowerAutoSwitch();
        }
      };

      try {
        var dialogOwner = owner ?? DialogOwner;
        if (StudioDialog.Show(dialogOwner, Strings.CleanCreekConfirmMessage, Strings.CleanCreekTitle,
            MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) {
          return CommandResult.Success("已取消风扇反转除尘");
        }

        // Re-check power session, sleep/shutdown, and thermal state AFTER user confirms.
        if (monitorSleeping || monitorClosing || capturedEpoch != Volatile.Read(ref powerEpoch)) {
          return CommandResult.Fail("系统电源状态已变化，已取消本次风扇反转除尘。");
        }
        int currentMaxCPUTemp = maxCPUTemp ?? 97;
        if (autoFanProtect == "on" && (monitorCPU || monitorGPU) && smoothedCPUTemp > currentMaxCPUTemp - 4) {
          return CommandResult.Fail("当前 CPU 温度接近保护上限，暂不建议执行反转除尘。");
        }

        cleanCreekAbortedByProtect = false;
        if (fanControlMenu != null) fanControlMenu.Enabled = false;

        int durationMs = platformSettings.CleanCreekDuration > 0 ? platformSettings.CleanCreekDuration : 30000;
        string startError = null;
        Action start = () => {
          lock (fanCommandLock) {
            controlTaken = true;
            Interlocked.Exchange(ref fanCleaningFlag, 1);
            SetMaxFanSpeedOff();
            fanControlTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            if (isFanCleanSupported) {
              if (!TrySetCleanCreekFanLevel(platformSettings.CleanCreekCpuFanSpeed, platformSettings.CleanCreekGpuFanSpeed, Is3FanNb))
                startError = "BIOS 反转除尘指令下发失败，已自动恢复原风扇控制。";
            } else {
              if (SetLegacyCleanCreek(true)) cleanCreekLegacyActive = true;
              else startError = "旧版反转除尘启动失败，已自动恢复原风扇控制。";
            }
          }
          NotifyControlStateChanged();
        };

        start();
        if (startError != null) {
          cleanup();
          return CommandResult.Fail(startError);
        }

        StartCleanCreekWithProgress(durationMs, Strings.CleanCreekTitle, null, cleanup, dialogOwner);
        if (restoreFailed)
          return CommandResult.Fail("除尘已结束，但恢复原风扇模式时发生异常，请手动切回自动调速。");
        return CommandResult.Success(cleanCreekAbortedByProtect
          ? "已因高温自动保护中止除尘并切回降温模式"
          : "风扇反转除尘已结束，已恢复原有风扇模式");
      } catch (Exception ex) {
        Logger.Error("StartFanCleanShared error: " + ex.Message);
        return CommandResult.Fail("风扇反转除尘执行失败：" + ex.Message);
      } finally {
        cleanup();
      }
    }

    static CommandResult ApplyCpuPowerShared(int? watts) {
      if (!isCPUPowerControlSupported) return CommandResult.Fail("当前设备不支持 CPU 功耗限制。");
      if (IsDbUnlockBusy || (performanceControlMenu != null && !performanceControlMenu.Enabled))
        return CommandResult.Fail("性能控制暂时锁定，请稍后再试。");
      Interlocked.Increment(ref cpuWriteVersion);
      lock (tppWriteLock) {
        if (watts.HasValue) {
          int v = Math.Max(10, Math.Min(254, watts.Value));
          cpuPower = v + " W";
          SetCpuPowerLimit((byte)v);
          SyncTraySlider(cpuPowerTrackBar, cpuPowerValueLabel, v, x => $"{x} W");
          UpdateCheckedState("cpuPowerGroup", Strings.SetCpuPowerSlider);
        } else {
          cpuPower = "null";
          UpdateCheckedState("cpuPowerGroup", Strings.NotSet);
        }
      }
      SaveConfig("CpuPower");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyTppPowerShared(int? watts) {
      if (platformSettings == null || !platformSettings.TppSupport)
        return CommandResult.Fail("当前设备不支持 TPP 联合功耗限制。");
      if (IsDbUnlockBusy || (performanceControlMenu != null && !performanceControlMenu.Enabled))
        return CommandResult.Fail("性能控制暂时锁定，请稍后再试。");

      // Increment independent tppWriteVersion BEFORE acquiring tppWriteLock so delayed TPP restore aborts without disturbing CPU/GPU restore.
      Interlocked.Increment(ref tppWriteVersion);
      lock (tppWriteLock) {
        if (watts.HasValue) {
          int v = Math.Max(20, Math.Min(254, watts.Value));
          tppPower = v + " W";
          SetConcurrentTdp((byte)v);
          SyncTraySlider(tppTrackBar, tppValueLabel, v, x => $"{x} W");
          UpdateCheckedState("tppPowerGroup", Strings.SetTppSlider);
        } else {
          tppPower = "null";
          UpdateCheckedState("tppPowerGroup", Strings.NotSet);
        }
      }
      SaveConfig("TppPower");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyMaxFrameRateShared(int fps) {
      if (!hasNVIDIAGpu) return CommandResult.Fail("未检测到 NVIDIA 独立显卡。");
      if (IsDbUnlockBusy || (performanceControlMenu != null && !performanceControlMenu.Enabled))
        return CommandResult.Fail("性能控制暂时锁定，请稍后再试。");
      EnsureFrameRateMap();
      if (fps < 0) {
        maxFrameRate = -1;
        QueueMaxFrameRateWrite(0);
        SyncTraySlider(maxFrameRateTrackBar, maxFrameRateValueLabel, FrameRateToIndex(0), v => { int f = IndexToFrameRate(v); return f > 0 ? $"{f} FPS" : Strings.Unlimited; });
        UpdateCheckedState("maxFrameRateGroup", Strings.NotSet);
      } else {
        int mapped = IndexToFrameRate(FrameRateToIndex(Math.Max(0, Math.Min(1000, fps))));
        maxFrameRate = mapped;
        QueueMaxFrameRateWrite(mapped);
        SyncTraySlider(maxFrameRateTrackBar, maxFrameRateValueLabel, FrameRateToIndex(mapped), v => { int f = IndexToFrameRate(v); return f > 0 ? $"{f} FPS" : Strings.Unlimited; });
        UpdateCheckedState("maxFrameRateGroup", Strings.SetMaxFrameRateSlider);
      }
      SaveConfig("MaxFrameRate");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyGpuPowerShared(bool tgp, bool ppab, string nextDState) {
      if (IsDbUnlockBusy || (performanceControlMenu != null && !performanceControlMenu.Enabled))
        return CommandResult.Fail("性能控制暂时锁定，请稍后再试。");
      Interlocked.Increment(ref gpuWriteVersion);
      lock (tppWriteLock) {
        tgpPower = tgp ? "on" : "off";
        ppabPower = ppab ? "on" : "off";
        dState = nextDState == "low" ? "low" : "normal";
        SetGpuPowerState(tgp, ppab, dState == "normal" ? 1 : 2);
      }
      UpdateCheckedState("tgpPowerGroup", tgp ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("ppabPowerGroup", ppab ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("dStateGroup", dState == "normal" ? Strings.Standard : Strings.LowPower);
      SaveConfig("TgpPower");
      SaveConfig("PpabPower");
      SaveConfig("DState");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyGfxModeShared(int code) {
      if (!hasNVIDIAGpu) return CommandResult.Fail("未检测到 NVIDIA 独立显卡。");
      if (IsDbUnlockBusy || (performanceControlMenu != null && !performanceControlMenu.Enabled))
        return CommandResult.Fail("性能控制暂时锁定，请稍后再试。");
      if (bootGfxModeCode < 0) bootGfxModeCode = GfxModeToCode(NvGraphicsMode);
      var target = CodeToGfxMode(code);
      string rawName = GfxModeRawName(target);
      if (SetGfxMode(target)) {
        NvGraphicsMode = target;
        int nextCode = GfxModeToCode(target);
        pendingGfxModeCode = nextCode != bootGfxModeCode ? nextCode : -1;
        UpdateCheckedState("graphicsModeGroup", rawName);
        NotifyControlStateChanged();
        return CommandResult.Success(Strings.GfxSwitchedTo(rawName), needReboot: pendingGfxModeCode >= 0);
      }
      SetGfxMode(NvGraphicsMode);
      return CommandResult.Fail(Strings.GfxUnsupported);
    }

    static CommandResult TriggerHotSwitchShared() {
      if (!supportHotSwitch || (NvGraphicsMode != GraphicsSwitcherMode.Optimus && NvGraphicsMode != GraphicsSwitcherMode.Hybrid))
        return CommandResult.Fail("当前显卡模式不支持 NVIDIA 热切换。");
      if (NvApiWrapper.NVAPI_SYS_UIControl(true) != 0)
        return CommandResult.Fail(Strings.DdsInitFail);
      return CommandResult.Success();
    }

    static CommandResult ApplyOmenKeyActionShared(string action) {
      if (!OmenKeyActions.IsKnown(action)) return CommandResult.Fail("未知 OMEN 键动作。");
      if (action == OmenKeyActions.App && !IsOmenKeyAppTargetAvailable()) {
        SelectOmenKeyApp();
        return CommandResult.Success("请先选择要启动的应用程序");
      }
      if (action == OmenKeyActions.Shortcut && string.IsNullOrWhiteSpace(omenKeyShortcut)) {
        SelectOmenKeyShortcut();
        return CommandResult.Success("请先录制要模拟的组合键");
      }
      ApplyOmenKeyAction(action, save: true);
      UpdateCheckedState("omenKeyGroup", GetOmenKeyActionMenuText(omenKey));
      return CommandResult.Success();
    }

    static CommandResult ApplyOmenKeyCandidateShared(string presetKey, bool enabled) {
      if (!SetOmenKeyPresetCandidate(presetKey, enabled))
        return CommandResult.Fail("至少需要保留一个参与切换的候选预设。");
      SaveConfig("OmenKeyPresetCandidates");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyClearOmenKeyAppShared() {
      omenKeyAppPath = "";
      omenKeyAppName = "";
      InvalidateOmenKeyAppCache();
      SaveConfig("OmenKeyAppPath");
      SaveConfig("OmenKeyAppName");
      if (omenKey == OmenKeyActions.App) {
        ApplyOmenKeyAction(OmenKeyActions.None);
        UpdateCheckedState("omenKeyGroup", Strings.OmenKeyNone);
      } else {
        NotifyControlStateChanged();
      }
      return CommandResult.Success("已清除 OMEN 键启动应用");
    }

    static CommandResult ApplyClearOmenKeyShortcutShared() {
      omenKeyShortcut = "";
      SaveConfig("OmenKeyShortcut");
      if (omenKey == OmenKeyActions.Shortcut) {
        ApplyOmenKeyAction(OmenKeyActions.None);
        UpdateCheckedState("omenKeyGroup", Strings.OmenKeyNone);
      } else {
        NotifyControlStateChanged();
      }
      return CommandResult.Success("已清除 OMEN 键组合键");
    }

    static CommandResult ApplyOverlayVisibleShared(bool visible) {
      if (phaseBusy || restartAfterRestore) return CommandResult.Fail("当前正在执行其他设置操作。");
      floatingBar = visible ? "on" : "off";
      if (visible) {
        ShowFloatingForm();
        UpdateCheckedState("floatingBarGroup", Strings.FloatingShow);
      } else {
        CloseFloatingForm();
        UpdateCheckedState("floatingBarGroup", Strings.FloatingHide);
      }
      SaveConfig("FloatingBar");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyOverlaySizeShared(int size) {
      int stepVal = Math.Max(6, Math.Min(18, (int)Math.Round(size / 4.0)));
      int clamped = stepVal * 4;
      textSize = clamped;
      SyncTraySlider(textSizeTrackBar, textSizeLabel, stepVal, v => $"{v * 4}");
      QueueRedraw();
      SaveConfig("FloatingBarSize");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyOverlayScreenShared(string deviceName) {
      floatingBarScreen = deviceName ?? "";
      if (floatingBar == "on") {
        CloseFloatingForm();
        ShowFloatingForm();
      }
      SaveConfig("FloatingBarScreen");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyOverlayCornerShared(string corner) {
      if (corner != "left" && corner != "right" && corner != "bottomLeft" && corner != "bottomRight")
        return CommandResult.Fail("无效浮窗位置。");
      floatingBarLoc = corner;
      SaveConfig("FloatingBarLoc");
      ShowFloatingForm();
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ResetOverlayPositionShared() {
      floatingBarScreen = "";
      floatingBarLoc = "right";
      SaveConfig("FloatingBarScreen");
      SaveConfig("FloatingBarLoc");
      if (floatingBar == "on") {
        CloseFloatingForm();
        ShowFloatingForm();
      }
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyRenamePresetShared(string slotKey, string newName) {
      if (!IsCustomPreset(slotKey)) return CommandResult.Fail("内置预设不支持重命名。");
      string trimmed = (newName ?? "").Trim();
      if (string.IsNullOrWhiteSpace(trimmed)) return CommandResult.Fail("预设名称不能为空。");
      bool duplicate = CustomPresetKeys.Any(k => k != slotKey && string.Equals(GetCustomPresetName(k), trimmed, StringComparison.Ordinal));
      if (duplicate) return CommandResult.Fail(Strings.RenamePresetError);
      customPresetNames[slotKey] = trimmed;
      var item = trayIcon?.ContextMenuStrip != null ? FindMenuItemByName(trayIcon.ContextMenuStrip.Items, slotKey) : null;
      if (item != null) item.Text = trimmed;
      SaveConfig(slotKey + "Name");
      if (currentPreset == slotKey) UpdateTrayIconText();
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyMonitorSourceShared(bool isCpu, bool enable) {
      if (!isCpu && !hasNVIDIAGpu) return CommandResult.Fail("未检测到 NVIDIA 独立显卡。");
      if (!enable) {
        bool otherOn = isCpu ? monitorGPU : monitorCPU;
        if (!otherOn && fanControl == "auto")
          return CommandResult.Fail(Strings.MonitorAutoFanWarning);
      }
      ToggleHardwareMonitor(isCpu, enable);
      UpdateCheckedState(isCpu ? "monitorCPUGroup" : "monitorGPUGroup",
        isCpu ? (monitorCPU ? Strings.MonitorCpuOn : Strings.MonitorCpuOff)
              : (monitorGPU ? Strings.MonitorGpuOn : Strings.MonitorGpuOff));
      RefreshMonitorDisplay();
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyMonitorFanShared(bool enable) {
      monitorFan = enable;
      UpdateCheckedState("monitorFanGroup", enable ? Strings.MonitorFanOn : Strings.MonitorFanOff);
      SaveConfig("MonitorFan");
      RefreshMonitorDisplay();
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyMonitorMetricShared(string metricKey, bool enable) {
      var spec = MonitorMetrics.FirstOrDefault(m => m.Key == metricKey);
      if (spec == null) return CommandResult.Fail("未知监控指标。");
      spec.Set(enable);
      SetMenuItemChecked(spec.Group, spec.Label(), enable);
      SaveConfig(spec.Key);
      RefreshMonitorDisplay();
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyRefreshRateShared(bool high) {
      monitorRefreshRate = high ? "high" : "low";
      int ms = high ? 250 : 1000;
      if (tooltipUpdateTimer != null) tooltipUpdateTimer.Interval = ms;
      SetMonitorInterval(ms);
      UpdateCheckedState("monitorRefreshGroup", high ? Strings.MonitorRefreshHigh : Strings.MonitorRefreshLow);
      SaveConfig("MonitorRefreshRate");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyTempDisplayShared(bool raw) {
      tempDisplayMode = raw ? "raw" : "smoothed";
      UpdateCheckedState("tempDisplayGroup", raw ? Strings.TempRaw : Strings.TempSmoothed);
      SaveConfig("TempDisplayMode");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyPublishingPausedShared(bool paused) {
      publishingPaused = paused;
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyAutoStartShared(bool enable) {
      autoStart = enable ? "on" : "off";
      Task.Run(() => { if (enable) AutoStartEnable(); else AutoStartDisable(); });
      UpdateCheckedState("autoStartGroup", enable ? Strings.Enable : Strings.Disable);
      SaveConfig("AutoStart");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static CommandResult ApplyTrayScrollSwitchShared(bool enable) {
      trayScrollSwitch = enable ? "on" : "off";
      SyncTrayScrollHook(delay: false);
      SaveConfig("TrayScrollSwitch");
      NotifyControlStateChanged();
      return CommandResult.Success(enable ? "已启用托盘滚轮切档" : "已关闭托盘滚轮切档并卸载全局鼠标钩子");
    }

    static CommandResult ApplyPowerAutoSwitchShared(bool enabled, string acPreset, string batteryPreset, int delaySec) {
      if (!IsCustomPreset(acPreset) || !IsCustomPreset(batteryPreset))
        return CommandResult.Fail("请选择有效的自定义预设。");
      bool hadPending;
      lock (powerAutoLock) { hadPending = pendingPowerAutoReq != null; }
      powerAutoSwitch = enabled ? "on" : "off";
      powerAcPreset = acPreset;
      powerBatteryPreset = batteryPreset;
      powerSwitchDelaySec = Math.Max(0, Math.Min(15, delaySec));
      if (!enabled) {
        CancelPendingPowerAutoSwitch(clearUnapplied: true);
      } else if (hadPending) {
        SchedulePowerAutoSwitch(powerOnline);
      }
      SaveConfig("PowerAutoSwitch");
      SaveConfig("PowerAcPreset");
      SaveConfig("PowerBatteryPreset");
      SaveConfig("PowerSwitchDelaySec");
      NotifyControlStateChanged();
      return CommandResult.Success(enabled
        ? $"已开启电源自动切档（插电→{GetPresetDisplayName(acPreset)} / 电池→{GetPresetDisplayName(batteryPreset)}）"
        : "已关闭插拔电源自动切换预设");
    }

    static void SnapshotActiveCurves(out FanCurvePoint[] cpuPoints, out FanCurvePoint[] gpuPoints) {
      lock (CPUTempFanMap) {
        cpuPoints = CopyCurveMapLocked(CPUTempFanMap);
        gpuPoints = CopyCurveMapLocked(GPUTempFanMap);
      }
    }

    static FanCurvePoint[] CopyCurveMapLocked(SortedDictionary<float, int> map) {
      if (map == null || map.Count == 0) return new FanCurvePoint[0];
      var list = new FanCurvePoint[map.Count];
      int i = 0;
      foreach (var kv in map) list[i++] = new FanCurvePoint((int)Math.Round(kv.Key), kv.Value);
      return list;
    }

    static CommandResult ApplyCustomIconShared(string mode) {
      if (mode == "custom") {
        if (!CheckCustomIcon()) return CommandResult.Fail(Strings.NoCustomIcon);
        customIcon = "custom";
        SetCustomIcon();
        UpdateCheckedState("customIconGroup", Strings.IconCustom);
      } else if (mode == "dynamic") {
        customIcon = "dynamic";
        lastDynamicTemp = int.MinValue;
        UpdateDynamicIcon();
        UpdateCheckedState("customIconGroup", Strings.IconDynamic);
      } else {
        customIcon = "original";
        lastDynamicTemp = int.MinValue;
        SetTrayIconOwned(Properties.Resources.smallfan, owned: false);
        UpdateCheckedState("customIconGroup", Strings.IconOriginal);
      }
      SaveConfig("CustomIcon");
      NotifyControlStateChanged();
      return CommandResult.Success();
    }

    static HotkeySummaryItem[] BuildHotkeySummary(out bool enabled, out int configuredCount) {
      enabled = false;
      configuredCount = 0;
      var settings = phaseStore?.Value?.Hotkeys;
      if (settings == null) return new HotkeySummaryItem[0];
      enabled = settings.Enabled;
      var bindings = settings.Bindings ?? new Dictionary<string, string>();
      foreach (var kv in bindings) {
        if (!string.IsNullOrWhiteSpace(kv.Value)) configuredCount++;
      }
      var items = new List<HotkeySummaryItem>();
      var pairs = new (string key, string label)[] {
        ("next", "下一预设"),
        ("toggle", "显示 / 隐藏浮窗"),
        ("history", "打开硬件历史"),
        ("PresetCustom1", GetPresetDisplayName("PresetCustom1")),
        ("PresetCustom2", GetPresetDisplayName("PresetCustom2")),
        ("PresetCustom3", GetPresetDisplayName("PresetCustom3")),
        ("PresetCustom4", GetPresetDisplayName("PresetCustom4")),
        ("PresetCustom5", GetPresetDisplayName("PresetCustom5"))
      };
      foreach (var p in pairs) {
        bindings.TryGetValue(p.key, out string bind);
        items.Add(new HotkeySummaryItem {
          Label = p.label,
          Binding = string.IsNullOrWhiteSpace(bind) ? "未设置" : bind
        });
      }
      return items.ToArray();
    }

    static string FormatPresetSubtitle(string presetName, string cpuPowerVal, string fanControlVal, string fanTableVal, string curveName) {
      string powerTag = null;
      if (!string.IsNullOrEmpty(cpuPowerVal) && cpuPowerVal != "null") {
        if (cpuPowerVal == "max") powerTag = "满血";
        else if (TryParseSuffixedInt(cpuPowerVal, " W", 5, 254, out int w)) powerTag = w + "W";
      }
      string fanTag;
      if (!string.IsNullOrEmpty(fanControlVal) && fanControlVal.Contains("max")) {
        fanTag = "狂暴";
      } else if (!string.IsNullOrEmpty(fanControlVal) && TryParseSuffixedInt(fanControlVal, " RPM", 0, 12000, out int rpm)) {
        fanTag = rpm + " RPM";
      } else if (!string.IsNullOrEmpty(curveName)) {
        fanTag = curveName.Trim();
        if (!string.IsNullOrEmpty(presetName) && fanTag.Length > presetName.Length && fanTag.StartsWith(presetName, StringComparison.Ordinal)) {
          string rest = fanTag.Substring(presetName.Length).TrimStart('·', ' ', '-', '/', '—');
          if (!string.IsNullOrEmpty(rest)) fanTag = rest;
        }
      } else {
        fanTag = fanTableVal == "silent" ? "静音" : fanTableVal == "custom" ? "自定义" : "降温";
      }
      return string.IsNullOrEmpty(powerTag) ? fanTag : $"{powerTag} · {fanTag}";
    }

    static Dictionary<string, string> GetCachedPresetSubtitles() {
      if (!presetSubtitlesDirty && cachedPresetSubtitles != null) return cachedPresetSubtitles;
      var map = new Dictionary<string, string>(CurveLibrary.Slots.Length);
      CurveLibrary lib = null;
      try { lib = ReadCurveLibraryFast(); } catch { }
      foreach (string slot in CurveLibrary.Slots) {
        string presetName = GetPresetDisplayName(slot);
        string cPower = "null", fCtrl = "auto", fTbl = "cool";
        string cName = null;
        if (slot == currentPreset) {
          cPower = cpuPower;
          fCtrl = fanControl;
          fTbl = fanTable;
          cName = activeCurveName;
        } else {
          try {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey($@"Software\OmenSuperHub\{slot}")) {
              if (key != null) {
                cPower = (string)key.GetValue("CpuPower", "null");
                fCtrl = (string)key.GetValue("FanControl", "auto");
                fTbl = (string)key.GetValue("FanTable", "cool");
              }
            }
          } catch { }
          try {
            string bid = lib?.Binding(slot);
            if (!string.IsNullOrEmpty(bid)) cName = lib.Find(bid)?.Name;
          } catch { }
        }
        map[slot] = FormatPresetSubtitle(presetName, cPower, fCtrl, fTbl, cName);
      }
      cachedPresetSubtitles = map;
      presetSubtitlesDirty = false;
      return map;
    }

    static IControlActions GetControlActions() {
      return liveControlActions ?? (liveControlActions = new LiveControlActions());
    }

    sealed class LiveControlActions : IControlActions, IControlDiagnostics {
      readonly ControlCapabilities caps;

      internal LiveControlActions() {
        EnsureFrameRateMap();
        if (hasNVIDIAGpu && bootGfxModeCode < 0) bootGfxModeCode = GfxModeToCode(NvGraphicsMode);

        var gfxList = new List<GfxModeOption>();
        if (hasNVIDIAGpu) {
          byte mask = 0;
          try { mask = GetSupportedGfxModes(); } catch { }
          if (mask != 0) {
            var specs = new (byte bit, GraphicsSwitcherMode mode, int code, string raw, string label, string desc, bool confirm)[] {
              (0x04, GraphicsSwitcherMode.Discrete, 1, "Discrete", "独显直连", "屏幕直连独显，游戏延迟更低、帧率更高（需重启生效）", false),
              (0x02, GraphicsSwitcherMode.Hybrid,   0, "Hybrid",   "混合模式", "集显输出并按需调用独显，日常兼顾性能与续航（需重启生效）", false),
              (0x08, GraphicsSwitcherMode.Optimus,  2, "NVIDIA Advanced Optimus", "Advanced Optimus", "支持免重启智能切换独显直连与混合输出", false),
              (0x01, GraphicsSwitcherMode.UMAMode,  3, "UMA",      "仅集显 (UMA)", "屏蔽独立显卡以获取最长续航（需重启生效，切回前不可用独显）", true)
            };
            foreach (var sp in specs) {
              if ((mask & sp.bit) != 0 || NvGraphicsMode == sp.mode) {
                gfxList.Add(new GfxModeOption {
                  Code = sp.code, RawName = sp.raw, Label = sp.label, Desc = sp.desc, ConfirmUma = sp.confirm
                });
              }
            }
          }
        }

        int maxRpm = platformMaxFanSpeed > 0 ? (int)(platformMaxFanSpeed * 1.1 / 100) * 100 : 6400;
        int cpuDef = (platformSettings != null && platformSettings.NbPL1UpperBoundPerformance > 0)
          ? Math.Max(10, Math.Min(254, platformSettings.NbPL1UpperBoundPerformance)) : 100;
        int tppDef = (platformSettings != null && platformSettings.TppMaxValue >= 20 && platformSettings.TppMaxValue <= 254)
          ? platformSettings.TppMaxValue : 100;
        int cleanDuration = (platformSettings != null && platformSettings.CleanCreekDuration > 0)
          ? platformSettings.CleanCreekDuration : 30000;

        caps = new ControlCapabilities {
          HasCpuPower = isCPUPowerControlSupported,
          CpuPowerMin = 10,
          CpuPowerMax = 254,
          CpuPowerDefault = cpuDef,
          HasTpp = platformSettings != null && platformSettings.TppSupport,
          TppMin = 20,
          TppMax = 254,
          TppDefault = tppDef,
          HasNvidiaGpu = hasNVIDIAGpu,
          HasHotSwitch = supportHotSwitch,
          GfxModes = gfxList.ToArray(),
          FrameRates = hasNVIDIAGpu ? BuildUniqueFrameRateMap() : new int[0],
          MaxFanRpm = Math.Max(2000, maxRpm),
          HasFanClean = isFanCleanSupported || isFanLegacyCleanSupported,
          FanCleanLegacy = !isFanCleanSupported && isFanLegacyCleanSupported,
          FanCleanDurationMs = cleanDuration
        };
      }

      public ControlCapabilities Capabilities => caps;

      public event EventHandler StateChanged {
        add => ControlStateChanged += value;
        remove => ControlStateChanged -= value;
      }

      public ControlSnapshot GetSnapshot() {
        var mode = ParseFanControlMode(out int manualRpm);
        int gfxCode = hasNVIDIAGpu && caps.GfxModes.Length > 0 ? GfxModeToCode(NvGraphicsMode) : -1;
        var availPresets = GetAvailablePresetKeys().Select(k => new PresetOption {
          Key = k,
          Name = GetPresetDisplayName(k),
          IsCustom = IsCustomPreset(k)
        }).ToArray();
        var hkSummary = BuildHotkeySummary(out bool hkEnabled, out int hkCount);
        SnapshotActiveCurves(out var activeCpuCurve, out var activeGpuCurve);
        ReadPersistedCurveBinding(currentPreset, out string persistedCurveId, out string persistedCurveName);
        string perfLockTip = IsDbUnlockBusy
          ? (string.IsNullOrEmpty(dbLockReason) ? Strings.UnavailableReasonTip(Volatile.Read(ref countDB) + 1) : dbLockReason)
          : ((performanceControlMenu != null && !performanceControlMenu.Enabled) ? performanceControlMenu.ToolTipText : null);

        return new ControlSnapshot {
          CurrentPreset = currentPreset,
          CurrentPresetName = GetCurrentPresetDisplayName(),
          IsCustomPreset = IsCustomPreset(currentPreset),
          PresetSwitchVersion = Volatile.Read(ref presetSwitchVersion),
          PresetNames = CurveLibrary.Slots.ToDictionary(k => k, GetPresetDisplayName),
          PresetSubtitles = GetCachedPresetSubtitles(),
          FanMode = mode,
          ManualRpm = manualRpm,
          FanTable = fanTable,
          ActiveCurveName = activeCurveName,
          PersistedCurveId = persistedCurveId,
          PersistedCurveName = persistedCurveName,
          CurveError = curveError ?? originalCurveWarning,
          FanResponse = string.IsNullOrEmpty(tempSensitivity) ? "high" : tempSensitivity,
          AutoFanProtect = autoFanProtect == "on",
          FanCleaning = IsFanCleaning,
          ActiveCpuCurve = activeCpuCurve,
          ActiveGpuCurve = activeGpuCurve,
          ControlCpuTemp = monitorCPU && cpuTempReady ? (double?)smoothedCPUTemp : null,
          ControlGpuTemp = monitorGPU && gpuTempReady ? (double?)smoothedGPUTemp : null,
          CpuPowerWatts = ParseCpuPowerWatts(),
          TppWatts = ParseTppPowerWatts(),
          MaxFrameRate = maxFrameRate,
          MaxFrameRateError = lastFpsWriteError,
          TgpOn = tgpPower == "on",
          PpabOn = ppabPower == "on",
          DState = dState == "low" ? "low" : "normal",
          GfxModeCode = gfxCode,
          GfxModeLabel = gfxCode >= 0 ? GfxModeFriendlyName(gfxCode) : "—",
          PendingGfxModeCode = pendingGfxModeCode,
          PendingGfxModeLabel = pendingGfxModeCode >= 0 ? GfxModeFriendlyName(pendingGfxModeCode) : null,
          CanHotSwitch = supportHotSwitch && (NvGraphicsMode == GraphicsSwitcherMode.Optimus || NvGraphicsMode == GraphicsSwitcherMode.Hybrid),
          PerfLockedReason = perfLockTip,
          OmenKeyAction = OmenKeyActions.IsKnown(omenKey) ? omenKey : OmenKeyActions.Default,
          OmenKeyCandidates = GetOmenKeyPresetCandidateKeysReadOnly().ToArray(),
          OmenKeyAvailablePresets = availPresets,
          OmenKeyAppName = GetOmenKeyAppDisplayName(),
          OmenKeyHasApp = GetCachedOmenKeyAppAvailable(),
          OmenKeyShortcutText = FormatOmenKeyShortcut(omenKeyShortcut),
          OmenKeyHasShortcut = !string.IsNullOrWhiteSpace(omenKeyShortcut),
          HotkeysEnabled = hkEnabled,
          HotkeysActive = hkEnabled && phaseKeys != null && phaseKeys.ActiveCount > 0,
          HotkeysError = hkEnabled && (phaseKeys == null || phaseKeys.ActiveCount == 0)
            ? (phaseKeys?.LastError ?? phaseStore?.Error) : null,
          HotkeysConfiguredCount = hkCount,
          HotkeySummary = hkSummary,
          OverlayVisible = floatingBar == "on",
          OverlaySize = Math.Max(24, Math.Min(72, textSize)),
          OverlayLoc = floatingBarLoc,
          OverlayScreen = floatingBarScreen ?? "",
          OverlayStyleKey = floatingBarBg,
          OverlayStyleName = MonitorOverlay.StyleName(floatingBarBg),
          Layout = phaseStore?.Value.For(currentPreset),
          Screens = BuildScreenOptions(),
          MonitorCpu = monitorCPU,
          MonitorGpu = monitorGPU,
          MonitorFan = monitorFan,
          ShowCpuTemp = showCPUTemp,
          ShowCpuPower = showCPUPower,
          ShowCpuFreq = showCPUFrequency,
          ShowGpuTemp = showGPUTemp,
          ShowGpuPower = showGPUPower,
          ShowGpuFreq = showGPUFrequency,
          RefreshHigh = monitorRefreshRate == "high",
          TempRaw = tempDisplayMode == "raw",
          PublishingPaused = publishingPaused,
          AutoStart = autoStart == "on",
          TrayScrollSwitch = trayScrollSwitch == "on",
          PowerAutoSwitch = powerAutoSwitch == "on",
          PowerAcPreset = powerAcPreset,
          PowerBatteryPreset = powerBatteryPreset,
          PowerSwitchDelaySec = powerSwitchDelaySec,
          IsPowerOnline = powerOnline,
          CustomIcon = customIcon ?? "original",
          Notices = phaseStore?.Value.ShowPreset == true,
          Reading = lastReading
        };
      }

      public DeviceInfoSnapshot GetDeviceInfo(bool forceRefresh) {
        if (cachedDeviceInfo != null && !forceRefresh) return cachedDeviceInfo;
        if (cachedCpuModel == null || forceRefresh) {
          try { cachedCpuModel = GetCpuModel(); } catch { cachedCpuModel = "未知"; }
        }
        if (hasNVIDIAGpu && (cachedGpuModel == null || forceRefresh)) {
          try { cachedGpuModel = GetGpuModelFromNvidiaSmi(); } catch { cachedGpuModel = "NVIDIA GPU"; }
        }
        if (cachedAdapterPower < 0 || forceRefresh) {
          try { cachedAdapterPower = GetAdapterPower(); } catch { cachedAdapterPower = 0; }
        }
        cachedDeviceInfo = new DeviceInfoSnapshot {
          Model = string.IsNullOrEmpty(deviceDisplayName) ? "HP OMEN" : deviceDisplayName,
          CpuModel = cachedCpuModel ?? "未知",
          GpuModel = hasNVIDIAGpu ? (cachedGpuModel ?? "NVIDIA GPU") : "集成显卡",
          BiosVersion = string.IsNullOrEmpty(biosVersion) ? "未知" : biosVersion,
          AdapterPower = cachedAdapterPower > 0 ? $"{cachedAdapterPower} W" : "未知",
          CpuTjMax = maxCPUTemp.HasValue ? $"{maxCPUTemp.Value} °C" : "—",
          GpuTjMax = maxGPUTemp.HasValue ? $"{maxGPUTemp.Value} °C" : "—",
          PawnIoState = string.IsNullOrEmpty(pawnIOState) ? "—" : pawnIOState
        };
        return cachedDeviceInfo;
      }

      public Task<DeviceInfoSnapshot> GetDeviceInfoAsync(bool forceRefresh, CancellationToken ct)
        => ReadDeviceInfoDiagnosticsAsync(forceRefresh, ct);

      public Task<SensorSnapshot> ReadSensorsAsync(CancellationToken ct)
        => ReadSensorsDiagnosticsAsync(ct);

      public Task<GpuAppsSnapshot> ReadGpuAppsAsync(CancellationToken ct)
        => ReadGpuAppsDiagnosticsAsync(ct);

      public Task<DisplayRouteSnapshot> ReadDisplayRouteAsync(CancellationToken ct)
        => ReadDisplayRouteDiagnosticsAsync(ct);

      public CommandResult SwitchPreset(string presetKey) {
        if (IsFanCleaning)
          return CommandResult.Fail("正在执行风扇反转除尘，暂不可切换预设。");
        if (phaseBusy || movingOverlay || monitorSleeping || monitorClosing)
          return CommandResult.Fail("当前状态暂不可切换预设。");
        if (presetKey == currentPreset) return CommandResult.Success();
        if (!IsPresetAvailable(presetKey)) return CommandResult.Fail("该预设当前不可用。");
        applyPresetLogic(presetKey);
        return CommandResult.Success();
      }

      public CommandResult RenamePreset(string slotKey, string newName) => ApplyRenamePresetShared(slotKey, newName);
      public CommandResult SetFanAuto() => ApplyFanAutoShared();
      public CommandResult SetFanMax() => ApplyFanMaxShared();
      public CommandResult SetFanManualRpm(int rpm) => ApplyFanManualRpmShared(rpm);
      public CommandResult SetFanTable(string table, string expectedPreset = null, int? expectedPresetVersion = null, string expectedCurveId = null) =>
        ApplyFanTableShared(table, expectedPreset, expectedPresetVersion, expectedCurveId, enforceExpectedCurveId: expectedPreset != null);
      public CommandResult SetFanResponse(string sensitivity) => ApplyFanResponseShared(sensitivity);
      public CommandResult SetAutoFanProtect(bool enabled) => ApplyAutoFanProtectShared(enabled);
      public CommandResult StartFanClean(IWin32Window owner) => StartFanCleanShared(owner);
      public CommandResult SetCpuPower(int? watts) => ApplyCpuPowerShared(watts);
      public CommandResult SetTppPower(int? watts) => ApplyTppPowerShared(watts);
      public CommandResult SetMaxFrameRate(int fps) => ApplyMaxFrameRateShared(fps);
      public CommandResult SetGpuPower(bool tgp, bool ppab, string dStateVal) => ApplyGpuPowerShared(tgp, ppab, dStateVal);
      public CommandResult SetGfxMode(int modeCode) => ApplyGfxModeShared(modeCode);
      public CommandResult TriggerHotSwitch() => TriggerHotSwitchShared();
      public CommandResult SetOmenKeyAction(string action) => ApplyOmenKeyActionShared(action);
      public CommandResult SetOmenKeyCandidate(string presetKey, bool enabled) => ApplyOmenKeyCandidateShared(presetKey, enabled);
      public void SelectOmenApp(bool uwp) { if (uwp) SelectOmenKeyUwpApp(); else SelectOmenKeyApp(); }
      public CommandResult ClearOmenApp() => ApplyClearOmenKeyAppShared();
      public void SelectOmenShortcut() => SelectOmenKeyShortcut();
      public CommandResult ClearOmenShortcut() => ApplyClearOmenKeyShortcutShared();
      public CommandResult SetHotkeysEnabled(bool enabled) => ApplyHotkeysEnabledShared(enabled);
      public CommandResult SetOverlayVisible(bool visible) => ApplyOverlayVisibleShared(visible);
      public CommandResult SetOverlaySize(int size) => ApplyOverlaySizeShared(size);
      public CommandResult SetOverlayScreen(string deviceName) => ApplyOverlayScreenShared(deviceName);
      public CommandResult SetOverlayCorner(string corner) => ApplyOverlayCornerShared(corner);
      public CommandResult ResetOverlayPosition() => ResetOverlayPositionShared();
      public CommandResult SetMonitorCpu(bool on) => ApplyMonitorSourceShared(true, on);
      public CommandResult SetMonitorGpu(bool on) => ApplyMonitorSourceShared(false, on);
      public CommandResult SetMonitorFan(bool on) => ApplyMonitorFanShared(on);
      public CommandResult SetMonitorMetric(string metricKey, bool on) => ApplyMonitorMetricShared(metricKey, on);
      public CommandResult SetRefreshHigh(bool high) => ApplyRefreshRateShared(high);
      public CommandResult SetTempRaw(bool raw) => ApplyTempDisplayShared(raw);
      public CommandResult SetPublishingPaused(bool paused) => ApplyPublishingPausedShared(paused);
      public CommandResult SetAutoStart(bool on) => ApplyAutoStartShared(on);
      public CommandResult SetTrayScrollSwitch(bool on) => ApplyTrayScrollSwitchShared(on);
      public CommandResult SetPowerAutoSwitch(bool enabled, string acPreset, string batteryPreset, int delaySec)
        => ApplyPowerAutoSwitchShared(enabled, acPreset, batteryPreset, delaySec);
      public CommandResult SetCustomIcon(string mode) => ApplyCustomIconShared(mode);
      public void OpenHelp() { HelpForm.Instance.Show(); HelpForm.Instance.Activate(); }
    }
  }
}
