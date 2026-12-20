using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterOverlayPage : Panel {
    readonly float dpi;
    readonly StudioToggle visibleToggle;
    readonly StudioButton bgBtn, styleBtn, moveBtn, layoutBtn, resetPosBtn;
    readonly StudioButton[] cornerBtns = new StudioButton[4];
    readonly string[] cornerKeys = { "left", "right", "bottomLeft", "bottomRight" };
    readonly string[] cornerNames = { "左上角", "右上角", "左下角", "右下角" };
    readonly StudioSlider sizeSlider;
    readonly StudioChoice screenChoice;

    IControlActions actions;
    ControlSnapshot snap;
    Bitmap sky, frame;
    bool lightBg, syncing;
    int previewSize = 40;

    internal Action OpenStyleGallery, OpenMoveLocator, OpenLayoutEditor;
    internal Action<string, bool, bool, int> NotifyToast;
    internal bool IsDraggingSlider => sizeSlider.IsDragging;
    internal void CancelActiveGesture() => sizeSlider.CancelActiveGesture();

    internal CenterOverlayPage(float scale) {
      dpi = scale;
      lightBg = IsLight;
      DoubleBuffered = true;
      BackColor = Page;

      visibleToggle = new StudioToggle(dpi) { Text = "显示悬浮窗", BackColor = Card };
      visibleToggle.SetBounds(Px(566), Px(108), Px(130), Px(32));
      visibleToggle.CheckedChanged += (s, e) => {
        if (syncing || actions == null) return;
        Apply(actions.SetOverlayVisible(visibleToggle.Checked), visibleToggle.Checked ? "已显示桌面悬浮窗" : "已隐藏桌面悬浮窗");
      };
      Controls.Add(visibleToggle);

      bgBtn = Btn(lightBg ? "深色背景" : "浅色背景", null, 704, 108, 92, 32, () => {
        lightBg = !lightBg;
        bgBtn.Text = lightBg ? "深色背景" : "浅色背景";
        RebuildBackdrop();
        Invalidate();
      }, Card);

      styleBtn = Btn("外观图库", "style", 36, 266, 128, 34, () => OpenStyleGallery?.Invoke(), Card);
      moveBtn = Btn("拖动定位", "move", 174, 266, 128, 34, () => OpenMoveLocator?.Invoke(), Card);
      layoutBtn = Btn("编辑自定义布局", "layout", 642, 266, 154, 34, () => OpenLayoutEditor?.Invoke(), Card);
      layoutBtn.Primary = true;

      // Card 2: Font Size, Monitor, Corners (y=334..648)
      sizeSlider = new StudioSlider(dpi, 24, 72, " px", () => Mint) {
        BackColor = Card, Step = 4, LabelWidth = 58
      };
      sizeSlider.SetBounds(Px(168), Px(392), Px(628), Px(36));
      sizeSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        previewSize = sizeSlider.Value;
        RenderFrame();
        Invalidate();
      };
      sizeSlider.Committed += val => {
        if (syncing || actions == null) return;
        previewSize = val;
        Apply(actions.SetOverlaySize(val), $"浮窗字号已保存为 {val}");
      };
      sizeSlider.Cancelled += () => {
        previewSize = snap?.OverlaySize ?? 40;
        RenderFrame();
        Invalidate();
      };
      Controls.Add(sizeSlider);

      screenChoice = new StudioChoice(dpi, new[] { "" }) { BackColor = Card };
      screenChoice.SetBounds(Px(168), Px(454), Px(440), Px(34));
      screenChoice.SelectedIndexChanged += (s, e) => {
        if (syncing || actions == null) return;
        Apply(actions.SetOverlayScreen(screenChoice.SelectedItem ?? ""), "已更新浮窗显示屏幕");
      };
      Controls.Add(screenChoice);

      resetPosBtn = Btn("重置主屏右上角", null, 622, 454, 174, 34, () => {
        if (actions == null) return;
        Apply(actions.ResetOverlayPosition(), "已重置到主屏右上角");
      }, Card);

      for (int i = 0; i < 4; i++) {
        string key = cornerKeys[i];
        string label = cornerNames[i];
        cornerBtns[i] = Btn(label, null, 168 + i * 116, 514, 106, 34, () => {
          if (actions == null) return;
          Apply(actions.SetOverlayCorner(key), "已定位至" + label);
        }, Card);
      }

      RebuildBackdrop();
    }

    int Px(int v) => (int)Math.Round(v * dpi);

    StudioButton Btn(string text, string glyph, int x, int y, int w, int h, Action click, Color bg) {
      var b = new StudioButton(dpi, text, glyph, click) { BackColor = bg };
      b.SetBounds(Px(x), Px(y), Px(w), Px(h));
      Controls.Add(b);
      return b;
    }

    internal void Bind(IControlActions ctrl) { actions = ctrl; }

    internal void UpdateState(ControlSnapshot next) {
      if (next == null) return;
      snap = next;
      syncing = true;
      try {
        visibleToggle.SetCheckedSilent(next.OverlayVisible);
        if (!sizeSlider.IsDragging) {
          previewSize = Math.Max(24, Math.Min(72, next.OverlaySize));
          sizeSlider.SetValueSilent(previewSize);
        }
        var screens = next.Screens ?? new ScreenOption[0];
        if (screens.Length > 0) {
          string[] devs = screens.Select(s => s.DeviceName).ToArray();
          string selected = string.IsNullOrEmpty(next.OverlayScreen)
            ? (screens.FirstOrDefault(s => s.Primary)?.DeviceName ?? devs[0])
            : (devs.Contains(next.OverlayScreen) ? next.OverlayScreen : devs[0]);
          screenChoice.SetOptions(devs, d => screens.FirstOrDefault(s => s.DeviceName == d)?.Label ?? d, selected);
        }
        for (int i = 0; i < 4; i++) {
          cornerBtns[i].Active = string.Equals(next.OverlayLoc, cornerKeys[i], StringComparison.Ordinal);
          cornerBtns[i].Invalidate();
        }
      } finally {
        syncing = false;
      }
      RenderFrame();
      Invalidate();
    }

    internal void RefreshTheme() {
      BackColor = Page;
      lightBg = IsLight;
      bgBtn.Text = lightBg ? "深色背景" : "浅色背景";
      visibleToggle.BackColor = Card; visibleToggle.Invalidate();
      bgBtn.BackColor = Card; bgBtn.Invalidate();
      styleBtn.BackColor = Card; styleBtn.Invalidate();
      moveBtn.BackColor = Card; moveBtn.Invalidate();
      layoutBtn.BackColor = Card; layoutBtn.Invalidate();
      resetPosBtn.BackColor = Card; resetPosBtn.Invalidate();
      sizeSlider.BackColor = Card; sizeSlider.Invalidate();
      screenChoice.BackColor = Card; screenChoice.Invalidate();
      foreach (var b in cornerBtns) { b.BackColor = Card; b.Invalidate(); }
      RebuildBackdrop();
      Invalidate();
    }

    void RebuildBackdrop() {
      sky?.Dispose();
      var img = new Bitmap(Px(760), Px(98));
      using (var g = Graphics.FromImage(img)) { Begin(g, dpi); Aurora(g, 760, 98, lightBg); }
      sky = img;
    }

    void RenderFrame() {
      if (snap == null) return;
      var data = MonitorOverlay.NamedSample(snap.Reading ?? new MonitorSample(), snap.CurrentPresetName);
      var img = OverlayLayout.RenderPreview(snap.Layout, data, dpi * Math.Max(24, Math.Min(72, previewSize)) / 40f);
      frame?.Dispose();
      frame = img;
    }

    void Apply(CommandResult res, string okText) {
      if (res == null) return;
      string msg = res.Ok ? (res.Message ?? okText) : (res.Message ?? "操作失败");
      NotifyToast?.Invoke(msg, !res.Ok, false, res.Ok ? 3500 : 8000);
      Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      Begin(g, dpi);
      g.TranslateTransform(-188, 0);
      PaintMicaCanvas(g, 1032, 674);
      g.TranslateTransform(188, 0);

      Label(g, "悬浮窗", 16, 16, 200, 42, 24, Ink, true);
      Label(g, "一站配置桌面监控浮窗的开关、字号、显示器、定位与自定义外观。", 17, 58, 660, 24, 13, Muted);

      // Card 1: Preview + Launchers
      FluentCard(g, 16, 96, 801, 222, 8);
      Label(g, "实时预览", 36, 108, 100, 32, 15, Ink, true);
      string styleLabel = snap?.Layout?.Enabled == true
        ? "自定义布局"
        : (snap?.OverlayStyleName ?? MonitorOverlay.StyleName(MonitorOverlay.StyleKey));
      Label(g, styleLabel, 126, 109, 320, 30, 13, Muted);

      if (sky != null) {
        using (var ring = Round(36, 152, 760, 98, 8))
        using (var tb = new TextureBrush(sky)) {
          tb.TranslateTransform(36, 152);
          tb.ScaleTransform(1f / dpi, 1f / dpi);
          g.FillPath(tb, ring);
        }
        if (frame != null) {
          int maxW = Px(732), maxH = Px(82);
          int cx = Px(416), cy = Px(201);
          var st = g.Save();
          g.ResetTransform();
          if (frame.Width <= maxW && frame.Height <= maxH) {
            g.DrawImageUnscaled(frame, cx - frame.Width / 2, cy - frame.Height / 2);
          } else {
            float f = Math.Min((float)maxW / frame.Width, (float)maxH / frame.Height);
            int dw = Math.Max(1, (int)Math.Round(frame.Width * f)), dh = Math.Max(1, (int)Math.Round(frame.Height * f));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(frame, new Rectangle(cx - dw / 2, cy - dh / 2, dw, dh));
          }
          g.Restore(st);
        }
        Box(g, 36, 152, 760, 98, 8, Color.Transparent, CardStroke);
      }

      // Card 2: Size, Monitor & Corners
      FluentCard(g, 16, 334, 801, 314, 8);
      Label(g, "显示与定位", 36, 348, 200, 30, 15, Ink, true);
      if (snap != null && OverlayPlacement.IsCustom(snap.OverlayLoc)) {
        string cBadge = "当前为自由拖动坐标";
        float cw = BadgeWidth(g, cBadge, 220);
        Badge(g, cBadge, 796 - cw, 352, Blue, AccentText, 220);
      }

      Label(g, "字体大小", 36, 392, 120, 36, 13.5f, Ink);
      Label(g, "显示屏幕", 36, 454, 120, 34, 13.5f, Ink);
      Label(g, "四角定位", 36, 514, 120, 34, 13.5f, Ink);

      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 574, 796, 574);
      Label(g, "拖动字号滑块时上方预览即时缩放，松手后自动保存；如需任意位置可点击「拖动定位」。", 36, 592, 760, 32, 12.5f, Soft);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) { sky?.Dispose(); frame?.Dispose(); }
      base.Dispose(disposing);
    }
  }

  internal sealed class CenterSettingsPage : Panel {
    readonly float dpi;
    readonly Canvas inner;
    readonly StudioSmoothScroller scroller;
    readonly StudioToggle monCpu, monGpu, monFan, pauseOutput, autoStartToggle;
    readonly StudioButton[] metricChips = new StudioButton[6];
    readonly string[] metricKeys = {
      "ShowCPUTemp", "ShowCPUPower", "ShowCPUFrequency",
      "ShowGPUTemp", "ShowGPUPower", "ShowGPUFrequency"
    };
    readonly string[] metricLabels = {
      "CPU 温度", "CPU 功耗", "CPU 频率",
      "GPU 温度", "GPU 功耗", "GPU 频率"
    };
    readonly StudioSegmented refreshSeg, tempSeg, iconSeg;
    readonly StudioButton refreshInfoBtn, backupBtn, helpBtn;
    readonly StudioExpanderHeader sensorsHeader, gpuAppsHeader;
    readonly StudioButton sensorsToggleBtn, sensorsRefreshBtn;
    readonly StudioButton gpuAppsToggleBtn, gpuAppsRefreshBtn;
    readonly StudioScrollListBox gpuAppsList;
    readonly ContextMenuStrip gpuAppMenu = new ContextMenuStrip { ShowImageMargin = false };
    readonly ToolTip tip = new ToolTip { InitialDelay = 300, ReshowDelay = 120 };
    readonly bool previewMode;

    IControlActions actions;
    IControlDiagnostics diag;
    ControlSnapshot snap;
    DeviceInfoSnapshot devInfo;
    SensorSnapshot sensorSnap;
    GpuAppsSnapshot gpuAppsSnap;
    GpuAppEntry menuTargetApp;

    CancellationTokenSource devInfoCts, sensorCts, gpuAppsCts;
    int devInfoVer, sensorVer, gpuAppsVer;
    bool devInfoLoading, sensorsExpanded, sensorsLoading, gpuAppsExpanded, gpuAppsLoading;
    int ySensors = 730, yGpuApps = 802, yData = 874, totalHeight = 1002;
    int lastAppHoverIdx = -1;
    bool syncing;

    internal Action OpenBackup;
    internal Action<string, bool, bool, int> NotifyToast;
    internal bool IsMenuOpen => gpuAppMenu.Visible;

    internal void RefreshVisibleDiagnostics() {
      RefreshDeviceInfoAsync(true);
      if (sensorsExpanded) RefreshSensorsAsync();
      if (gpuAppsExpanded) RefreshGpuAppsAsync();
      NotifyToast?.Invoke("正在刷新本页硬件与诊断信息…", false, false, 2000);
    }

    sealed class Canvas : Panel { internal Canvas() { DoubleBuffered = true; } }

    internal CenterSettingsPage(float scale, bool preview = false) {
      dpi = scale;
      previewMode = preview;
      DoubleBuffered = true;
      BackColor = Page;
      AutoScroll = true;
      HandleCreated += (s, e) => ApplyScrollTheme(this);

      inner = new Canvas { BackColor = Page };
      inner.Size = new Size(Px(816), Px(1002));
      inner.Paint += PaintInner;
      Controls.Add(inner);
      scroller = new StudioSmoothScroller(this, inner, dpi);

      // Card 1: Hardware Monitoring (y=96, h=266)
      monCpu = Toggle("CPU 监控", 36, 146, 140, () => ToggleSource(true));
      monGpu = Toggle("GPU 监控", 206, 146, 140, () => ToggleSource(false));
      monFan = Toggle("风扇转速监控", 376, 146, 168, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetMonitorFan(monFan.Checked), monFan.Checked ? "已开启风扇转速监控" : "已关闭风扇转速监控");
      });

      for (int i = 0; i < 6; i++) {
        int idx = i;
        string key = metricKeys[i];
        var chip = Btn(metricLabels[i], null, 36 + i * 124, 206, 116, 30, () => {
          if (syncing || actions == null) return;
          bool nextVal = !metricChips[idx].Active;
          Apply(actions.SetMonitorMetric(key, nextVal), metricLabels[idx] + (nextVal ? " 已显示" : " 已隐藏"));
        }, Card);
        metricChips[i] = chip;
      }

      refreshSeg = new StudioSegmented(dpi, new[] { "标准 1s", "高刷 0.25s" }) { BackColor = Card };
      refreshSeg.SetBounds(Px(120), Px(256), Px(216), Px(32));
      refreshSeg.SelectionChanged += i => {
        if (syncing || actions == null) return;
        Apply(actions.SetRefreshHigh(i == 1), i == 1 ? "已切换至 0.25s 高频刷新" : "已切换至 1s 标准刷新");
      };
      inner.Controls.Add(refreshSeg);

      tempSeg = new StudioSegmented(dpi, new[] { "平滑温度", "原始温度" }) { BackColor = Card };
      tempSeg.SetBounds(Px(462), Px(256), Px(216), Px(32));
      tempSeg.SelectionChanged += i => {
        if (syncing || actions == null) return;
        Apply(actions.SetTempRaw(i == 1), i == 1 ? "已切换为原始瞬时温度" : "已切换为平滑温度");
      };
      inner.Controls.Add(tempSeg);

      pauseOutput = Toggle("暂停历史和壁纸更新（仅本次运行有效）", 36, 310, 420, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetPublishingPaused(pauseOutput.Checked),
          pauseOutput.Checked ? "已暂停本次历史记录与壁纸数据写入" : "已恢复历史与壁纸数据更新");
      });

      // Card 2: App Preferences (y=378, h=144)
      autoStartToggle = Toggle("开机自动启动 OSH", 36, 428, 220, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetAutoStart(autoStartToggle.Checked), autoStartToggle.Checked ? "已开启开机自启" : "已关闭开机自启");
      });

      iconSeg = new StudioSegmented(dpi, new[] { "原版图标", "自定义", "动态温度" }) { BackColor = Card };
      iconSeg.SetBounds(Px(168), Px(474), Px(316), Px(34));
      iconSeg.SelectionChanged += i => {
        if (syncing || actions == null) return;
        string mode = i == 1 ? "custom" : i == 2 ? "dynamic" : "original";
        Apply(actions.SetCustomIcon(mode), "已更新系统托盘图标样式");
      };
      inner.Controls.Add(iconSeg);

      // Card 3: Device Info (y=538, h=176)
      refreshInfoBtn = Btn("刷新信息", null, 690, 550, 92, 30, () => RefreshDeviceInfoAsync(true), Card);

      // Card 4: Collapsible Detailed Sensors (whole-row expander header + action buttons)
      sensorsHeader = new StudioExpanderHeader(dpi) {
        Title = "详细传感器与 GPU 功耗墙",
        CollapsedHint = "按需读取 IR / 环境 / PCH / VR 温度与独显功耗上限（零后台轮询）",
        RightReserve = 186,
        CollapsedReserve = 112
      };
      sensorsHeader.Toggled += ToggleSensors;
      inner.Controls.Add(sensorsHeader);

      sensorsToggleBtn = Btn("展开读取", null, 690, 742, 92, 30, ToggleSensors, Card);
      sensorsRefreshBtn = Btn("刷新", null, 612, 742, 70, 30, RefreshSensorsAsync, Card);
      sensorsRefreshBtn.Visible = false;
      sensorsToggleBtn.BringToFront();
      sensorsRefreshBtn.BringToFront();

      // Card 5: Collapsible Read-Only GPU Apps List (whole-row expander header + action buttons)
      gpuAppsHeader = new StudioExpanderHeader(dpi) {
        Title = "独显运行应用（只读）",
        CollapsedHint = "排障查看当前占用 NVIDIA 独显的进程列表（仅展开时查询）",
        RightReserve = 186,
        CollapsedReserve = 112
      };
      gpuAppsHeader.Toggled += ToggleGpuApps;
      inner.Controls.Add(gpuAppsHeader);

      gpuAppsToggleBtn = Btn("展开查询", null, 690, 814, 92, 30, ToggleGpuApps, Card);
      gpuAppsRefreshBtn = Btn("刷新", null, 612, 814, 70, 30, RefreshGpuAppsAsync, Card);
      gpuAppsRefreshBtn.Visible = false;
      gpuAppsToggleBtn.BringToFront();
      gpuAppsRefreshBtn.BringToFront();

      gpuAppsList = new StudioScrollListBox {
        BorderStyle = BorderStyle.None,
        DrawMode = DrawMode.OwnerDrawFixed,
        ItemHeight = Px(30),
        IntegralHeight = false,
        BackColor = Card,
        ForeColor = Ink,
        Visible = false
      };
      gpuAppsList.DrawItem += DrawGpuAppItem;
      gpuAppsList.MouseMove += OnGpuAppsMouseMove;
      gpuAppsList.MouseDown += OnGpuAppsMouseDown;
      gpuAppsList.MouseLeave += (s, e) => { lastAppHoverIdx = -1; tip.Hide(gpuAppsList); };
      inner.Controls.Add(gpuAppsList);

      gpuAppMenu.Renderer = new StudioMenuRenderer();
      gpuAppMenu.HandleCreated += (s, e) => ApplySmallCorners(gpuAppMenu.Handle);
      gpuAppMenu.Items.Add("复制进程名称", null, (s, e) => CopyAppText(menuTargetApp?.Name, "已复制进程名称"));
      gpuAppMenu.Items.Add("复制 PID", null, (s, e) => CopyAppText(menuTargetApp != null ? menuTargetApp.Pid.ToString() : null, "已复制 PID"));
      gpuAppMenu.Items.Add("复制完整路径", null, (s, e) => CopyAppText(menuTargetApp?.FullPath, "已复制完整路径"));
      gpuAppMenu.Items.Add(new ToolStripSeparator());
      gpuAppMenu.Items.Add("打开文件所在位置", null, (s, e) => RevealAppInExplorer(menuTargetApp));

      // Card 6: Data & Support (dynamic Y)
      backupBtn = Btn("备份与恢复设置…", "backup", 36, 918, 162, 34, () => OpenBackup?.Invoke(), Card);
      helpBtn = Btn("帮助与使用说明", "info", 210, 918, 152, 34, () => actions?.OpenHelp(), Card);

      RelayoutCards();
    }

    int Px(int v) => (int)Math.Round(v * dpi);

    StudioToggle Toggle(string text, int x, int y, int w, Action onChange) {
      var t = new StudioToggle(dpi) { Text = text, BackColor = Card };
      t.SetBounds(Px(x), Px(y), Px(w), Px(30));
      t.CheckedChanged += (s, e) => onChange();
      inner.Controls.Add(t);
      return t;
    }

    StudioButton Btn(string text, string glyph, int x, int y, int w, int h, Action click, Color bg) {
      var b = new StudioButton(dpi, text, glyph, click) { BackColor = bg };
      b.SetBounds(Px(x), Px(y), Px(w), Px(h));
      inner.Controls.Add(b);
      return b;
    }

    void SyncExpanderHeaders() {
      sensorsHeader.Expanded = sensorsExpanded;
      sensorsHeader.MetaText = !string.IsNullOrEmpty(sensorSnap?.UpdatedAt) ? $"更新于 {sensorSnap.UpdatedAt}" : "";
      sensorsHeader.BadgeText = sensorsLoading ? "读取中…" : "";
      sensorsHeader.BadgeTint = Blue;
      sensorsHeader.BadgeInk = AccentText;
      sensorsHeader.Invalidate();

      gpuAppsHeader.Expanded = gpuAppsExpanded;
      gpuAppsHeader.MetaText = !string.IsNullOrEmpty(gpuAppsSnap?.UpdatedAt) ? $"更新于 {gpuAppsSnap.UpdatedAt}" : "";
      if (gpuAppsLoading) {
        gpuAppsHeader.BadgeText = "查询中…";
        gpuAppsHeader.BadgeTint = Blue;
        gpuAppsHeader.BadgeInk = AccentText;
      } else if (gpuAppsSnap?.Ok == true) {
        int cnt = gpuAppsSnap.Apps?.Length ?? 0;
        gpuAppsHeader.BadgeText = cnt > 0 ? $"检测到 {cnt} 个进程" : "当前无独显占用进程";
        gpuAppsHeader.BadgeTint = cnt > 0 ? Blue : Success;
        gpuAppsHeader.BadgeInk = cnt > 0 ? AccentText : Success;
      } else if (gpuAppsSnap != null && !gpuAppsSnap.Ok) {
        gpuAppsHeader.BadgeText = "查询失败";
        gpuAppsHeader.BadgeTint = Danger;
        gpuAppsHeader.BadgeInk = Danger;
      } else {
        gpuAppsHeader.BadgeText = "";
      }
      gpuAppsHeader.Invalidate();
    }

    void RelayoutCards() {
      ySensors = 730;
      int sensorH = sensorsExpanded ? 186 : 56;
      sensorsHeader.SetBounds(Px(18), Px(ySensors + 3), Px(782), Px(50));
      sensorsToggleBtn.Text = sensorsExpanded ? "收起" : "展开读取";
      sensorsToggleBtn.SetBounds(Px(690), Px(ySensors + 13), Px(92), Px(30));
      sensorsRefreshBtn.Visible = sensorsExpanded;
      sensorsRefreshBtn.SetBounds(Px(612), Px(ySensors + 13), Px(70), Px(30));
      sensorsToggleBtn.BringToFront();
      sensorsRefreshBtn.BringToFront();

      yGpuApps = ySensors + sensorH + 16;
      int appsH = gpuAppsExpanded ? 304 : 56;
      gpuAppsHeader.SetBounds(Px(18), Px(yGpuApps + 3), Px(782), Px(50));
      gpuAppsToggleBtn.Text = gpuAppsExpanded ? "收起" : "展开查询";
      gpuAppsToggleBtn.SetBounds(Px(690), Px(yGpuApps + 13), Px(92), Px(30));
      gpuAppsRefreshBtn.Visible = gpuAppsExpanded;
      gpuAppsRefreshBtn.SetBounds(Px(612), Px(yGpuApps + 13), Px(70), Px(30));
      gpuAppsToggleBtn.BringToFront();
      gpuAppsRefreshBtn.BringToFront();
      gpuAppsList.Visible = gpuAppsExpanded && gpuAppsSnap?.Ok == true && gpuAppsSnap.Apps != null && gpuAppsSnap.Apps.Length > 0;
      gpuAppsList.SetBounds(Px(38), Px(yGpuApps + 62), Px(742), Px(200));

      yData = yGpuApps + appsH + 16;
      backupBtn.SetBounds(Px(36), Px(yData + 44), Px(162), Px(34));
      helpBtn.SetBounds(Px(210), Px(yData + 44), Px(152), Px(34));

      totalHeight = yData + 104 + 24;
      inner.Size = new Size(Px(816), Px(totalHeight));
      scroller.ClampToBounds();
      SyncExpanderHeaders();
      inner.Invalidate();
    }

    void ToggleSensors() {
      sensorsExpanded = !sensorsExpanded;
      if (sensorsExpanded && sensorSnap == null && !sensorsLoading) RefreshSensorsAsync();
      else if (!sensorsExpanded) CancelSensorsQuery();
      RelayoutCards();
    }

    void ToggleGpuApps() {
      gpuAppsExpanded = !gpuAppsExpanded;
      if (gpuAppsExpanded && gpuAppsSnap == null && !gpuAppsLoading) RefreshGpuAppsAsync();
      else if (!gpuAppsExpanded) CancelGpuAppsQuery();
      RelayoutCards();
    }

    static void CancelCts(ref CancellationTokenSource cts, ref bool loading) {
      try { cts?.Cancel(); } catch { }
      try { cts?.Dispose(); } catch { }
      cts = null;
      loading = false;
    }

    void CancelDeviceInfoQuery() {
      ++devInfoVer;
      CancelCts(ref devInfoCts, ref devInfoLoading);
      if (!IsDisposed && !Disposing && refreshInfoBtn != null) {
        refreshInfoBtn.Enabled = true;
        refreshInfoBtn.Text = "刷新信息";
      }
    }

    void CancelSensorsQuery() {
      ++sensorVer;
      CancelCts(ref sensorCts, ref sensorsLoading);
      if (!IsDisposed && !Disposing && sensorsRefreshBtn != null) {
        sensorsRefreshBtn.Enabled = true;
        sensorsRefreshBtn.Text = "刷新";
      }
    }

    void CancelGpuAppsQuery() {
      ++gpuAppsVer;
      CancelCts(ref gpuAppsCts, ref gpuAppsLoading);
      if (!IsDisposed && !Disposing && gpuAppsRefreshBtn != null) {
        gpuAppsRefreshBtn.Enabled = true;
        gpuAppsRefreshBtn.Text = "刷新";
      }
    }

    internal void Bind(IControlActions ctrl) {
      actions = ctrl;
      diag = ctrl as IControlDiagnostics;
      bool hasNv = actions?.Capabilities?.HasNvidiaGpu != false;
      monGpu.Enabled = hasNv;
      for (int i = 3; i < 6; i++) metricChips[i].Enabled = hasNv;
    }

    internal void EnsureDeviceInfo() {
      if (devInfo == null && !devInfoLoading) RefreshDeviceInfoAsync(false);
    }

    internal void OnTabDeactivated() {
      scroller?.SyncExternal();
      CancelDeviceInfoQuery();
      CancelSensorsQuery();
      CancelGpuAppsQuery();
    }

    async void RefreshDeviceInfoAsync(bool force) {
      if (actions == null || IsDisposed || Disposing) return;
      if (diag == null) {
        devInfo = actions.GetDeviceInfo(force);
        inner.Invalidate();
        return;
      }
      CancelDeviceInfoQuery();
      int ver = ++devInfoVer;
      var cts = new CancellationTokenSource();
      devInfoCts = cts;
      devInfoLoading = true;
      refreshInfoBtn.Enabled = false;
      refreshInfoBtn.Text = "读取中…";
      inner.Invalidate();

      DeviceInfoSnapshot res = null;
      try { res = await diag.GetDeviceInfoAsync(force, cts.Token); } catch { }
      if (IsDisposed || Disposing || ver != devInfoVer || !ReferenceEquals(devInfoCts, cts)) return;
      devInfoLoading = false;
      refreshInfoBtn.Enabled = true;
      refreshInfoBtn.Text = "刷新信息";
      if (res != null && !cts.IsCancellationRequested) devInfo = res;
      inner.Invalidate();
    }

    async void RefreshSensorsAsync() {
      if (diag == null || IsDisposed || Disposing) return;
      CancelSensorsQuery();
      int ver = ++sensorVer;
      var cts = new CancellationTokenSource();
      sensorCts = cts;
      sensorsLoading = true;
      sensorsRefreshBtn.Enabled = false;
      sensorsRefreshBtn.Text = "读取…";
      SyncExpanderHeaders();
      inner.Invalidate();

      SensorSnapshot res = null;
      try { res = await diag.ReadSensorsAsync(cts.Token); } catch { }
      if (IsDisposed || Disposing || ver != sensorVer || !ReferenceEquals(sensorCts, cts) || !sensorsExpanded) return;
      sensorsLoading = false;
      sensorsRefreshBtn.Enabled = true;
      sensorsRefreshBtn.Text = "刷新";
      if (res != null && (res.Ok || res.Error != "已取消")) sensorSnap = res;
      SyncExpanderHeaders();
      inner.Invalidate();
    }

    async void RefreshGpuAppsAsync() {
      if (diag == null || IsDisposed || Disposing) return;
      CancelGpuAppsQuery();
      int ver = ++gpuAppsVer;
      var cts = new CancellationTokenSource();
      gpuAppsCts = cts;
      gpuAppsLoading = true;
      gpuAppsRefreshBtn.Enabled = false;
      gpuAppsRefreshBtn.Text = "查询…";
      SyncExpanderHeaders();
      inner.Invalidate();

      GpuAppsSnapshot res = null;
      try { res = await diag.ReadGpuAppsAsync(cts.Token); } catch { }
      if (IsDisposed || Disposing || ver != gpuAppsVer || !ReferenceEquals(gpuAppsCts, cts) || !gpuAppsExpanded) return;
      gpuAppsLoading = false;
      gpuAppsRefreshBtn.Enabled = true;
      gpuAppsRefreshBtn.Text = "刷新";
      if (res != null && (res.Ok || res.Error != "已取消")) {
        gpuAppsSnap = res;
        gpuAppsList.BeginUpdate();
        gpuAppsList.Items.Clear();
        if (res.Ok && res.Apps != null) {
          foreach (var app in res.Apps) gpuAppsList.Items.Add(app);
        }
        gpuAppsList.EndUpdate();
      }
      RelayoutCards();
    }

    void DrawGpuAppItem(object sender, DrawItemEventArgs e) {
      if (e.Index < 0 || e.Index >= gpuAppsList.Items.Count) return;
      var app = gpuAppsList.Items[e.Index] as GpuAppEntry;
      if (app == null) return;
      var g = e.Graphics;
      bool sel = (e.State & DrawItemState.Selected) != 0;
      using (var bg = new SolidBrush(sel ? Selected : Card)) g.FillRectangle(bg, e.Bounds);

      int padX = Px(10);
      int pidW = Px(108);
      using (var fName = new Font("Microsoft YaHei UI", 9f))
      using (var fPid = new Font("Segoe UI", 9f)) {
        var nameRect = new Rectangle(e.Bounds.X + padX, e.Bounds.Y, e.Bounds.Width - padX * 2 - pidW, e.Bounds.Height);
        var pidRect = new Rectangle(e.Bounds.Right - padX - pidW, e.Bounds.Y, pidW, e.Bounds.Height);
        TextRenderer.DrawText(g, app.Name ?? "—", fName, nameRect, Ink,
          TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, "PID " + app.Pid, fPid, pidRect, Soft,
          TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
      }
      using (var pen = new Pen(Divider, 1f))
        g.DrawLine(pen, e.Bounds.X + padX, e.Bounds.Bottom - 1, e.Bounds.Right - padX, e.Bounds.Bottom - 1);
    }

    void OnGpuAppsMouseDown(object sender, MouseEventArgs e) {
      if (e.Button != MouseButtons.Right) return;
      int idx = gpuAppsList.IndexFromPoint(e.Location);
      if (idx < 0 || idx >= gpuAppsList.Items.Count) return;
      gpuAppsList.SelectedIndex = idx;
      menuTargetApp = gpuAppsList.Items[idx] as GpuAppEntry;
      if (menuTargetApp == null) return;

      bool hasValidPath = TryNormalizeLocalFilePath(menuTargetApp.FullPath, out _);
      gpuAppMenu.BackColor = Card;
      gpuAppMenu.Items[0].Enabled = !string.IsNullOrWhiteSpace(menuTargetApp.Name);
      gpuAppMenu.Items[1].Enabled = menuTargetApp.Pid > 0;
      gpuAppMenu.Items[2].Enabled = !string.IsNullOrWhiteSpace(menuTargetApp.FullPath) && !string.Equals(menuTargetApp.FullPath, "N/A", StringComparison.OrdinalIgnoreCase);
      gpuAppMenu.Items[4].Enabled = !previewMode && hasValidPath;
      foreach (ToolStripItem mi in gpuAppMenu.Items) {
        if (mi is ToolStripMenuItem) {
          mi.ForeColor = mi.Enabled ? Ink : TextDisabled;
          mi.Padding = new Padding(12, 6, 14, 6);
        }
      }
      gpuAppMenu.Show(gpuAppsList, e.Location);
    }

    // Pure lexical & drive-type check (zero File.Exists I/O on UI thread while popping context menu).
    static bool TryNormalizeLocalFilePath(string path, out string normalized) {
      normalized = null;
      if (string.IsNullOrWhiteSpace(path) || string.Equals(path, "N/A", StringComparison.OrdinalIgnoreCase)) return false;
      string trimmed = path.Trim();
      if (trimmed.Length < 4 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/')) return false;
      if (trimmed.IndexOf('"') >= 0 || trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
      try {
        string full = Path.GetFullPath(trimmed);
        if (full.Length < 4 || !char.IsLetter(full[0]) || full[1] != ':' || full[2] != '\\') return false;
        string root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var drive = new DriveInfo(root);
        if (drive.DriveType == DriveType.Network || drive.DriveType == DriveType.Unknown || drive.DriveType == DriveType.NoRootDirectory) return false;
        normalized = full;
        return true;
      } catch {
        return false;
      }
    }

    void CopyAppText(string value, string okText) {
      if (string.IsNullOrWhiteSpace(value)) return;
      try {
        Clipboard.SetText(value);
        NotifyToast?.Invoke(okText, false, false, 2500);
      } catch {
        NotifyToast?.Invoke("无法访问系统剪贴板", true, false, 5000);
      }
    }

    void RevealAppInExplorer(GpuAppEntry app) {
      if (previewMode || app == null || !TryNormalizeLocalFilePath(app.FullPath, out string fullPath)) return;
      try {
        if (!File.Exists(fullPath)) {
          NotifyToast?.Invoke("目标可执行文件已不存在或无权访问", false, true, 4000);
          return;
        }
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo {
          FileName = explorer,
          Arguments = "/select,\"" + fullPath + "\"",
          UseShellExecute = false
        });
      } catch {
        NotifyToast?.Invoke("无法打开文件所在位置", true, false, 5000);
      }
    }

    void OnGpuAppsMouseMove(object sender, MouseEventArgs e) {
      int idx = gpuAppsList.IndexFromPoint(e.Location);
      if (idx == lastAppHoverIdx) return;
      lastAppHoverIdx = idx;
      if (idx >= 0 && idx < gpuAppsList.Items.Count && gpuAppsList.Items[idx] is GpuAppEntry app) {
        string text = string.IsNullOrWhiteSpace(app.FullPath) ? $"{app.Name} (PID {app.Pid})" : $"{app.FullPath}\nPID: {app.Pid}";
        tip.SetToolTip(gpuAppsList, text);
      } else {
        tip.SetToolTip(gpuAppsList, "");
      }
    }

    internal void UpdateState(ControlSnapshot next) {
      if (next == null) return;
      snap = next;
      syncing = true;
      try {
        monCpu.SetCheckedSilent(next.MonitorCpu);
        monGpu.SetCheckedSilent(next.MonitorGpu);
        monFan.SetCheckedSilent(next.MonitorFan);
        bool[] vals = {
          next.ShowCpuTemp, next.ShowCpuPower, next.ShowCpuFreq,
          next.ShowGpuTemp, next.ShowGpuPower, next.ShowGpuFreq
        };
        for (int i = 0; i < 6; i++) { metricChips[i].Active = vals[i]; metricChips[i].Invalidate(); }
        refreshSeg.SetIndexSilent(next.RefreshHigh ? 1 : 0);
        tempSeg.SetIndexSilent(next.TempRaw ? 1 : 0);
        pauseOutput.SetCheckedSilent(next.PublishingPaused);
        autoStartToggle.SetCheckedSilent(next.AutoStart);
        int iconIdx = next.CustomIcon == "custom" ? 1 : next.CustomIcon == "dynamic" ? 2 : 0;
        iconSeg.SetIndexSilent(iconIdx);
      } finally {
        syncing = false;
      }
      inner.Invalidate();
    }

    internal void RefreshTheme() {
      BackColor = Page;
      ApplyScrollTheme(this);
      inner.BackColor = Page;
      foreach (Control c in inner.Controls) {
        c.BackColor = Card;
        if (c == gpuAppsList) { c.ForeColor = Ink; gpuAppsList.RefreshScrollTheme(); }
        c.Invalidate();
      }
      SyncExpanderHeaders();
      inner.Invalidate();
    }

    const int WmMouseWheel = 0x020A;

    protected override void WndProc(ref Message m) {
      if (m.Msg == WmMouseWheel) {
        int delta = (short)((long)m.WParam >> 16);
        if (scroller != null && scroller.HandleMouseWheel(delta)) return;
      }
      base.WndProc(ref m);
    }

    protected override void OnScroll(ScrollEventArgs se) {
      base.OnScroll(se);
      scroller?.SyncExternal();
    }

    protected override void OnMouseWheel(MouseEventArgs e) {
      if (scroller != null && scroller.HandleMouseWheel(e.Delta)) return;
      base.OnMouseWheel(e);
      scroller?.InvalidateVisibleViewport();
    }

    void ToggleSource(bool isCpu) {
      if (syncing || actions == null) return;
      var res = isCpu ? actions.SetMonitorCpu(monCpu.Checked) : actions.SetMonitorGpu(monGpu.Checked);
      Apply(res, (isCpu ? "CPU" : "GPU") + ((isCpu ? monCpu.Checked : monGpu.Checked) ? " 监控已开启" : " 监控已关闭"));
    }

    void Apply(CommandResult res, string okText) {
      if (res == null) return;
      string msg = res.Ok ? (res.Message ?? okText) : (res.Message ?? "操作失败");
      NotifyToast?.Invoke(msg, !res.Ok, false, res.Ok ? 3500 : 8000);
      if (!res.Ok && snap != null) UpdateState(snap);
      else inner.Invalidate();
    }

    void PaintInner(object sender, PaintEventArgs e) {
      var g = e.Graphics;
      Begin(g, dpi);
      PaintSubPageMica(g, -AutoScrollPosition.Y / dpi, totalHeight);

      Label(g, "系统与设置", 16, 16, 240, 42, 24, Ink, true);
      Label(g, "管理硬件传感器采集、托盘偏好、设备详情以及按需诊断。", 17, 58, 560, 24, 13, Muted);

      // Card 1: Hardware Monitoring
      FluentCard(g, 16, 96, 786, 266, 8);
      Label(g, "硬件监控与采集", 36, 108, 220, 30, 15, Ink, true);
      Label(g, "托盘悬停显示项（自定义预设独立保存）", 36, 182, 340, 20, 12, Soft);
      Label(g, "刷新频率", 36, 256, 78, 32, 13, Muted);
      Label(g, "温度模式", 380, 256, 78, 32, 13, Muted);
      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 300, 782, 300);

      // Card 2: App Preferences
      FluentCard(g, 16, 378, 786, 144, 8);
      Label(g, "应用偏好", 36, 390, 200, 30, 15, Ink, true);
      Label(g, "系统托盘图标", 36, 474, 120, 34, 13, Muted);
      Label(g, "动态温度图标将直接以数字显示实时温度", 500, 474, 282, 34, 12, Soft);

      // Card 3: Device Info
      FluentCard(g, 16, 538, 786, 176, 8);
      Label(g, "设备信息", 36, 550, 180, 30, 15, Ink, true);
      if (devInfoLoading && devInfo == null) {
        Label(g, "正在后台读取本机硬件与 BIOS 信息…", 36, 616, 500, 28, 13, Muted);
      } else {
        var d = devInfo ?? new DeviceInfoSnapshot();
        DrawKv(g, "设备型号", d.Model, 36, 594, 352);
        DrawKv(g, "BIOS 版本", d.BiosVersion, 412, 594, 366);
        DrawKv(g, "处理器", d.CpuModel, 36, 628, 352);
        DrawKv(g, "独立显卡", d.GpuModel, 412, 628, 366);
        DrawKv(g, "电源 / TjMax", $"{d.AdapterPower}  ·  CPU {d.CpuTjMax} / GPU {d.GpuTjMax}", 36, 662, 352);
        DrawKv(g, "PawnIO 驱动", d.PawnIoState, 412, 662, 366);
      }

      // Card 4: Collapsible Detailed Sensors (ySensors) — header rendered by interactive StudioExpanderHeader
      int sensorH = sensorsExpanded ? 186 : 56;
      FluentCard(g, 16, ySensors, 786, sensorH, 8);
      if (sensorsExpanded) {
        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, ySensors + 54, 782, ySensors + 54);
        if (sensorsLoading && sensorSnap == null) {
          Label(g, "正在读取主板传感器与 NVIDIA 功耗墙…", 36, ySensors + 94, 520, 28, 13, Muted);
        } else if (sensorSnap != null && !sensorSnap.Ok) {
          Label(g, sensorSnap.Error ?? "读取失败", 36, ySensors + 94, 700, 28, 13, Danger);
        } else {
          var ss = sensorSnap ?? new SensorSnapshot();
          DrawSensorTile(g, "IR 主板", ss.IrTemp, 36, ySensors + 64, 178);
          DrawSensorTile(g, "环境温度", ss.AmbientTemp, 226, ySensors + 64, 178);
          DrawSensorTile(g, "PCH 芯片", ss.PchTemp, 416, ySensors + 64, 178);
          DrawSensorTile(g, "VR 供电", ss.VrTemp, 606, ySensors + 64, 176);

          Label(g, "GPU 实时功耗墙", 36, ySensors + 144, 126, 26, 13, Soft);
          Label(g, ss.GpuPowerLimit ?? "—", 168, ySensors + 144, 240, 26, 13.5f, Ink, true, StringAlignment.Near, "Segoe UI");
          Label(g, "仅展开或点「刷新」时读取一次，不影响日常后台占用", 420, ySensors + 145, 362, 24, 11.5f, Soft, false, StringAlignment.Far);
        }
      }

      // Card 5: Collapsible Read-Only GPU Apps List (yGpuApps) — header rendered by interactive StudioExpanderHeader
      int appsH = gpuAppsExpanded ? 304 : 56;
      FluentCard(g, 16, yGpuApps, 786, appsH, 8);
      if (gpuAppsExpanded) {
        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yGpuApps + 54, 782, yGpuApps + 54);

        if (gpuAppsLoading && gpuAppsSnap == null) {
          Label(g, "正在查询当前占用独立显卡的进程…", 36, yGpuApps + 144, 520, 28, 13, Muted);
        } else if (gpuAppsSnap != null && !gpuAppsSnap.Ok) {
          Label(g, gpuAppsSnap.Error ?? "独显进程查询失败", 36, yGpuApps + 144, 730, 28, 13, Danger);
        } else if (gpuAppsSnap?.Apps == null || gpuAppsSnap.Apps.Length == 0) {
          Label(g, "当前未通过 NVIDIA 驱动查询到占用独显的活动进程（部分独立图形句柄可能未暴露）。", 36, yGpuApps + 144, 730, 28, 13, Muted);
        } else {
          Box(g, 36, yGpuApps + 60, 746, 204, 6, Color.Transparent, CardStroke);
        }

        string note = !string.IsNullOrEmpty(gpuAppsSnap?.SourceNote)
          ? gpuAppsSnap.SourceNote + " · 右键行可复制名称/PID/路径"
          : "悬停查看路径 · 右键可复制名称/PID/路径或定位文件 · 结束进程保留在托盘菜单";
        Label(g, note, 36, yGpuApps + 272, 746, 22, 11.5f, Soft);
      }

      // Card 6: Data & Support (yData)
      FluentCard(g, 16, yData, 786, 104, 8);
      Label(g, "数据与支持", 36, yData + 10, 180, 26, 14.5f, Ink, true);
      Label(g, "退出程序、语言切换与底层超频专家项保留在托盘右键菜单。", 384, yData + 44, 398, 34, 12, Soft, false, StringAlignment.Far);
    }

    static void DrawSensorTile(Graphics g, string label, string value, float x, float y, float w) {
      Box(g, x, y, w, 66, 6, ControlFill, CardStroke);
      Label(g, label, x + 12, y + 8, w - 24, 20, 12, Soft);
      Label(g, string.IsNullOrEmpty(value) ? "—" : value, x + 12, y + 30, w - 24, 28, 16, Ink, true, StringAlignment.Near, "Segoe UI");
    }

    static void DrawKv(Graphics g, string key, string val, float x, float y, float totalW) {
      Label(g, key, x, y, 88, 26, 12.5f, Soft);
      Label(g, val ?? "—", x + 92, y, totalW - 92, 26, 12.5f, Ink, false, StringAlignment.Near);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        scroller?.Dispose();
        OnTabDeactivated();
        gpuAppMenu.Dispose();
        tip.Dispose();
      }
      base.Dispose(disposing);
    }
  }
}
