using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OmenSuperHub {
  // On-demand native DWM VSync (up to 180Hz, cleanly locked at 120Hz on 240Hz panels) WinForms animation scheduler.
  // Uses a lightweight NativeWindow + PostMessage on the UI thread (zero delegate alloc, independent of SynchronizationContext).
  // Sleeps completely (zero CPU, zero wakeups, zero timer-resolution penalty) when idle.
  internal static class StudioAnimator {
    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int DwmFlush();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    const uint SpiGetClientAreaAnimation = 0x1042;
    const int WmAppVsync = 0x8000 + 0x41;

    sealed class MessageSink : NativeWindow {
      internal MessageSink() {
        var cp = new CreateParams {
          Caption = "OSH-VSyncSink",
          Style = 0,
          ExStyle = 0,
          X = 0, Y = 0, Width = 0, Height = 0
        };
        CreateHandle(cp);
      }
      protected override void OnHandleChange() {
        base.OnHandleChange();
        Interlocked.Exchange(ref sinkHandleLong, Handle.ToInt64());
      }
      protected override void WndProc(ref Message m) {
        if (m.Msg == WmAppVsync) {
          OnFrame();
          return;
        }
        base.WndProc(ref m);
      }
    }

    sealed class Entry {
      internal object Owner;
      internal string Key;
      internal Func<float, bool> Step;
    }

    static readonly List<Entry> active = new List<Entry>();
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly ManualResetEventSlim wakeEvent = new ManualResetEventSlim(false);
    static MessageSink sink;
    static long sinkHandleLong;
    static Thread vsyncThread;
    static System.Windows.Forms.Timer recoveryTimer;
    static long lastTicks;
    static int running;
    static int frameQueued;
    static int postFailed;
    static volatile bool exiting;
    static bool hookedExit;
    static long prefCheckTicks = -100000000L;
    static bool cachedAnimPref = true;

    internal static bool AnimationsEnabled {
      get {
        if (SystemInformation.HighContrast) return false;
        long now = clock.ElapsedTicks;
        if (now - prefCheckTicks > Stopwatch.Frequency * 2) {
          prefCheckTicks = now;
          try {
            cachedAnimPref = !SystemParametersInfo(SpiGetClientAreaAnimation, 0, out bool enabled, 0) || enabled;
          } catch {
            cachedAnimPref = true;
          }
        }
        return cachedAnimPref;
      }
    }

    internal static bool HasActiveAnimations => active.Count > 0;

    internal static void Start(object owner, string key, Func<float, bool> step) {
      if (owner == null || step == null) return;
      for (int i = active.Count - 1; i >= 0; i--) {
        if (ReferenceEquals(active[i].Owner, owner) && active[i].Key == key) {
          active.RemoveAt(i);
          break;
        }
      }
      active.Add(new Entry { Owner = owner, Key = key, Step = step });
      EnsureRunning();
    }

    internal static void Cancel(object owner, string key) {
      if (owner == null) return;
      for (int i = active.Count - 1; i >= 0; i--) {
        if (ReferenceEquals(active[i].Owner, owner) && active[i].Key == key) {
          active.RemoveAt(i);
        }
      }
      if (active.Count == 0) StopEngine();
    }

    internal static void CancelAll(object owner) {
      if (owner == null) return;
      for (int i = active.Count - 1; i >= 0; i--) {
        if (ReferenceEquals(active[i].Owner, owner)) active.RemoveAt(i);
      }
      if (active.Count == 0) StopEngine();
    }

    static void EnsureSink() {
      if (sink != null && sink.Handle != IntPtr.Zero && Interlocked.Read(ref sinkHandleLong) != 0) return;
      try {
        sink = new MessageSink();
        Interlocked.Exchange(ref sinkHandleLong, sink.Handle.ToInt64());
        Volatile.Write(ref postFailed, 0);
      } catch {
        sink = null;
        Interlocked.Exchange(ref sinkHandleLong, 0);
      }
    }

    static void EnsureRecoveryTimer() {
      if (recoveryTimer == null) {
        recoveryTimer = new System.Windows.Forms.Timer { Interval = 16 };
        recoveryTimer.Tick += (s, e) => {
          if (active.Count == 0) {
            recoveryTimer.Stop();
            return;
          }
          if (Interlocked.Exchange(ref postFailed, 0) != 0) {
            EnsureSink();
            if (Interlocked.Read(ref sinkHandleLong) != 0) {
              recoveryTimer.Stop();
              if (Interlocked.Exchange(ref running, 1) == 0) {
                lastTicks = clock.ElapsedTicks;
                Volatile.Write(ref frameQueued, 0);
                wakeEvent.Set();
              }
              return;
            }
          }
          OnFrame();
        };
      }
      if (!recoveryTimer.Enabled) recoveryTimer.Start();
    }

    static void EnsureRunning() {
      if (!hookedExit) {
        hookedExit = true;
        AppDomain.CurrentDomain.ProcessExit += (s, e) => {
          exiting = true;
          Volatile.Write(ref running, 0);
          wakeEvent.Set();
        };
      }

      if (Volatile.Read(ref postFailed) != 0) {
        sink = null;
        Interlocked.Exchange(ref sinkHandleLong, 0);
      }
      EnsureSink();
      if (Interlocked.Read(ref sinkHandleLong) == 0) {
        lastTicks = clock.ElapsedTicks;
        EnsureRecoveryTimer();
        return;
      }

      if (vsyncThread == null) {
        vsyncThread = new Thread(VsyncLoop) { Name = "OSH-VSync", IsBackground = true };
        vsyncThread.Start();
      }

      if (Interlocked.Exchange(ref running, 1) == 0) {
        lastTicks = clock.ElapsedTicks;
        Volatile.Write(ref frameQueued, 0);
        wakeEvent.Set();
      }
    }

    static void StopEngine() {
      Volatile.Write(ref running, 0);
      wakeEvent.Reset();
      if (recoveryTimer != null && recoveryTimer.Enabled) recoveryTimer.Stop();
    }

    static void VsyncLoop() {
      var pace = new Stopwatch();
      var framePace = Stopwatch.StartNew();
      while (!exiting) {
        if (Volatile.Read(ref running) == 0) {
          wakeEvent.Wait();
          framePace.Restart();
          continue;
        }

        // Wait for native DWM VSync. 5.5ms floor keeps 60/120/144/165Hz at full native rate
        // while locking 240Hz panels to clean 2x divisor (120.0Hz, 8.33ms) and 360Hz to 180Hz.
        framePace.Restart();
        while (!exiting && Volatile.Read(ref running) != 0) {
          pace.Restart();
          bool dwmOk = false;
          try {
            dwmOk = DwmFlush() == 0;
          } catch {
            dwmOk = false;
          }
          if (!dwmOk || pace.Elapsed.TotalMilliseconds < 1.2) {
            Thread.Sleep(8);
            break;
          }
          if (framePace.Elapsed.TotalMilliseconds >= 5.5) break;
        }

        if (exiting || Volatile.Read(ref running) == 0) continue;

        IntPtr hwnd = new IntPtr(Interlocked.Read(ref sinkHandleLong));
        if (hwnd == IntPtr.Zero) {
          Volatile.Write(ref postFailed, 1);
          Volatile.Write(ref running, 0);
          wakeEvent.Reset();
          continue;
        }

        if (Interlocked.CompareExchange(ref frameQueued, 1, 0) == 0) {
          if (!PostMessage(hwnd, WmAppVsync, IntPtr.Zero, IntPtr.Zero)) {
            Volatile.Write(ref frameQueued, 0);
            Interlocked.Exchange(ref sinkHandleLong, 0);
            Volatile.Write(ref postFailed, 1);
            Volatile.Write(ref running, 0);
            wakeEvent.Reset();
          }
        }
      }
    }

    static void OnFrame() {
      try {
        if (active.Count == 0) {
          StopEngine();
          return;
        }

        long now = clock.ElapsedTicks;
        float dt = (float)(now - lastTicks) / Stopwatch.Frequency;
        lastTicks = now;
        if (dt <= 0f) dt = 0.008f;
        else if (dt > 0.05f) dt = 0.05f;

        for (int i = active.Count - 1; i >= 0; i--) {
          var entry = active[i];
          if (entry.Owner is Control c && (c.IsDisposed || c.Disposing)) {
            active.RemoveAt(i);
            continue;
          }
          bool keep;
          try {
            keep = entry.Step(dt);
          } catch {
            keep = false;
          }
          if (!keep) {
            int idx = active.IndexOf(entry);
            if (idx >= 0) active.RemoveAt(idx);
          }
        }

        if (active.Count == 0) StopEngine();
      } finally {
        Volatile.Write(ref frameQueued, 0);
      }
    }

    internal static float EaseOutCubic(float t) {
      if (t <= 0f) return 0f;
      if (t >= 1f) return 1f;
      float inv = 1f - t;
      return 1f - inv * inv * inv;
    }

    internal static float EaseOutExpo(float t) {
      if (t <= 0f) return 0f;
      if (t >= 1f) return 1f;
      return 1f - (float)Math.Pow(2.0, -10.0 * t);
    }

    internal static float Damp(float current, float target, float lambda, float dt) {
      return current + (target - current) * (1f - (float)Math.Exp(-lambda * dt));
    }

    internal static Color LerpColor(Color a, Color b, float t) {
      if (t <= 0f) return a;
      if (t >= 1f) return b;
      return Color.FromArgb(
        (int)Math.Round(a.A + (b.A - a.A) * t),
        (int)Math.Round(a.R + (b.R - a.R) * t),
        (int)Math.Round(a.G + (b.G - a.G) * t),
        (int)Math.Round(a.B + (b.B - a.B) * t));
    }
  }

  // Smooth inertia wheel scroll helper layered cleanly over native WinForms AutoScroll.
  // Preserves native Win11 scrollbar, Tab focus auto-scroll, and accessibility while delivering native VSync smoothness.
  internal sealed class StudioSmoothScroller : IDisposable {
    readonly ScrollableControl host;
    readonly Control inner;
    readonly float dpi;
    readonly Func<bool> isBlocked;
    float currentY;
    float targetY;
    float activeLambda = 22f;
    bool animating;

    internal StudioSmoothScroller(ScrollableControl hostControl, Control innerCanvas, float scale, Func<bool> blocked = null) {
      host = hostControl;
      inner = innerCanvas;
      dpi = Math.Max(0.75f, scale);
      isBlocked = blocked;
    }

    int MaxScrollY() {
      if (host.IsDisposed || inner.IsDisposed) return 0;
      return Math.Max(0, inner.Height - host.ClientSize.Height);
    }

    int CurrentAutoScrollY() => Math.Max(0, -host.AutoScrollPosition.Y);

    internal bool HandleMouseWheel(int delta) {
      if (delta == 0 || host.IsDisposed || inner.IsDisposed) return false;
      if (isBlocked != null && isBlocked()) return true;

      int maxY = MaxScrollY();
      if (maxY <= 0) return false;

      int actualY = CurrentAutoScrollY();
      if (!animating) {
        currentY = actualY;
        targetY = actualY;
      }

      bool precision = Math.Abs(delta) < 120;
      float pixelsPerNotch = Math.Max(72f, (precision ? 96f : 112f) * dpi);
      float deltaPx = -(delta / 120f) * pixelsPerNotch;

      // Immediately reverse direction from current visual position so quick direction changes feel snappy.
      if ((deltaPx > 0 && targetY < currentY) || (deltaPx < 0 && targetY > currentY)) {
        targetY = currentY;
      }

      targetY = Math.Max(0f, Math.Min(maxY, targetY + deltaPx));
      activeLambda = precision ? 36f : 22f;

      if (!StudioAnimator.AnimationsEnabled) {
        currentY = targetY;
        ApplyScroll((int)Math.Round(currentY));
        return true;
      }

      if (Math.Abs(targetY - currentY) < 0.5f) {
        ApplyScroll((int)Math.Round(targetY));
        return true;
      }

      animating = true;
      StudioAnimator.Start(host, "smooth-scroll", StepScroll);
      return true;
    }

    bool StepScroll(float dt) {
      if (host.IsDisposed || inner.IsDisposed || !host.Visible) {
        animating = false;
        return false;
      }
      // Immediately halt residual inertia if a slider drag starts mid-scroll.
      if (isBlocked != null && isBlocked()) {
        SyncExternal();
        return false;
      }

      int maxY = MaxScrollY();
      targetY = Math.Max(0f, Math.Min(maxY, targetY));
      currentY = StudioAnimator.Damp(currentY, targetY, activeLambda, dt);

      bool done = Math.Abs(targetY - currentY) < 0.45f;
      if (done) currentY = targetY;

      int nextPx = Math.Max(0, Math.Min(maxY, (int)Math.Round(currentY)));
      if (nextPx != CurrentAutoScrollY()) {
        ApplyScroll(nextPx);
      }

      if (done) {
        animating = false;
        return false;
      }
      return true;
    }

    void ApplyScroll(int nextPx) {
      host.AutoScrollPosition = new Point(0, nextPx);
      inner.Update();
    }

    internal void InvalidateVisibleViewport() {
      if (host.IsDisposed || inner.IsDisposed) return;
      int top = Math.Max(0, -host.AutoScrollPosition.Y);
      int h = Math.Min(inner.Height - top, host.ClientSize.Height + 4);
      if (h > 0) inner.Invalidate(new Rectangle(0, top, inner.Width, h));
    }

    internal void SyncExternal() {
      if (animating) {
        animating = false;
        StudioAnimator.Cancel(host, "smooth-scroll");
      }
      int actual = CurrentAutoScrollY();
      currentY = actual;
      targetY = actual;
    }

    internal void ClampToBounds() {
      int maxY = MaxScrollY();
      int actual = Math.Min(maxY, CurrentAutoScrollY());
      if (targetY > maxY) targetY = maxY;
      if (currentY > maxY) currentY = maxY;
      if (!animating) {
        currentY = actual;
        targetY = actual;
      }
    }

    public void Dispose() {
      animating = false;
      StudioAnimator.Cancel(host, "smooth-scroll");
    }
  }
}
