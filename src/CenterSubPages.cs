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
    readonly StudioSegmented cornerSeg;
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
      visibleToggle.SetBounds(Px(552), Px(110), Px(130), Px(BtnHeight));
      visibleToggle.CheckedChanged += (s, e) => {
        if (syncing || actions == null) return;
        Apply(actions.SetOverlayVisible(visibleToggle.Checked), visibleToggle.Checked ? "已显示桌面悬浮窗" : "已隐藏桌面悬浮窗");
      };
      Controls.Add(visibleToggle);

      bgBtn = Btn(lightBg ? "深色背景" : "浅色背景", null, 690, 110, 92, BtnHeight, () => {
        lightBg = !lightBg;
        bgBtn.Text = lightBg ? "深色背景" : "浅色背景";
        RebuildBackdrop();
        Invalidate();
      }, Card);

      styleBtn = Btn("外观图库", "style", 36, 266, 124, BtnHeight, () => OpenStyleGallery?.Invoke(), Card);
      moveBtn = Btn("拖动定位", "move", 170, 266, 124, BtnHeight, () => OpenMoveLocator?.Invoke(), Card);
      layoutBtn = Btn("编辑自定义布局", "layout", 628, 266, 154, BtnHeight, () => OpenLayoutEditor?.Invoke(), Card);
      layoutBtn.Primary = true;

      // Card 2 (16, 334, 786, 254): SettingsRow layout for Font Size, Monitor, Corners (all right-aligned to x=782)
      sizeSlider = new StudioSlider(dpi, 24, 72, " px", () => Mint) {
        BackColor = Card, Step = 4, LabelWidth = 58
      };
      sizeSlider.SetBounds(Px(232), Px(401), Px(550), Px(36));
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
      screenChoice.SetBounds(Px(232), Px(465), Px(376), Px(BtnHeight));
      screenChoice.SelectedIndexChanged += (s, e) => {
        if (syncing || actions == null) return;
        Apply(actions.SetOverlayScreen(screenChoice.SelectedItem ?? ""), "已更新浮窗显示屏幕");
      };
      Controls.Add(screenChoice);

      resetPosBtn = Btn("重置主屏右上角", null, 618, 465, 164, BtnHeight, () => {
        if (actions == null) return;
        Apply(actions.ResetOverlayPosition(), "已重置到主屏右上角");
      }, Card);

      cornerSeg = new StudioSegmented(dpi, cornerNames) { BackColor = Card };
      cornerSeg.SetBounds(Px(354), Px(527), Px(428), Px(BtnHeight));
      cornerSeg.SelectionChanged += idx => {
        if (syncing || actions == null || idx < 0 || idx >= cornerKeys.Length) return;
        Apply(actions.SetOverlayCorner(cornerKeys[idx]), "已定位至" + cornerNames[idx]);
      };
      Controls.Add(cornerSeg);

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
        int cIdx = Array.IndexOf(cornerKeys, next.OverlayLoc ?? "");
        if (cIdx >= 0) cornerSeg.SetIndexSilent(cIdx);
        else cornerSeg.ClearSelectionSilent("当前为自由拖动坐标");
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
      cornerSeg.BackColor = Card; cornerSeg.Invalidate();
      RebuildBackdrop();
      Invalidate();
    }

    void RebuildBackdrop() {
      sky?.Dispose();
      var img = new Bitmap(Px(746), Px(98));
      using (var g = Graphics.FromImage(img)) { Begin(g, dpi); Aurora(g, 746, 98, lightBg); }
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

      Label(g, "悬浮窗", 16, 14, 200, 42, FontTitle, Ink, true);
      Label(g, "一站配置桌面监控浮窗的开关、字号、显示器、定位与自定义外观。", 17, 58, 660, 24, FontBody, Muted);

      // Card 1: Preview + Launchers (16, 96, 786, 222)
      FluentCard(g, 16, 96, SubPageCardW, 222, CardRadius);
      Label(g, "实时预览", 36, 112, 100, 28, FontCardTitle, Ink, true);
      string styleLabel = snap?.Layout?.Enabled == true
        ? "自定义布局"
        : (snap?.OverlayStyleName ?? MonitorOverlay.StyleName(MonitorOverlay.StyleKey));
      Label(g, styleLabel, 126, 112, 320, 28, FontBody, Muted);

      if (sky != null) {
        using (var ring = Round(36, 152, 746, 98, CardRadius))
        using (var tb = new TextureBrush(sky)) {
          tb.TranslateTransform(36, 152);
          tb.ScaleTransform(1f / dpi, 1f / dpi);
          g.FillPath(tb, ring);
        }
        if (frame != null) {
          int maxW = Px(720), maxH = Px(82);
          int cx = Px(409), cy = Px(201);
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
        Box(g, 36, 152, 746, 98, CardRadius, Color.Transparent, CardStroke);
      }

      // Card 2: Size, Monitor & Corners (16, 334, 786, 254)
      FluentCard(g, 16, 334, SubPageCardW, 254, CardRadius);
      Label(g, "显示与定位", 36, 350, 200, 28, FontCardTitle, Ink, true);
      if (snap != null && OverlayPlacement.IsCustom(snap.OverlayLoc)) {
        string cBadge = "当前为自由拖动坐标";
        float cw = BadgeWidth(g, cBadge, 220);
        Badge(g, cBadge, 782 - cw, 353, null, null, 220);
      }

      SettingsRow(g, 36, 390, 746, "字体大小", "拖动即时缩放，松手自动保存", 564, true, 58);
      SettingsRow(g, 36, 452, 746, "显示屏幕", "选择悬浮窗所在显示器", 564, true, 58);
      SettingsRow(g, 36, 514, 746, "四角定位", "任意位置请使用上方「拖动定位」", 442, false, 58);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) { sky?.Dispose(); frame?.Dispose(); }
      base.Dispose(disposing);
    }
  }

  internal sealed class CenterSettingsPage : Panel, IStudioWheelTarget {
    readonly float dpi;
    readonly Canvas inner;
    readonly StudioSmoothScroller scroller;
    readonly StudioToggle monCpu, monGpu, monFan, pauseOutput, noticeToggle, autoStartToggle, trayScrollToggle, powerAutoToggle;
    readonly StudioChoice powerAcChoice, powerBatChoice;
    readonly StudioSegmented powerDelaySeg;
    readonly int[] powerDelayValues = { 0, 3, 5, 10 };
    readonly StudioButton[] metricChips = new StudioButton[6];
    readonly string[] metricKeys = {
      "ShowCPUTemp", "ShowCPUPower", "ShowCPUFrequency",
      "ShowGPUTemp", "ShowGPUPower", "ShowGPUFrequency"
    };
    readonly string[] metricLabels = {
      "CPU 温度", "CPU 功耗", "CPU 频率",
      "GPU 温度", "GPU 功耗", "GPU 频率"
    };
    readonly StudioSegmented refreshSeg, tempSeg, themeSeg, iconSeg;
    readonly StudioButton refreshInfoBtn, backupBtn, helpBtn;
    readonly StudioExpanderHeader sensorsHeader, gpuAppsHeader;
    readonly StudioButton sensorsToggleBtn, sensorsRefreshBtn;
    readonly StudioButton gpuAppsToggleBtn, gpuAppsRefreshBtn;
    readonly StudioScrollListBox gpuAppsList;
    readonly ContextMenuStrip gpuAppMenu = new ContextMenuStrip { ShowImageMargin = false };
    readonly StudioToolTip tip = new StudioToolTip(300, 120);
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
    float sensorAnimH = 56f, appsAnimH = 56f;
    const int YCard2 = 564;
    const int YCardPower = 912;
    const int YDevInfo = 1152;
    int ySensors = 1344, yGpuApps = 1416, yData = 1488, totalHeight = 1616;
    int lastAppHoverIdx = -1;
    bool syncing;

    internal Action OpenBackup;
    internal Action<string> RequestSetTheme;
    internal Action<bool> RequestSetNotice;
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
      AutoScroll = false;

      inner = new Canvas { BackColor = Page };
      inner.Size = new Size(Px(844), Px(1322));
      inner.Paint += PaintInner;
      Controls.Add(inner);
      scroller = new StudioSmoothScroller(this, inner, dpi);

      // Card 1: Hardware Monitoring (y=96, h=452) — unified Win11 SettingsRow layout, all controls right-aligned to x=782
      monCpu = Toggle("", 738, 159, 44, () => ToggleSource(true));
      monCpu.AccessibleName = "CPU 监控";
      monGpu = Toggle("", 738, 211, 44, () => ToggleSource(false));
      monGpu.AccessibleName = "GPU 监控";
      monFan = Toggle("", 738, 263, 44, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetMonitorFan(monFan.Checked), monFan.Checked ? "已开启风扇转速监控" : "已关闭风扇转速监控");
      });
      monFan.AccessibleName = "风扇转速监控";

      for (int i = 0; i < 6; i++) {
        int idx = i;
        string key = metricKeys[i];
        int cw = i == 5 ? 121 : 119;
        var chip = Btn(metricLabels[i], null, 36 + i * 125, 340, cw, BtnHeight, () => {
          if (syncing || actions == null) return;
          bool nextVal = !metricChips[idx].Active;
          Apply(actions.SetMonitorMetric(key, nextVal), metricLabels[idx] + (nextVal ? " 已显示" : " 已隐藏"));
        }, Card);
        chip.CheckChip = true;
        metricChips[i] = chip;
      }

      refreshSeg = new StudioSegmented(dpi, new[] { "标准 1s", "高刷 0.25s" }) { BackColor = Card };
      refreshSeg.SetBounds(Px(562), Px(392), Px(220), Px(BtnHeight));
      refreshSeg.SelectionChanged += i => {
        if (syncing || actions == null) return;
        Apply(actions.SetRefreshHigh(i == 1), i == 1 ? "已切换至 0.25s 高频刷新" : "已切换至 1s 标准刷新");
      };
      inner.Controls.Add(refreshSeg);

      tempSeg = new StudioSegmented(dpi, new[] { "平滑温度", "原始温度" }) { BackColor = Card };
      tempSeg.SetBounds(Px(562), Px(444), Px(220), Px(BtnHeight));
      tempSeg.SelectionChanged += i => {
        if (syncing || actions == null) return;
        Apply(actions.SetTempRaw(i == 1), i == 1 ? "已切换为原始瞬时温度" : "已切换为平滑温度");
      };
      inner.Controls.Add(tempSeg);

      pauseOutput = Toggle("", 738, 497, 44, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetPublishingPaused(pauseOutput.Checked),
          pauseOutput.Checked ? "已暂停本次历史记录与壁纸数据写入" : "已恢复历史与壁纸数据更新");
      });
      pauseOutput.AccessibleName = "暂停历史与壁纸写入";

      // Card 2: App Preferences (y=YCard2=564, h=332): Appearance, Preset Notice, Tray Scroll, AutoStart, Tray Icon
      themeSeg = new StudioSegmented(dpi, new[] { "跟随系统", "浅色", "深色" }) { BackColor = Card };
      themeSeg.SetBounds(Px(494), Px(YCard2 + 63), Px(288), Px(BtnHeight));
      themeSeg.SelectionChanged += i => {
        if (syncing) return;
        string mode = i == 1 ? "light" : i == 2 ? "dark" : "system";
        RequestSetTheme?.Invoke(mode);
      };
      inner.Controls.Add(themeSeg);

      noticeToggle = Toggle("", 738, YCard2 + 118, 44, () => {
        if (syncing) return;
        RequestSetNotice?.Invoke(noticeToggle.Checked);
      });
      noticeToggle.AccessibleName = "预设切换提示";

      trayScrollToggle = Toggle("", 738, YCard2 + 172, 44, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetTrayScrollSwitch(trayScrollToggle.Checked),
          trayScrollToggle.Checked ? "已启用托盘滚轮切档" : "已关闭托盘滚轮切档并卸载全局鼠标钩子");
      });
      trayScrollToggle.AccessibleName = "托盘滚轮切换预设";

      autoStartToggle = Toggle("", 738, YCard2 + 226, 44, () => {
        if (syncing || actions == null) return;
        Apply(actions.SetAutoStart(autoStartToggle.Checked), autoStartToggle.Checked ? "已开启开机自启" : "已关闭开机自启");
      });
      autoStartToggle.AccessibleName = "开机自动启动 OSH";

      iconSeg = new StudioSegmented(dpi, new[] { "原版图标", "自定义", "动态温度" }) { BackColor = Card };
      iconSeg.SetBounds(Px(494), Px(YCard2 + 279), Px(288), Px(BtnHeight));
      iconSeg.SelectionChanged += i => {
        if (syncing || actions == null) return;
        string mode = i == 1 ? "custom" : i == 2 ? "dynamic" : "original";
        Apply(actions.SetCustomIcon(mode), "已更新系统托盘图标样式");
      };
      inner.Controls.Add(iconSeg);

      // Card 2.5: Power Automation (y=YCardPower=912, h=224)
      powerAutoToggle = Toggle("", 738, YCardPower + 63, 44, CommitPowerAuto);
      powerAutoToggle.AccessibleName = "插拔电源自动切换预设";

      powerAcChoice = new StudioChoice(dpi, CurveLibrary.Slots) { BackColor = Card };
      powerAcChoice.SetBounds(Px(124), Px(YCardPower + 118), Px(236), Px(BtnHeight));
      powerAcChoice.Display = k => snap?.PresetNames != null && snap.PresetNames.TryGetValue(k, out var n) ? n : k;
      powerAcChoice.SelectedIndexChanged += (s, e) => CommitPowerAuto();
      inner.Controls.Add(powerAcChoice);

      powerBatChoice = new StudioChoice(dpi, CurveLibrary.Slots) { BackColor = Card };
      powerBatChoice.SetBounds(Px(502), Px(YCardPower + 118), Px(280), Px(BtnHeight));
      powerBatChoice.Display = k => snap?.PresetNames != null && snap.PresetNames.TryGetValue(k, out var n) ? n : k;
      powerBatChoice.SelectedIndexChanged += (s, e) => CommitPowerAuto();
      inner.Controls.Add(powerBatChoice);

      powerDelaySeg = new StudioSegmented(dpi, new[] { "立即", "3 秒", "5 秒", "10 秒" }) { BackColor = Card };
      powerDelaySeg.SetBounds(Px(518), Px(YCardPower + 172), Px(264), Px(BtnHeight));
      powerDelaySeg.SelectionChanged += i => CommitPowerAuto();
      inner.Controls.Add(powerDelaySeg);

      // Card 3: Device Info (y=YDevInfo, h=176)
      refreshInfoBtn = Btn("刷新信息", null, 690, YDevInfo + 14, 92, CompactBtnH, () => RefreshDeviceInfoAsync(true), Card);

      // Card 4: Collapsible Detailed Sensors (whole-row expander header + action buttons)
      sensorsHeader = new StudioExpanderHeader(dpi) {
        Title = "详细传感器与 GPU 功耗墙",
        CollapsedHint = "按需读取 IR / 环境 / PCH / VR 温度与独显功耗上限（零后台轮询）",
        RightReserve = 186,
        CollapsedReserve = 112
      };
      sensorsHeader.Toggled += ToggleSensors;
      inner.Controls.Add(sensorsHeader);

      sensorsToggleBtn = Btn("展开读取", null, 690, ySensors + 14, 92, CompactBtnH, ToggleSensors, Card);
      sensorsRefreshBtn = Btn("刷新", null, 612, ySensors + 14, 70, CompactBtnH, RefreshSensorsAsync, Card);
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

      gpuAppsToggleBtn = Btn("展开查询", null, 690, yGpuApps + 14, 92, CompactBtnH, ToggleGpuApps, Card);
      gpuAppsRefreshBtn = Btn("刷新", null, 612, yGpuApps + 14, 70, CompactBtnH, RefreshGpuAppsAsync, Card);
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
      gpuAppMenu.Font = MenuFont;
      gpuAppMenu.Padding = new Padding(0, 4, 0, 4);
      gpuAppMenu.HandleCreated += (s, e) => ApplySmallCorners(gpuAppMenu.Handle);
      gpuAppMenu.Items.Add("复制进程名称", null, (s, e) => CopyAppText(menuTargetApp?.Name, "已复制进程名称"));
      gpuAppMenu.Items.Add("复制 PID", null, (s, e) => CopyAppText(menuTargetApp != null ? menuTargetApp.Pid.ToString() : null, "已复制 PID"));
      gpuAppMenu.Items.Add("复制完整路径", null, (s, e) => CopyAppText(menuTargetApp?.FullPath, "已复制完整路径"));
      gpuAppMenu.Items.Add(new ToolStripSeparator());
      gpuAppMenu.Items.Add("打开文件所在位置", null, (s, e) => RevealAppInExplorer(menuTargetApp));

      // Card 6: Data & Support (dynamic Y)
      backupBtn = Btn("备份与恢复设置…", "backup", 36, yData + 48, 162, BtnHeight, () => OpenBackup?.Invoke(), Card);
      helpBtn = Btn("帮助与使用说明", "info", 210, yData + 48, 152, BtnHeight, () => actions?.OpenHelp(), Card);

      SyncThemeMode();
      RelayoutCards();
    }

    internal void SyncThemeMode() {
      int idx = ThemeMode == "light" ? 1 : ThemeMode == "dark" ? 2 : 0;
      syncing = true;
      try { themeSeg.SetIndexSilent(idx); } finally { syncing = false; }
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
      sensorsHeader.BadgeTint = null;
      sensorsHeader.BadgeInk = null;
      sensorsHeader.Invalidate();

      gpuAppsHeader.Expanded = gpuAppsExpanded;
      gpuAppsHeader.MetaText = !string.IsNullOrEmpty(gpuAppsSnap?.UpdatedAt) ? $"更新于 {gpuAppsSnap.UpdatedAt}" : "";
      if (gpuAppsLoading) {
        gpuAppsHeader.BadgeText = "查询中…";
        gpuAppsHeader.BadgeTint = null;
        gpuAppsHeader.BadgeInk = null;
      } else if (gpuAppsSnap?.Ok == true) {
        int cnt = gpuAppsSnap.Apps?.Length ?? 0;
        gpuAppsHeader.BadgeText = cnt > 0 ? $"检测到 {cnt} 个进程" : "当前无独显占用进程";
        gpuAppsHeader.BadgeTint = null;
        gpuAppsHeader.BadgeInk = null;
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
      ySensors = YDevInfo + 176 + 16;
      int sensorH = (int)Math.Round(sensorAnimH);
      sensorsHeader.SetBounds(Px(18), Px(ySensors + 3), Px(782), Px(50));
      sensorsToggleBtn.Text = sensorsExpanded ? "收起" : "展开读取";
      sensorsToggleBtn.SetBounds(Px(690), Px(ySensors + 14), Px(92), Px(CompactBtnH));
      sensorsRefreshBtn.Visible = sensorsExpanded;
      sensorsRefreshBtn.SetBounds(Px(612), Px(ySensors + 14), Px(70), Px(CompactBtnH));
      sensorsToggleBtn.BringToFront();
      sensorsRefreshBtn.BringToFront();

      yGpuApps = ySensors + sensorH + 16;
      int appsH = (int)Math.Round(appsAnimH);
      gpuAppsHeader.SetBounds(Px(18), Px(yGpuApps + 3), Px(782), Px(50));
      gpuAppsToggleBtn.Text = gpuAppsExpanded ? "收起" : "展开查询";
      gpuAppsToggleBtn.SetBounds(Px(690), Px(yGpuApps + 14), Px(92), Px(CompactBtnH));
      gpuAppsRefreshBtn.Visible = gpuAppsExpanded;
      gpuAppsRefreshBtn.SetBounds(Px(612), Px(yGpuApps + 14), Px(70), Px(CompactBtnH));
      gpuAppsToggleBtn.BringToFront();
      gpuAppsRefreshBtn.BringToFront();
      gpuAppsList.Visible = gpuAppsExpanded && appsH >= 240 && gpuAppsSnap?.Ok == true && gpuAppsSnap.Apps != null && gpuAppsSnap.Apps.Length > 0;
      gpuAppsList.SetBounds(Px(38), Px(yGpuApps + 62), Px(742), Px(Math.Max(20, Math.Min(200, appsH - 104))));

      yData = yGpuApps + appsH + 16;
      backupBtn.SetBounds(Px(36), Px(yData + 48), Px(162), Px(BtnHeight));
      helpBtn.SetBounds(Px(210), Px(yData + 48), Px(152), Px(BtnHeight));

      totalHeight = yData + 104 + 24;
      inner.Size = new Size(Px(844), Px(totalHeight));
      scroller.ClampToBounds();
      SyncExpanderHeaders();
      inner.Invalidate();
    }

    void AnimateExpanders() {
      float dstS = sensorsExpanded ? 186f : 56f;
      float dstA = gpuAppsExpanded ? 304f : 56f;
      if (!Visible || !IsHandleCreated || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this, "expander-h");
        sensorAnimH = dstS;
        appsAnimH = dstA;
        RelayoutCards();
        return;
      }
      StudioAnimator.Start(this, "expander-h", dt => {
        if (IsDisposed || Disposing || !Visible) {
          sensorAnimH = dstS;
          appsAnimH = dstA;
          RelayoutCards();
          return false;
        }
        sensorAnimH = StudioAnimator.Damp(sensorAnimH, dstS, 20f, dt);
        appsAnimH = StudioAnimator.Damp(appsAnimH, dstA, 20f, dt);
        bool done = Math.Abs(sensorAnimH - dstS) < 0.7f && Math.Abs(appsAnimH - dstA) < 0.7f;
        if (done) {
          sensorAnimH = dstS;
          appsAnimH = dstA;
        }
        RelayoutCards();
        return !done;
      });
    }

    void ToggleSensors() {
      sensorsExpanded = !sensorsExpanded;
      if (sensorsExpanded && sensorSnap == null && !sensorsLoading) RefreshSensorsAsync();
      else if (!sensorsExpanded) CancelSensorsQuery();
      AnimateExpanders();
    }

    void ToggleGpuApps() {
      gpuAppsExpanded = !gpuAppsExpanded;
      if (gpuAppsExpanded && gpuAppsSnap == null && !gpuAppsLoading) RefreshGpuAppsAsync();
      else if (!gpuAppsExpanded) CancelGpuAppsQuery();
      AnimateExpanders();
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
      scroller?.FlashThumb();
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
      gpuAppMenu.Font = MenuFont;
      gpuAppMenu.Items[0].Enabled = !string.IsNullOrWhiteSpace(menuTargetApp.Name);
      gpuAppMenu.Items[1].Enabled = menuTargetApp.Pid > 0;
      gpuAppMenu.Items[2].Enabled = !string.IsNullOrWhiteSpace(menuTargetApp.FullPath) && !string.Equals(menuTargetApp.FullPath, "N/A", StringComparison.OrdinalIgnoreCase);
      gpuAppMenu.Items[4].Enabled = !previewMode && hasValidPath;
      foreach (ToolStripItem mi in gpuAppMenu.Items) {
        if (mi is ToolStripMenuItem) {
          mi.Font = MenuFont;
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
        int themeIdx = ThemeMode == "light" ? 1 : ThemeMode == "dark" ? 2 : 0;
        themeSeg.SetIndexSilent(themeIdx);
        noticeToggle.SetCheckedSilent(next.Notices);
        trayScrollToggle.SetCheckedSilent(next.TrayScrollSwitch);
        autoStartToggle.SetCheckedSilent(next.AutoStart);
        int iconIdx = next.CustomIcon == "custom" ? 1 : next.CustomIcon == "dynamic" ? 2 : 0;
        iconSeg.SetIndexSilent(iconIdx);

        powerAutoToggle.SetCheckedSilent(next.PowerAutoSwitch);
        Func<string, string> dispName = k => next.PresetNames != null && next.PresetNames.TryGetValue(k, out var n) ? n : k;
        powerAcChoice.Display = dispName;
        powerAcChoice.SetItemSilent(next.PowerAcPreset);
        powerBatChoice.Display = dispName;
        powerBatChoice.SetItemSilent(next.PowerBatteryPreset);
        int dIdx = Array.IndexOf(powerDelayValues, next.PowerSwitchDelaySec);
        powerDelaySeg.SetIndexSilent(dIdx >= 0 ? dIdx : 1);
        powerAcChoice.Enabled = powerBatChoice.Enabled = powerDelaySeg.Enabled = next.PowerAutoSwitch;
      } finally {
        syncing = false;
      }
      inner.Invalidate();
    }

    internal void RefreshTheme() {
      BackColor = Page;
      inner.BackColor = Page;
      scroller?.RefreshTheme();
      SyncThemeMode();
      foreach (Control c in inner.Controls) {
        c.BackColor = Card;
        if (c == gpuAppsList) { c.ForeColor = Ink; gpuAppsList.RefreshScrollTheme(); }
        c.Invalidate();
      }
      SyncExpanderHeaders();
      inner.Invalidate();
    }

    public bool ForwardMouseWheel(int delta) => scroller != null && scroller.HandleMouseWheel(delta);
    internal void ScrollToPx(int y) => scroller?.SetScrollImmediate(y);

    const int WmMouseWheel = 0x020A;

    protected override void WndProc(ref Message m) {
      if (m.Msg == WmMouseWheel) {
        int delta = (short)((long)m.WParam >> 16);
        if (scroller != null && scroller.HandleMouseWheel(delta)) return;
      }
      base.WndProc(ref m);
    }

    protected override void OnMouseWheel(MouseEventArgs e) {
      if (scroller != null && scroller.HandleMouseWheel(e.Delta)) return;
      base.OnMouseWheel(e);
    }

    void CommitPowerAuto() {
      if (syncing || actions == null) return;
      bool on = powerAutoToggle.Checked;
      string acKey = powerAcChoice.SelectedItem as string ?? "PresetCustom3";
      string batKey = powerBatChoice.SelectedItem as string ?? "PresetCustom4";
      int delaySec = powerDelaySeg.SelectedIndex >= 0 && powerDelaySeg.SelectedIndex < powerDelayValues.Length
        ? powerDelayValues[powerDelaySeg.SelectedIndex] : 3;
      powerAcChoice.Enabled = powerBatChoice.Enabled = powerDelaySeg.Enabled = on;
      Apply(actions.SetPowerAutoSwitch(on, acKey, batKey, delaySec),
        on ? "电源自动切换预设已更新" : "已关闭插拔电源自动切换预设");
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
      PaintSubPageMica(g, scroller.ScrollY / dpi, totalHeight);

      Label(g, "系统与设置", 16, 14, 240, 42, FontTitle, Ink, true);
      Label(g, "管理硬件传感器采集、外观与托盘偏好、设备详情以及按需诊断。", 17, 58, 560, 24, FontBody, Muted);

      // Card 1: Hardware Monitoring (16, 96, 786, 452) — unified SettingsRow layout
      FluentCard(g, 16, 96, SubPageCardW, 452, CardRadius);
      Label(g, "硬件监控与采集", 36, 112, 220, 28, FontCardTitle, Ink, true);
      SettingsRow(g, 36, 148, 746, "CPU 监控", "采集处理器温度、功耗与频率", 60, true, 52);
      SettingsRow(g, 36, 200, 746, "GPU 监控", "采集独立显卡温度、功耗与频率", 60, true, 52);
      SettingsRow(g, 36, 252, 746, "风扇转速监控", "读取实时转速用于托盘与悬浮窗", 60, true, 52);
      Label(g, "托盘悬停显示项", 36, 313, 240, 22, FontBody, Ink);
      Label(g, "自定义预设独立保存", 520, 313, 262, 22, FontCaption, Soft, false, StringAlignment.Far);
      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 382, 782, 382);
      SettingsRow(g, 36, 382, 746, "传感器刷新频率", "0.25s 加快传感器与温控采样，界面仍以 1s 刷新", 232, true, 52);
      SettingsRow(g, 36, 434, 746, "温度读数模式", "仅影响温度显示，风扇响应速度请在「风扇与散热」调整", 232, true, 52);
      SettingsRow(g, 36, 486, 746, "暂停历史与壁纸写入", "仅本次运行有效，重启自动恢复", 60, false, 52);

      // Card 2: App Preferences (16, YCard2=564, 786, 332) — unified SettingsRow layout
      FluentCard(g, 16, YCard2, SubPageCardW, 332, CardRadius);
      Label(g, "应用偏好", 36, YCard2 + 16, 200, 28, FontCardTitle, Ink, true);
      SettingsRow(g, 36, YCard2 + 52, 746, "外观主题", "深色、浅色或自动跟随 Windows 11 主题", 302, true, 54);
      SettingsRow(g, 36, YCard2 + 106, 746, "预设切换提示", "切换预设时在屏幕边缘显示轻量提示", 60, true, 54);
      SettingsRow(g, 36, YCard2 + 160, 746, "托盘滚轮切换预设", "在托盘图标上滚动切档；关闭后卸载全局鼠标钩子", 60, true, 54);
      SettingsRow(g, 36, YCard2 + 214, 746, "开机自动启动 OSH", "登录 Windows 时静默启动并驻留托盘", 60, true, 54);
      SettingsRow(g, 36, YCard2 + 268, 746, "系统托盘图标", "动态温度图标将直接显示实时温度数字", 302, false, 54);

      // Card 2.5: Power Automation (16, YCardPower=912, 786, 224)
      FluentCard(g, 16, YCardPower, SubPageCardW, 224, CardRadius);
      Label(g, "电源自动化", 36, YCardPower + 16, 200, 28, FontCardTitle, Ink, true);
      string pwrTag = snap?.IsPowerOnline == false ? "当前：使用电池" : "当前：已接通电源";
      float pwrW = BadgeWidth(g, pwrTag, 160);
      Badge(g, pwrTag, 782 - pwrW, YCardPower + 19, snap?.IsPowerOnline == false ? Warn : (Color?)null, snap?.IsPowerOnline == false ? Warn : (Color?)null, 160);
      SettingsRow(g, 36, YCardPower + 52, 746, "插拔电源自动切换预设", "手动切档后保持至下次电源状态变化", 60, true, 54);
      Label(g, "接通电源时", 36, YCardPower + 118, 84, 34, FontBody, powerAutoToggle.Checked ? Ink : TextDisabled);
      Label(g, "使用电池时", 414, YCardPower + 118, 84, 34, FontBody, powerAutoToggle.Checked ? Ink : TextDisabled);
      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, YCardPower + 160, 782, YCardPower + 160);
      SettingsRow(g, 36, YCardPower + 160, 746, "切换延迟", "避免接口瞬时晃动反复触发切换", 272, false, 54);

      // Card 3: Device Info (16, YDevInfo, 786, 176)
      FluentCard(g, 16, YDevInfo, SubPageCardW, 176, CardRadius);
      Label(g, "设备信息", 36, YDevInfo + 16, 180, 28, FontCardTitle, Ink, true);
      if (devInfoLoading && devInfo == null) {
        Label(g, "正在后台读取本机硬件与 BIOS 信息…", 36, YDevInfo + 78, 500, 28, FontBody, Muted);
      } else {
        var d = devInfo ?? new DeviceInfoSnapshot();
        DrawKv(g, "设备型号", d.Model, 36, YDevInfo + 56, 352);
        DrawKv(g, "BIOS 版本", d.BiosVersion, 412, YDevInfo + 56, 366);
        DrawKv(g, "处理器", d.CpuModel, 36, YDevInfo + 90, 352);
        DrawKv(g, "独立显卡", d.GpuModel, 412, YDevInfo + 90, 366);
        DrawKv(g, "电源 / TjMax", $"{d.AdapterPower}  ·  CPU {d.CpuTjMax} / GPU {d.GpuTjMax}", 36, YDevInfo + 124, 352);
        DrawKv(g, "PawnIO 驱动", d.PawnIoState, 412, YDevInfo + 124, 366);
      }

      // Card 4: Collapsible Detailed Sensors (ySensors) — header rendered by interactive StudioExpanderHeader
      int sensorH = (int)Math.Round(sensorAnimH);
      FluentCard(g, 16, ySensors, SubPageCardW, sensorH, CardRadius);
      if (sensorH > 62) {
        var st = g.Save();
        g.SetClip(new RectangleF(16, ySensors + 54, SubPageCardW, Math.Max(0, sensorH - 56)));
        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, ySensors + 54, 782, ySensors + 54);
        if (sensorsLoading && sensorSnap == null) {
          Label(g, "正在读取主板传感器与 NVIDIA 功耗墙…", 36, ySensors + 94, 520, 28, FontBody, Muted);
        } else if (sensorSnap != null && !sensorSnap.Ok) {
          Label(g, sensorSnap.Error ?? "读取失败", 36, ySensors + 94, 700, 28, FontBody, Danger);
        } else {
          var ss = sensorSnap ?? new SensorSnapshot();
          DrawSensorTile(g, "IR 主板", ss.IrTemp, 36, ySensors + 64, 178);
          DrawSensorTile(g, "环境温度", ss.AmbientTemp, 226, ySensors + 64, 178);
          DrawSensorTile(g, "PCH 芯片", ss.PchTemp, 416, ySensors + 64, 178);
          DrawSensorTile(g, "VR 供电", ss.VrTemp, 606, ySensors + 64, 176);

          Label(g, "GPU 实时功耗墙", 36, ySensors + 144, 126, 26, FontCaption, Soft);
          Label(g, ss.GpuPowerLimit ?? "—", 168, ySensors + 144, 240, 26, FontBody, Ink, true, StringAlignment.Near, "Segoe UI");
          Label(g, "仅展开或点「刷新」时读取一次，不影响日常后台占用", 420, ySensors + 145, 362, 24, FontCaption, Soft, false, StringAlignment.Far);
        }
        g.Restore(st);
      }

      // Card 5: Collapsible Read-Only GPU Apps List (yGpuApps) — header rendered by interactive StudioExpanderHeader
      int appsH = (int)Math.Round(appsAnimH);
      FluentCard(g, 16, yGpuApps, SubPageCardW, appsH, CardRadius);
      if (appsH > 62) {
        var st = g.Save();
        g.SetClip(new RectangleF(16, yGpuApps + 54, SubPageCardW, Math.Max(0, appsH - 56)));
        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yGpuApps + 54, 782, yGpuApps + 54);

        if (gpuAppsLoading && gpuAppsSnap == null) {
          Label(g, "正在查询当前占用独立显卡的进程…", 36, yGpuApps + 144, 520, 28, FontBody, Muted);
        } else if (gpuAppsSnap != null && !gpuAppsSnap.Ok) {
          Label(g, gpuAppsSnap.Error ?? "独显进程查询失败", 36, yGpuApps + 144, 730, 28, FontBody, Danger);
        } else if (gpuAppsSnap?.Apps == null || gpuAppsSnap.Apps.Length == 0) {
          Label(g, "当前未通过 NVIDIA 驱动查询到占用独显的活动进程（部分独立图形句柄可能未暴露）。", 36, yGpuApps + 144, 730, 28, FontBody, Muted);
        } else {
          Box(g, 36, yGpuApps + 60, 746, Math.Max(24, Math.Min(204, appsH - 100)), ControlRadius, Color.Transparent, CardStroke);
        }

        string note = !string.IsNullOrEmpty(gpuAppsSnap?.SourceNote)
          ? gpuAppsSnap.SourceNote + " · 右键行可复制名称/PID/路径"
          : "悬停查看路径 · 右键可复制名称/PID/路径或定位文件 · 结束进程保留在托盘菜单";
        Label(g, note, 36, yGpuApps + 272, 746, 22, FontCaption, Soft);
        g.Restore(st);
      }

      // Card 6: Data & Support (yData)
      FluentCard(g, 16, yData, SubPageCardW, 104, CardRadius);
      Label(g, "数据与支持", 36, yData + 16, 180, 26, FontCardTitle, Ink, true);
      Label(g, "退出程序、语言切换与底层超频专家项保留在托盘右键菜单。", 384, yData + 48, 398, 32, FontCaption, Soft, false, StringAlignment.Far);
    }

    static void DrawSensorTile(Graphics g, string label, string value, float x, float y, float w) {
      Box(g, x, y, w, 66, ControlRadius, ControlFill, CardStroke);
      Label(g, label, x + 12, y + 8, w - 24, 20, FontCaption, Soft);
      Label(g, string.IsNullOrEmpty(value) ? "—" : value, x + 12, y + 30, w - 24, 28, 16, Ink, true, StringAlignment.Near, "Segoe UI");
    }

    static void DrawKv(Graphics g, string key, string val, float x, float y, float totalW) {
      Label(g, key, x, y, 88, 26, FontCaption, Soft);
      Label(g, val ?? "—", x + 92, y, totalW - 92, 26, FontBody, Ink, false, StringAlignment.Near);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        StudioAnimator.CancelAll(this);
        scroller?.Dispose();
        OnTabDeactivated();
        gpuAppMenu.Dispose();
        tip.Dispose();
      }
      base.Dispose(disposing);
    }
  }
}
