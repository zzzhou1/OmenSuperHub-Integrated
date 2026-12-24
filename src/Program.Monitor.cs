using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OmenSuperHub {
  static partial class Program {
    // Keep the existing wallpaper contract and the original 7-day CSV series.
    internal static readonly string MonitorRoot = ResolveMonitorRoot();

    static string ResolveMonitorRoot() {
      string envDir = Environment.GetEnvironmentVariable("OSH_MONITOR_DIR");
      if (!string.IsNullOrWhiteSpace(envDir)) return Path.GetFullPath(envDir);
      string baseDir = AppDomain.CurrentDomain.BaseDirectory;
      try {
        var parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent != null) return Path.Combine(parent.FullName, "OmenMonitor");
      } catch { }
      return Path.Combine(baseDir, "OmenMonitor");
    }
    static volatile MonitorSample.Frame lastFrame;
    static volatile MonitorSample lastReading;
    // In-memory 5-minute 1Hz ring buffer so Control Center opens with an instant full curve (zero CSV disk read).
    const int RecentRingCapacity = 320;
    static readonly object recentRingLock = new object();
    static readonly MonitorSample[] recentRing = new MonitorSample[RecentRingCapacity];
    static int recentRingHead, recentRingCount;

    static void PushRecentSample(MonitorSample sample) {
      if (sample == null || sample.Ts <= 0) return;
      lock (recentRingLock) {
        recentRing[recentRingHead] = sample;
        recentRingHead = (recentRingHead + 1) % RecentRingCapacity;
        if (recentRingCount < RecentRingCapacity) recentRingCount++;
      }
    }

    internal static List<MonitorSample> GetRecentMemorySamples(double now, int windowSeconds = 300) {
      var result = new List<MonitorSample>(Math.Min(RecentRingCapacity, windowSeconds + 4));
      double minTs = now - Math.Max(60, windowSeconds) - 2.0;
      double maxTs = now + 2.0;
      lock (recentRingLock) {
        int start = (recentRingHead - recentRingCount + RecentRingCapacity) % RecentRingCapacity;
        double prevTs = 0;
        for (int i = 0; i < recentRingCount; i++) {
          var s = recentRing[(start + i) % RecentRingCapacity];
          if (s == null || s.Ts < minTs || s.Ts > maxTs || s.Ts <= prevTs) continue;
          result.Add(s);
          prevTs = s.Ts;
        }
      }
      return result;
    }
    static MonitorStorage storage;
    static MonitorOverlay overlay;
    static MonitorHistoryForm historyWindow;
    static MonitorNvml fallbackPower;
    static Func<double?> fallbackPowerRead;
    static System.Threading.Timer writerTimer;
    static TrayWatchWindow trayWatch;
    static System.Windows.Forms.Timer trayEnsureTimer;
    static int trayEnsureChecks, trayEnsureReadds;
    static readonly Stopwatch monitorClock = Stopwatch.StartNew();
    static long lastFanRead = -10000, childStarted;
    static int sampling, redrawQueued;
    static volatile bool monitorClosing;
    static volatile bool publishingPaused;
    static readonly object samplingLock = new object();

    static void StartIntegratedMonitor() {
      storage = new MonitorStorage(MonitorRoot);
      fallbackPower = new MonitorNvml();
      fallbackPowerRead = fallbackPower.Read;
      writerTimer = new System.Threading.Timer(SampleMonitor, null, 1000, 1000);
      if (trayIcon != null && IntegratedEntry.IsInteractiveSession()) StartTrayWatch();
    }

    static void StopIntegratedMonitor() {
      monitorClosing = true;
      AbortFanCleanForSuspendOrExit();
      StopPhaseOne();
      writerTimer?.Dispose();
      StopTrayWatch();
      var sink = Interlocked.Exchange(ref storage, null);
      sink?.Dispose();
      if (Monitor.TryEnter(samplingLock, 100)) {
        try { fallbackPower?.Dispose(); } finally { Monitor.Exit(samplingLock); }
      }
      CloseFloatingForm();
      if (libraryDialog != null && !libraryDialog.IsDisposed) libraryDialog.Close();
      if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.Close();
      DisposeTrayIconResources();
      var icon = Interlocked.Exchange(ref trayIcon, null);
      if (icon != null) {
        try { icon.Visible = false; icon.Dispose(); } catch { }
      }
    }

    static int failedStarts;
    static int sensorStallRestarts;
    static long lastSensorStallRestartMs;
    static readonly object powerGate = new object();
    static volatile bool monitorSleeping;
    static int powerEpoch;

    // Never block a power notification on driver I/O. Invalidate queued work
    // from the old session, even if Windows only delivered the resume event.
    static void MonitorPowerChanged(PowerModes mode) {
      if (monitorClosing || (mode != PowerModes.Suspend && mode != PowerModes.Resume)) return;
      int epoch;
      lock (powerGate) {
        epoch = Interlocked.Increment(ref powerEpoch);
        monitorSleeping = true;
        InvalidateReadings();
        lastReading = null;
        InvalidateMeasuredFanLevels();
        Interlocked.Exchange(ref childStarted, monitorClock.ElapsedMilliseconds);
        if (mode == PowerModes.Resume) {
          fallbackPower?.Reset();
          Volatile.Write(ref sensorSilenceSinceMs, monitorClock.ElapsedMilliseconds);
          sensorStallRestarts = 0;
        } else if (mode == PowerModes.Suspend) {
          // Never leave DB unlock permanently stuck across system suspend; resume RestoreConfig re-evaluates cleanly.
          Volatile.Write(ref countDB, 0);
          Volatile.Write(ref _dbUnlockActive, 0);
          tryTimes = 0;
        }
        countRestore = mode == PowerModes.Resume ? 3 : 0;
        monitorSleeping = mode == PowerModes.Suspend;
      }
      if (mode == PowerModes.Suspend) {
        AbortFanCleanForSuspendOrExit();
        SyncDbMenuState(true, "");
      }
      uiContext?.Post(_ => {
        if (monitorClosing || epoch != Volatile.Read(ref powerEpoch)) return;
        CloseFloatingForm();
        phaseNotice?.Clear();
        if (monitorSleeping) return;
        if (!hwMonitorStopping && (monitorCPU || monitorGPU) &&
            (hwMonitorProcess == null || hwMonitorProcess.HasExited)) StartHardwareMonitor();
        ShowFloatingForm();
      }, null);
    }

    // Timer callbacks can overlap. Only the latest wake can restore settings
    // on the WinForms thread, after the original three refresh intervals.
    static void AdvanceResumeRestore(int epoch, Action restore) {
      lock (powerGate) {
        if (monitorClosing || monitorSleeping || epoch != powerEpoch || countRestore <= 0) return;
        if (--countRestore != 0) return;
      }
      uiContext?.Post(_ => {
        if (!monitorClosing && !monitorSleeping && epoch == Volatile.Read(ref powerEpoch)) restore();
      }, null);
    }

    static void InvalidateReadings() {
      lastFrame = null;
      lastHeartbeatMs = lastCpuTempMs = lastGpuTempMs = 0;
      long now = monitorClock.ElapsedMilliseconds;
      cpuMonitorEnabledAtMs = now;
      gpuMonitorEnabledAtMs = now;
      gpuLastSleepMs = 0;
      // Preserve sensorSilenceSinceMs across watchdog restarts so prolonged sensor failure still enters safe fan floor (P0-R1).
      if (Volatile.Read(ref sensorSilenceSinceMs) == long.MinValue)
        Volatile.Write(ref sensorSilenceSinceMs, now);
      cpuTempReady = gpuTempReady = tempReady = false;
      rawGotGPU = false;
      rawGpuState = GpuTelemetryState.Unknown;
      rawPowerCPU = rawPowerGPU = CPUPower = GPUPower = CPUFrequency = GPUFrequency = 0;
    }

    static void ScheduleReaderRetry() {
      int delay = Math.Min(60, 3 << Math.Min(5, failedStarts++));
      System.Threading.Tasks.Task.Delay(delay * 1000).ContinueWith(task => {
        if (monitorClosing) return;
        uiContext?.Post(state => {
          if (!monitorClosing && !hwMonitorStopping && hwMonitorProcess == null &&
              (monitorCPU || monitorGPU)) StartHardwareMonitor();
        }, null);
      });
    }

    static MonitorSample.Frame RecordMonitorFrame(string[] fields) {
      var frame = MonitorSample.Frame.Parse(fields, monitorClock.ElapsedMilliseconds);
      if (frame != null) {
        failedStarts = 0;
        lastFrame = frame;
      }
      return frame;
    }

    static MonitorSample.Frame RecordMonitorFrameLine(string line) {
      var frame = MonitorSample.Frame.ParseLine(line, monitorClock.ElapsedMilliseconds);
      if (frame != null) {
        failedStarts = 0;
        lastFrame = frame;
      }
      return frame;
    }

    static void SampleMonitor(object unused) {
      int epoch = Volatile.Read(ref powerEpoch);
      if (monitorClosing || monitorSleeping || Interlocked.Exchange(ref sampling, 1) != 0) return;
      try {
        lock (samplingLock) {
          if (monitorClosing || monitorSleeping || epoch != Volatile.Read(ref powerEpoch)) return;
          long now = monitorClock.ElapsedMilliseconds;
          ExpireStaleTemperatures(now);
          var frame = lastFrame;
          double? speed = null;
          if (TryGetMeasuredFanLevels(out int mf0, out int mf1, out _))
            speed = (mf0 + mf1) * 50;
          var sample = MonitorSample.Create(frame, now, currentPreset, monitorCPU, monitorGPU,
            cpuTempReady ? MonitorSample.Positive(CPUTemp, 125) : null,
            gpuTempReady ? MonitorSample.Positive(GPUTemp, 125) : null,
            speed, fallbackPowerRead ?? fallbackPower.Read, MonitorSample.MemoryLoad());
          lock (powerGate) {
            if (monitorClosing || monitorSleeping || epoch != powerEpoch) return;
            lastReading = sample;
            PushRecentSample(sample);
            if (!publishingPaused) storage?.Publish(sample);
          }
          QueueRedraw();
          // Only recycle this controller's own stalled reader. Its Exited handler
          // owns the delayed restart. Never search for or kill other OSH instances.
          // Check heartbeat stall (always 20s) AND sensor-specific stalls (guarded against
          // absent PawnIO and bounded with exponential backoff / cap so healthy sensors aren't killed every 23s).
          var child = hwMonitorProcess;
          if (child != null && !hwMonitorStopping && (monitorCPU || monitorGPU)) {
            long startMs = Interlocked.Read(ref childStarted);
            long hbMs, cpuMs, gpuMs, cpuStartMs, gpuStartMs, sleepMs;
            GpuTelemetryState curGpuState;
            lock (powerGate) {
              hbMs = lastHeartbeatMs;
              cpuMs = lastCpuTempMs;
              gpuMs = lastGpuTempMs;
              cpuStartMs = cpuMonitorEnabledAtMs;
              gpuStartMs = gpuMonitorEnabledAtMs;
              sleepMs = gpuLastSleepMs;
              curGpuState = rawGpuState;
            }
            if ((!monitorCPU || (cpuMs > 0 && now - cpuMs <= 6000)) && (!monitorGPU || curGpuState == GpuTelemetryState.Sleeping || curGpuState == GpuTelemetryState.Disabled || (gpuMs > 0 && now - gpuMs <= 6000)))
              sensorStallRestarts = 0;
            bool heartbeatStalled = now - Math.Max(startMs, hbMs) > 20000;
            bool cpuEligible = monitorCPU && (cpuMs > 0 || pawnIOState == "RUNNING");
            bool cpuStalled = cpuEligible && now - Math.Max(Math.Max(startMs, cpuStartMs), cpuMs) > 20000;
            bool gpuStalled = monitorGPU && curGpuState != GpuTelemetryState.Sleeping
              && curGpuState != GpuTelemetryState.Disabled
              && now - Math.Max(Math.Max(Math.Max(startMs, gpuStartMs), sleepMs), gpuMs) > 20000;
            bool sensorStallAllowed = false;
            if (!heartbeatStalled && (cpuStalled || gpuStalled) && sensorStallRestarts < 3) {
              long backoffMs = sensorStallRestarts == 0 ? 0 : (sensorStallRestarts == 1 ? 60000 : 180000);
              sensorStallAllowed = lastSensorStallRestartMs == 0 || now - lastSensorStallRestartMs >= backoffMs;
            }
            if (heartbeatStalled || sensorStallAllowed) {
              string reason = heartbeatStalled ? "heartbeat stalled" : cpuStalled ? "CPU sensor stalled" : "GPU sensor stalled";
              bool isSensorOnly = !heartbeatStalled;
              uiContext?.Post(_ => {
                if (monitorClosing || monitorSleeping || epoch != Volatile.Read(ref powerEpoch)
                    || hwMonitorStopping || !ReferenceEquals(hwMonitorProcess, child)
                    || !(monitorCPU || monitorGPU)) return;
                long checkNow = monitorClock.ElapsedMilliseconds;
                bool stillStalled;
                lock (powerGate) {
                  stillStalled = (heartbeatStalled && checkNow - Math.Max(Interlocked.Read(ref childStarted), lastHeartbeatMs) > 20000)
                    || (cpuStalled && monitorCPU && (lastCpuTempMs > 0 || pawnIOState == "RUNNING")
                        && checkNow - Math.Max(Math.Max(Interlocked.Read(ref childStarted), cpuMonitorEnabledAtMs), lastCpuTempMs) > 20000)
                    || (gpuStalled && monitorGPU && rawGpuState != GpuTelemetryState.Sleeping && rawGpuState != GpuTelemetryState.Disabled
                        && checkNow - Math.Max(Math.Max(Math.Max(Interlocked.Read(ref childStarted), gpuMonitorEnabledAtMs), gpuLastSleepMs), lastGpuTempMs) > 20000);
                }
                if (!stillStalled) return;
                if (isSensorOnly) {
                  sensorStallRestarts++;
                  lastSensorStallRestartMs = checkNow;
                }
                try {
                  if (!child.HasExited) {
                    Logger.Error($"Sensor reader stopped responding ({reason}). Restarting reader.");
                    InvalidateReadings();
                    child.Kill();
                  }
                } catch (Exception ex) { Logger.Error(ex.Message); }
              }, null);
            }
          }
        }
      } catch (Exception ex) { Logger.Error("Monitor: " + ex.Message); }
      finally { Interlocked.Exchange(ref sampling, 0); }
    }

    static void QueueRedraw() {
      if (monitorClosing || monitorSleeping || floatingBar != "on" || uiContext == null ||
          !IntegratedEntry.IsInteractiveSession() || Interlocked.Exchange(ref redrawQueued, 1) != 0) return;
      uiContext.Post(_ => {
        Interlocked.Exchange(ref redrawQueued, 0);
        if (!monitorClosing && floatingBar == "on") ShowFloatingForm();
      }, null);
    }

    static void ShowFloatingForm() {
      if (movingOverlay || monitorClosing || monitorSleeping || floatingBar != "on" || !IntegratedEntry.IsInteractiveSession()) return;
      if (overlay == null || overlay.IsDisposed) overlay = new MonitorOverlay();
      var layout = phaseStore?.Value.For(currentPreset);
      overlay.UpdateLayout(lastReading ?? new MonitorSample { Ram = MonitorSample.MemoryLoad() },
        floatingBarLoc, GetFloatingScreen(), textSize, layout,
        layout?.Enabled == true ? GetCurrentPresetDisplayName() : null);
    }

    static void CloseFloatingForm() {
      overlay?.Dispose();
      overlay = null;
    }

    static void ShowMonitorHistory() {
      if (historyWindow == null || historyWindow.IsDisposed) {
        var names = new Dictionary<string,string>();
        foreach (var key in PresetOrder) names[key] = GetPresetDisplayName(key);
        var window = new MonitorHistoryForm(Path.Combine(MonitorRoot, "history"), names);
        StudioUi.CaptionTheme(window);
        try { window.Icon = Properties.Resources.smallfan; } catch { }
        Action onTheme = () => {
          if (window.IsDisposed || window.Disposing) return;
          Action apply = () => {
            if (window.IsDisposed || window.Disposing) return;
            window.ApplyTheme(StudioUi.IsLight);
            StudioUi.ApplyWindowChrome(window);
          };
          if (window.InvokeRequired) { try { window.BeginInvoke(apply); } catch { } }
          else apply();
        };
        StudioUi.ThemeChanged += onTheme;
        int unsubscribed = 0;
        Action cleanup = () => {
          if (Interlocked.Exchange(ref unsubscribed, 1) == 0) StudioUi.ThemeChanged -= onTheme;
          if (ReferenceEquals(historyWindow, window)) historyWindow = null;
        };
        window.FormClosed += (s, e) => cleanup();
        window.Disposed += (s, e) => cleanup();
        historyWindow = window;
      }
      historyWindow.ApplyTheme(StudioUi.IsLight);
      StudioUi.ApplyWindowChrome(historyWindow);
      if (historyWindow.WindowState == FormWindowState.Minimized)
        historyWindow.WindowState = FormWindowState.Normal;
      historyWindow.Show();
      historyWindow.Activate();
    }

    static void RefreshTrayIcon() {
      var icon = trayIcon;
      if (monitorClosing || icon == null) return;
      try {
        icon.Visible = false;
        icon.Visible = true;
        UpdateTrayIconText();
      } catch { }
    }

    static void StartTrayWatch() {
      try {
        trayWatch = new TrayWatchWindow(RefreshTrayIcon);
        trayEnsureChecks = 0;
        trayEnsureReadds = 0;
        trayEnsureTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        trayEnsureTimer.Tick += (s, e) => {
          trayEnsureChecks++;
          if (monitorClosing || trayIcon == null || trayEnsureChecks > 30) {
            StopTrayEnsureTimer();
            return;
          }
          if (FindWindow("Shell_TrayWnd", null) == IntPtr.Zero) return;
          if (!GetTrayIconRect().IsEmpty) {
            StopTrayEnsureTimer();
            return;
          }
          if (trayEnsureReadds < 4) {
            trayEnsureReadds++;
            RefreshTrayIcon();
          } else {
            StopTrayEnsureTimer();
          }
        };
        trayEnsureTimer.Start();
      } catch (Exception ex) {
        Logger.Error("Tray watch init failed: " + ex.Message);
      }
    }

    static void StopTrayEnsureTimer() {
      var timer = trayEnsureTimer;
      trayEnsureTimer = null;
      if (timer != null) {
        try { timer.Stop(); timer.Dispose(); } catch { }
      }
    }

    static void StopTrayWatch() {
      StopTrayEnsureTimer();
      var watch = trayWatch;
      trayWatch = null;
      if (watch != null) {
        try { watch.Dispose(); } catch { }
      }
    }

    // Invisible top-level window (not HWND_MESSAGE) so it receives TaskbarCreated
    // broadcasts even when elevated via ChangeWindowMessageFilterEx (UIPI).
    private sealed class TrayWatchWindow : NativeWindow, IDisposable {
      private const uint MsgfltAllow = 1;
      private readonly uint taskbarCreatedMsg;
      private readonly Action onTaskbarCreated;
      private bool disposed;

      internal TrayWatchWindow(Action onTaskbarCreated) {
        this.onTaskbarCreated = onTaskbarCreated;
        taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        CreateHandle(new CreateParams { Caption = "OmenSuperHubTrayWatch" });
        if (taskbarCreatedMsg != 0 && Handle != IntPtr.Zero) {
          try { ChangeWindowMessageFilterEx(Handle, taskbarCreatedMsg, MsgfltAllow, IntPtr.Zero); }
          catch (DllNotFoundException) { }
          catch (EntryPointNotFoundException) { }
        }
      }

      protected override void WndProc(ref Message m) {
        if (!disposed && taskbarCreatedMsg != 0 && (uint)m.Msg == taskbarCreatedMsg) {
          onTaskbarCreated?.Invoke();
        }
        base.WndProc(ref m);
      }

      public void Dispose() {
        if (disposed) return;
        disposed = true;
        if (Handle != IntPtr.Zero) DestroyHandle();
      }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint RegisterWindowMessage(string lpString);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint message, uint action, IntPtr pChangeFilterStruct);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
  }
}
