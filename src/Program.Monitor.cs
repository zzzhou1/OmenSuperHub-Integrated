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
      var icon = Interlocked.Exchange(ref trayIcon, null);
      if (icon != null) {
        try { icon.Visible = false; icon.Dispose(); } catch { }
      }
    }

    static int failedStarts;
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
        Interlocked.Exchange(ref lastFanRead, -10000);
        Interlocked.Exchange(ref childStarted, monitorClock.ElapsedMilliseconds);
        if (mode == PowerModes.Resume) fallbackPower?.Reset();
        countRestore = mode == PowerModes.Resume ? 3 : 0;
        monitorSleeping = mode == PowerModes.Suspend;
      }
      if (mode == PowerModes.Suspend) AbortFanCleanForSuspendOrExit();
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
      cpuTempReady = gpuTempReady = tempReady = false;
      rawGotGPU = false;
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
          var frame = lastFrame;
          var fans = fanSpeedNow;
          double? speed = null;
          if (monitorFan && fans != null && fans.Count >= 2 && now - Interlocked.Read(ref lastFanRead) <= 5000)
            speed = (fans[0] + fans[1]) * 50;
          var sample = MonitorSample.Create(frame, now, currentPreset, monitorCPU, monitorGPU,
            cpuTempReady ? MonitorSample.Positive(CPUTemp, 125) : null,
            gpuTempReady ? MonitorSample.Positive(GPUTemp, 125) : null,
            speed, fallbackPowerRead ?? fallbackPower.Read, MonitorSample.MemoryLoad());
          lock (powerGate) {
            if (monitorClosing || monitorSleeping || epoch != powerEpoch) return;
            lastReading = sample;
            if (!publishingPaused) storage?.Publish(sample);
          }
          QueueRedraw();
          // Only recycle this controller's own stalled reader. Its Exited handler
          // owns the delayed restart. Never search for or kill other OSH instances.
          var child = hwMonitorProcess;
          if (child != null && !hwMonitorStopping && (monitorCPU || monitorGPU) &&
              now - Math.Max(Interlocked.Read(ref childStarted), frame?.Received ?? 0) > 20000) {
            uiContext?.Post(_ => {
              if (monitorClosing || monitorSleeping || epoch != Volatile.Read(ref powerEpoch)
                  || hwMonitorStopping || !ReferenceEquals(hwMonitorProcess, child)
                  || !ReferenceEquals(lastFrame, frame) || !(monitorCPU || monitorGPU)) return;
              try {
                if (!child.HasExited) {
                  Logger.Error("Sensor reader stopped responding. Restarting reader.");
                  InvalidateReadings();
                  child.Kill();
                }
              } catch (Exception ex) { Logger.Error(ex.Message); }
            }, null);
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
        historyWindow = new MonitorHistoryForm(Path.Combine(MonitorRoot, "history"), names);
        StudioUi.CaptionTheme(historyWindow);
        try { historyWindow.Icon = Properties.Resources.smallfan; } catch { }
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
