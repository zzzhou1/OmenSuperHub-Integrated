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

  internal interface IStudioWheelTarget {
    bool ForwardMouseWheel(int delta);
  }

  // Thin Win11 auto-hide overlay scrollbar: 2.5px translucent thumb while scrolling, smoothly expands to 6px on hover/drag,
  // and fades out cleanly after 1.5s of inactivity. Zero bright Win32 non-client bar in Dark mode.
  internal sealed class StudioOverlayScrollBar : Control {
    readonly float dpi;
    readonly Func<int> getScrollY;
    readonly Func<int> getMaxScrollY;
    readonly Func<int> getViewportH;
    readonly Action<int> setScrollY;
    readonly System.Windows.Forms.Timer idleTimer = new System.Windows.Forms.Timer { Interval = 1500 };

    float alpha;
    float expandT;
    bool hover, dragging;
    int dragStartMouseY, dragStartScrollY;

    internal StudioOverlayScrollBar(float scale, Func<int> scrollY, Func<int> maxScrollY, Func<int> viewportH, Action<int> applyScroll) {
      dpi = Math.Max(0.75f, scale);
      getScrollY = scrollY;
      getMaxScrollY = maxScrollY;
      getViewportH = viewportH;
      setScrollY = applyScroll;
      DoubleBuffered = true;
      TabStop = false;
      BackColor = StudioUi.Page;
      Cursor = Cursors.Default;
      SetStyle(ControlStyles.Selectable, false);
      idleTimer.Tick += (s, e) => {
        idleTimer.Stop();
        if (!hover && !dragging) AnimateAlpha(0f, 0.30f);
      };
    }

    internal void RefreshTheme() {
      BackColor = StudioUi.Page;
      if (alpha > 0.01f) Invalidate();
    }

    internal void NotifyActivity(bool keepAwake = false) {
      int maxY = getMaxScrollY();
      if (maxY <= 0) {
        idleTimer.Stop();
        StudioAnimator.Cancel(this, "sb-alpha");
        alpha = 0f;
        if (Visible) Visible = false;
        return;
      }
      if (!Visible) Visible = true;
      BringToFront();
      StudioAnimator.Cancel(this, "sb-alpha");
      alpha = 1f;
      Invalidate();
      idleTimer.Stop();
      if (!keepAwake && !hover && !dragging) idleTimer.Start();
    }

    internal void SyncMetrics() {
      int maxY = getMaxScrollY();
      if (maxY <= 0) {
        idleTimer.Stop();
        StudioAnimator.Cancel(this, "sb-alpha");
        alpha = 0f;
        if (Visible) Visible = false;
        return;
      }
      if (!Visible) Visible = true;
      if (alpha > 0.01f) Invalidate();
    }

    void AnimateAlpha(float target, float dur) {
      if (!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this, "sb-alpha");
        alpha = target;
        Invalidate();
        return;
      }
      float start = alpha, elapsed = 0f;
      StudioAnimator.Start(this, "sb-alpha", dt => {
        elapsed += dt;
        float p = StudioAnimator.EaseOutCubic(elapsed / dur);
        alpha = start + (target - start) * p;
        Invalidate();
        if (elapsed >= dur) { alpha = target; return false; }
        return true;
      });
    }

    void AnimateExpand(float target) {
      if (!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this, "sb-expand");
        expandT = target;
        Invalidate();
        return;
      }
      float start = expandT, elapsed = 0f;
      const float dur = 0.11f;
      StudioAnimator.Start(this, "sb-expand", dt => {
        elapsed += dt;
        float p = StudioAnimator.EaseOutCubic(elapsed / dur);
        expandT = start + (target - start) * p;
        Invalidate();
        if (elapsed >= dur) { expandT = target; return false; }
        return true;
      });
    }

    bool TryComputeThumb(out float thumbTop, out float thumbH) {
      thumbTop = 0; thumbH = 0;
      int maxY = getMaxScrollY();
      int viewH = Math.Max(1, getViewportH());
      if (maxY <= 0 || Height <= 4) return false;
      float trackH = Height / dpi - 8f;
      if (trackH <= 16f) return false;
      float totalH = viewH + maxY;
      thumbH = Math.Max(28f, Math.Min(trackH, trackH * (viewH / totalH)));
      float travel = Math.Max(1f, trackH - thumbH);
      float frac = Math.Max(0f, Math.Min(1f, (float)getScrollY() / maxY));
      thumbTop = 4f + frac * travel;
      return true;
    }

    protected override void OnMouseEnter(EventArgs e) {
      base.OnMouseEnter(e);
      hover = true;
      idleTimer.Stop();
      if (getMaxScrollY() > 0) {
        AnimateAlpha(1f, 0.10f);
        AnimateExpand(1f);
      }
    }

    protected override void OnMouseLeave(EventArgs e) {
      base.OnMouseLeave(e);
      hover = false;
      if (!dragging) {
        AnimateExpand(0f);
        idleTimer.Stop();
        if (getMaxScrollY() > 0) idleTimer.Start();
      }
    }

    protected override void OnMouseDown(MouseEventArgs e) {
      base.OnMouseDown(e);
      if (e.Button != MouseButtons.Left || !TryComputeThumb(out float thumbTop, out float thumbH)) return;
      float ly = e.Y / dpi;
      int maxY = getMaxScrollY();
      float trackH = Height / dpi - 8f;
      float travel = Math.Max(1f, trackH - thumbH);
      if (ly >= thumbTop - 4f && ly <= thumbTop + thumbH + 4f) {
        dragging = true;
        Capture = true;
        dragStartMouseY = e.Y;
        dragStartScrollY = getScrollY();
        idleTimer.Stop();
        Invalidate();
      } else {
        float targetTop = Math.Max(0f, Math.Min(travel, ly - 4f - thumbH / 2f));
        setScrollY((int)Math.Round((targetTop / travel) * maxY));
        dragging = true;
        Capture = true;
        dragStartMouseY = e.Y;
        dragStartScrollY = getScrollY();
        idleTimer.Stop();
        Invalidate();
      }
    }

    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      if (!dragging || !TryComputeThumb(out _, out float thumbH)) return;
      int maxY = getMaxScrollY();
      float trackH = Height / dpi - 8f;
      float travel = Math.Max(1f, trackH - thumbH);
      float dyLogical = (e.Y - dragStartMouseY) / dpi;
      int nextY = dragStartScrollY + (int)Math.Round((dyLogical / travel) * maxY);
      setScrollY(Math.Max(0, Math.Min(maxY, nextY)));
    }

    protected override void OnMouseUp(MouseEventArgs e) {
      base.OnMouseUp(e);
      if (!dragging) return;
      dragging = false;
      Capture = false;
      if (!hover) {
        AnimateExpand(0f);
        idleTimer.Stop();
        idleTimer.Start();
      }
      Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e) {
      if (Parent is IStudioWheelTarget wt && wt.ForwardMouseWheel(e.Delta)) return;
      base.OnMouseWheel(e);
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
      if (alpha <= 0.01f || !TryComputeThumb(out float thumbTop, out float thumbH)) return;
      StudioUi.Begin(g, dpi);
      float w = Width / dpi, h = Height / dpi;
      if (expandT > 0.02f) {
        int trackA = (int)Math.Round((StudioUi.IsLight ? 14 : 18) * expandT * alpha);
        if (trackA > 0) StudioUi.Box(g, w - 9f, 2f, 8f, h - 4f, 4f, Color.FromArgb(trackA, StudioUi.IsLight ? Color.Black : Color.White));
      }
      float thumbW = 2.5f + 3.5f * expandT;
      float rightPad = 2.5f + 0.5f * (1f - expandT);
      float tx = w - rightPad - thumbW;
      int baseA = dragging ? 196 : (hover ? 156 : 112);
      int thumbA = Math.Max(0, Math.Min(255, (int)Math.Round(baseA * alpha)));
      if (thumbA > 0) {
        Color c = StudioUi.IsLight ? Color.FromArgb(thumbA, 0x55, 0x55, 0x55) : Color.FromArgb(thumbA, 0xD0, 0xD0, 0xD0);
        StudioUi.Box(g, tx, thumbTop, thumbW, thumbH, thumbW / 2f, c);
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        idleTimer.Stop();
        idleTimer.Dispose();
        StudioAnimator.CancelAll(this);
      }
      base.Dispose(disposing);
    }
  }

  // Smooth inertia virtual scroller with custom auto-hide Win11 overlay scrollbar (replaces native bright Win32 scrollbar).
  internal sealed class StudioSmoothScroller : IDisposable {
    readonly Control host;
    readonly Control inner;
    readonly float dpi;
    readonly Func<bool> isBlocked;
    readonly StudioOverlayScrollBar bar;
    float currentY;
    float targetY;
    float activeLambda = 22f;
    bool animating;

    internal int ScrollY => (int)Math.Round(currentY);
    internal StudioOverlayScrollBar ScrollBar => bar;

    internal StudioSmoothScroller(Control hostControl, Control innerCanvas, float scale, Func<bool> blocked = null) {
      host = hostControl;
      inner = innerCanvas;
      dpi = Math.Max(0.75f, scale);
      isBlocked = blocked;
      bar = new StudioOverlayScrollBar(dpi, () => ScrollY, MaxScrollY, () => host.ClientSize.Height, SetScrollImmediate);
      host.Controls.Add(bar);
      host.Resize += OnHostResize;
      inner.ControlAdded += OnInnerControlAdded;
      foreach (Control c in inner.Controls) WireFocusScroll(c);
      PositionBar();
    }

    void OnInnerControlAdded(object sender, ControlEventArgs e) => WireFocusScroll(e.Control);
    void WireFocusScroll(Control c) {
      if (c == null) return;
      c.GotFocus += OnChildGotFocus;
    }
    void OnChildGotFocus(object sender, EventArgs e) {
      if (sender is Control c && !c.IsDisposed) ScrollControlIntoView(c);
    }

    void OnHostResize(object sender, EventArgs e) {
      PositionBar();
      ClampToBounds();
    }

    void PositionBar() {
      if (host.IsDisposed || bar.IsDisposed) return;
      int barW = Math.Max(10, (int)Math.Round(12 * dpi));
      int padY = (int)Math.Round(6 * dpi);
      int rightPad = (int)Math.Round(3 * dpi);
      bar.SetBounds(Math.Max(0, host.ClientSize.Width - barW - rightPad), padY, barW, Math.Max(20, host.ClientSize.Height - padY * 2));
      bar.BringToFront();
    }

    int MaxScrollY() {
      if (host.IsDisposed || inner.IsDisposed) return 0;
      return Math.Max(0, inner.Height - host.ClientSize.Height);
    }

    internal void SetScrollImmediate(int nextPx) {
      StudioAnimator.Cancel(host, "smooth-scroll");
      animating = false;
      int clamped = Math.Max(0, Math.Min(MaxScrollY(), nextPx));
      currentY = clamped;
      targetY = clamped;
      ApplyScroll(clamped);
      bar.NotifyActivity();
    }

    internal void FlashThumb() {
      PositionBar();
      bar.NotifyActivity();
    }

    internal void RefreshTheme() {
      bar.RefreshTheme();
    }

    internal void ScrollControlIntoView(Control child) {
      if (child == null || host.IsDisposed || inner.IsDisposed) return;
      int maxY = MaxScrollY();
      if (maxY <= 0) return;
      int margin = (int)Math.Round(24 * dpi);
      int top = child.Top;
      int bot = child.Bottom;
      int viewTop = ScrollY;
      int viewBot = viewTop + host.ClientSize.Height;
      if (top < viewTop + margin) SetScrollImmediate(top - margin);
      else if (bot > viewBot - margin) SetScrollImmediate(bot - host.ClientSize.Height + margin);
    }

    internal bool HandleMouseWheel(int delta) {
      if (delta == 0 || host.IsDisposed || inner.IsDisposed) return false;
      if (isBlocked != null && isBlocked()) return true;

      int maxY = MaxScrollY();
      if (maxY <= 0) return false;

      bool precision = Math.Abs(delta) < 120;
      float pixelsPerNotch = Math.Max(72f, (precision ? 96f : 112f) * dpi);
      float deltaPx = -(delta / 120f) * pixelsPerNotch;

      if ((deltaPx > 0 && targetY < currentY) || (deltaPx < 0 && targetY > currentY)) {
        targetY = currentY;
      }

      targetY = Math.Max(0f, Math.Min(maxY, targetY + deltaPx));
      activeLambda = precision ? 36f : 22f;
      bar.NotifyActivity(keepAwake: true);

      if (!StudioAnimator.AnimationsEnabled) {
        currentY = targetY;
        ApplyScroll((int)Math.Round(currentY));
        bar.NotifyActivity();
        return true;
      }

      if (Math.Abs(targetY - currentY) < 0.5f) {
        ApplyScroll((int)Math.Round(targetY));
        bar.NotifyActivity();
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
      if (-inner.Top != nextPx) {
        ApplyScroll(nextPx);
      }

      if (done) {
        animating = false;
        bar.NotifyActivity();
        return false;
      }
      bar.SyncMetrics();
      return true;
    }

    void ApplyScroll(int nextPx) {
      if (inner.Top != -nextPx) {
        inner.Top = -nextPx;
        inner.Update();
      }
      bar.BringToFront();
      bar.SyncMetrics();
    }

    internal void InvalidateVisibleViewport() {
      if (host.IsDisposed || inner.IsDisposed) return;
      int top = Math.Max(0, -inner.Top);
      int h = Math.Min(inner.Height - top, host.ClientSize.Height + 4);
      if (h > 0) inner.Invalidate(new Rectangle(0, top, inner.Width, h));
    }

    internal void SyncExternal() {
      if (animating) {
        animating = false;
        StudioAnimator.Cancel(host, "smooth-scroll");
      }
      int actual = Math.Max(0, -inner.Top);
      currentY = actual;
      targetY = actual;
      bar.SyncMetrics();
    }

    internal void ClampToBounds() {
      int maxY = MaxScrollY();
      if (targetY > maxY) targetY = maxY;
      if (currentY > maxY) currentY = maxY;
      int clamped = Math.Max(0, Math.Min(maxY, (int)Math.Round(currentY)));
      if (!animating && inner.Top != -clamped) {
        inner.Top = -clamped;
      }
      PositionBar();
      bar.SyncMetrics();
    }

    public void Dispose() {
      animating = false;
      host.Resize -= OnHostResize;
      inner.ControlAdded -= OnInnerControlAdded;
      foreach (Control c in inner.Controls) c.GotFocus -= OnChildGotFocus;
      StudioAnimator.Cancel(host, "smooth-scroll");
      bar?.Dispose();
    }
  }
}
