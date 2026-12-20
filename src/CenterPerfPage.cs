using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterPerfPage : Panel {
    readonly float dpi;
    readonly Canvas inner;
    readonly StudioSmoothScroller scroller;
    readonly StudioPresetPicker presetPicker;
    readonly StudioSlider cpuSlider, tppSlider, fpsSlider;
    readonly StudioButton cpuApplyBtn, cpuClearBtn, cpuResetBtn;
    readonly StudioButton tppApplyBtn, tppClearBtn, tppResetBtn;
    readonly StudioButton fpsApplyBtn, fpsUnlimitBtn, fpsClearBtn, fpsResetBtn;
    readonly StudioToggle tgpToggle, ppabToggle;
    readonly StudioSegmented dStateSeg;
    readonly StudioButton hotSwitchBtn, refreshRouteBtn;
    readonly List<StudioButton> gfxButtons = new List<StudioButton>();
    readonly List<GfxModeOption> gfxOptions = new List<GfxModeOption>();
    readonly ToolTip tip = new ToolTip { InitialDelay = 320, ReshowDelay = 120 };
    readonly System.Windows.Forms.Timer displayDebounce = new System.Windows.Forms.Timer { Interval = 260 };

    IControlActions actions;
    IControlDiagnostics diag;
    ControlSnapshot snap;
    DisplayRouteSnapshot routeSnap;
    CancellationTokenSource routeCts;
    int routeVersion;
    bool routeLoading, routeDirty = true, tabActive, displayEventHooked;

    string lastPresetKey;
    bool syncing;
    int draftCpuWatts = 100, cpuGestureStartWatts = 100;
    bool cpuDraftDirty, cpuGestureStartDirty;
    int draftTppWatts = 100, tppGestureStartWatts = 100;
    bool tppDraftDirty, tppGestureStartDirty;
    int[] frameRates = new int[0];
    int draftFpsIdx, fpsGestureStartIdx;
    bool fpsDraftDirty, fpsGestureStartDirty;

    int yTpp = -1, yFps = -1, yGfx = 368, totalHeight = 740;
    bool row2SideBySide;

    internal Action<string> RequestPresetSwitch;
    internal Action<string, bool, bool, int> NotifyToast;
    internal bool HasPendingDrafts => cpuDraftDirty || tppDraftDirty || fpsDraftDirty;
    internal bool IsDraggingSlider => cpuSlider.IsDragging || tppSlider.IsDragging || fpsSlider.IsDragging;
    internal bool IsMenuOpen => presetPicker.IsMenuOpen;

    internal string DescribePendingDrafts() {
      var names = new List<string>(3);
      if (cpuDraftDirty) names.Add("CPU 功耗");
      if (tppDraftDirty) names.Add("TPP 联合功耗");
      if (fpsDraftDirty) names.Add("GPU 最大帧率");
      return string.Join("、", names);
    }

    internal void CancelAllActiveGestures() {
      cpuSlider.CancelActiveGesture();
      tppSlider.CancelActiveGesture();
      fpsSlider.CancelActiveGesture();
    }

    internal void OnPresetChangedExternal(string nextPresetKey) {
      if (lastPresetKey == nextPresetKey && !HasPendingDrafts && !IsDraggingSlider) return;
      lastPresetKey = nextPresetKey;
      CancelAllActiveGestures();
      cpuDraftDirty = tppDraftDirty = fpsDraftDirty = false;
    }

    internal void DiscardAllDrafts() {
      CancelAllActiveGestures();
      cpuDraftDirty = tppDraftDirty = fpsDraftDirty = false;
      if (snap != null) UpdateState(snap, false);
    }

    internal void RefreshVisibleDiagnostics() {
      if (diag != null && tabActive && !routeLoading) {
        RefreshDisplayRouteAsync();
        NotifyToast?.Invoke("正在刷新内置屏显卡输出检测…", false, false, 2000);
      }
    }

    sealed class Canvas : Panel { internal Canvas() { DoubleBuffered = true; } }

    internal CenterPerfPage(float scale) {
      dpi = scale;
      DoubleBuffered = true;
      BackColor = Page;
      AutoScroll = true;
      HandleCreated += (s, e) => ApplyScrollTheme(this);

      inner = new Canvas { BackColor = Page };
      inner.Size = new Size(Px(816), Px(740));
      inner.Paint += PaintInner;
      Controls.Add(inner);
      scroller = new StudioSmoothScroller(this, inner, dpi, () => IsDraggingSlider);

      presetPicker = new StudioPresetPicker(dpi) { BackColor = Page };
      presetPicker.SetBounds(Px(600), Px(20), Px(202), Px(34));
      presetPicker.PresetSelected += key => RequestPresetSwitch?.Invoke(key);
      inner.Controls.Add(presetPicker);

      // Row 1 Left Card: CPU Power Limit (x=16, y=96, w=385, h=256)
      cpuSlider = new StudioSlider(dpi, 10, 254, " W", () => Mint) { BackColor = Card, LabelWidth = 58 };
      cpuSlider.SetBounds(Px(36), Px(224), Px(345), Px(36));
      cpuSlider.BeginGesture += () => {
        cpuGestureStartWatts = draftCpuWatts;
        cpuGestureStartDirty = cpuDraftDirty;
      };
      cpuSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftCpuWatts = cpuSlider.Value;
        cpuDraftDirty = snap?.CpuPowerWatts.HasValue != true || snap.CpuPowerWatts.Value != draftCpuWatts;
        UpdateDraftButtons();
        inner.Invalidate();
      };
      cpuSlider.Cancelled += () => {
        draftCpuWatts = cpuGestureStartWatts;
        cpuDraftDirty = cpuGestureStartDirty;
        UpdateDraftButtons();
        inner.Invalidate();
      };
      inner.Controls.Add(cpuSlider);

      cpuApplyBtn = Btn("应用限制", "check", 36, 294, 114, 34, ApplyCpuDraft, Card);
      cpuApplyBtn.Primary = true;
      cpuClearBtn = Btn("取消限制", null, 158, 294, 100, 34, ClearCpuLimit, Card);
      cpuResetBtn = Btn("还原", null, 266, 294, 72, 34, ResetCpuDraft, Card);

      // Row 1 Right Card: GPU Power Controls (x=417, y=96, w=385, h=256)
      tgpToggle = new StudioToggle(dpi) { Text = "", BackColor = Card };
      tgpToggle.SetBounds(Px(734), Px(166), Px(48), Px(32));
      tgpToggle.CheckedChanged += (s, e) => ApplyGpuChange();
      inner.Controls.Add(tgpToggle);

      ppabToggle = new StudioToggle(dpi) { Text = "", BackColor = Card };
      ppabToggle.SetBounds(Px(734), Px(224), Px(48), Px(32));
      ppabToggle.CheckedChanged += (s, e) => ApplyGpuChange();
      inner.Controls.Add(ppabToggle);

      dStateSeg = new StudioSegmented(dpi, new[] { "标准", "低功耗" }) { BackColor = Card };
      dStateSeg.SetBounds(Px(608), Px(288), Px(174), Px(34));
      dStateSeg.SelectionChanged += idx => ApplyGpuChange();
      inner.Controls.Add(dStateSeg);

      // Card 2 (Dynamic): TPP Concurrent TDP
      tppSlider = new StudioSlider(dpi, 20, 254, " W", () => Mint) { BackColor = Card, LabelWidth = 64 };
      tppSlider.BeginGesture += () => {
        tppGestureStartWatts = draftTppWatts;
        tppGestureStartDirty = tppDraftDirty;
      };
      tppSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftTppWatts = tppSlider.Value;
        tppDraftDirty = snap?.TppWatts.HasValue != true || snap.TppWatts.Value != draftTppWatts;
        UpdateDraftButtons();
        inner.Invalidate();
      };
      tppSlider.Cancelled += () => {
        draftTppWatts = tppGestureStartWatts;
        tppDraftDirty = tppGestureStartDirty;
        UpdateDraftButtons();
        inner.Invalidate();
      };
      inner.Controls.Add(tppSlider);

      tppApplyBtn = Btn("应用限制", "check", 36, 0, 114, 34, ApplyTppDraft, Card);
      tppApplyBtn.Primary = true;
      tppClearBtn = Btn("不设置", null, 158, 0, 92, 34, ClearTppLimit, Card);
      tppResetBtn = Btn("还原", null, 258, 0, 72, 34, ResetTppDraft, Card);

      // Card 3 (Dynamic): GPU Max Frame Rate
      fpsSlider = new StudioSlider(dpi, 0, 1, "", () => Violet) {
        BackColor = Card,
        LabelWidth = 84,
        Formatter = idx => {
          int fps = IndexToFps(idx);
          return fps > 0 ? fps + " FPS" : "不限制";
        }
      };
      fpsSlider.BeginGesture += () => {
        fpsGestureStartIdx = draftFpsIdx;
        fpsGestureStartDirty = fpsDraftDirty;
      };
      fpsSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftFpsIdx = fpsSlider.Value;
        int targetFps = IndexToFps(draftFpsIdx);
        fpsDraftDirty = snap == null || snap.MaxFrameRate < 0 || snap.MaxFrameRate != targetFps;
        UpdateDraftButtons();
        inner.Invalidate();
      };
      fpsSlider.Cancelled += () => {
        draftFpsIdx = fpsGestureStartIdx;
        fpsDraftDirty = fpsGestureStartDirty;
        UpdateDraftButtons();
        inner.Invalidate();
      };
      inner.Controls.Add(fpsSlider);

      fpsApplyBtn = Btn("应用限帧", "check", 36, 0, 114, 34, ApplyFpsDraft, Card);
      fpsApplyBtn.Primary = true;
      fpsUnlimitBtn = Btn("不限制", null, 158, 0, 86, 34, UnlimitFps, Card);
      fpsClearBtn = Btn("不设置", null, 252, 0, 86, 34, ClearFpsLimit, Card);
      fpsResetBtn = Btn("还原", null, 346, 0, 72, 34, ResetFpsDraft, Card);

      // Card 4 (Dynamic): BIOS Graphics Mode & Live Output Route
      refreshRouteBtn = Btn("刷新检测", null, 690, 0, 92, 30, () => RefreshDisplayRouteAsync(), Card);
      hotSwitchBtn = Btn("NVIDIA 热切换 (DDS)", "fast", 582, 0, 200, 34, OnHotSwitch, Card);

      tip.SetToolTip(cpuSlider, "拖动调整 CPU PL1 功耗草稿，点击「应用限制」后写入硬件");
      tip.SetToolTip(cpuClearBtn, "改为「不设置」，不再由 OSH 主动限制 CPU 功耗");
      tip.SetToolTip(tppSlider, "拖动调整 CPU + GPU 联合功耗上限（TPP），点击「应用限制」后写入硬件");
      tip.SetToolTip(tppClearBtn, "改为「不设置」，保存后不再由 OSH 主动下发 TPP 上限");
      tip.SetToolTip(fpsSlider, "拖动调整 NVIDIA 全局最大帧率草稿，点击「应用限帧」后下发驱动");
      tip.SetToolTip(fpsUnlimitBtn, "明确向 NVIDIA 驱动下发不限制帧率（0）");
      tip.SetToolTip(fpsClearBtn, "解除限帧并将本预设标记为「不设置」");
      tip.SetToolTip(tgpToggle, "开启后释放独立显卡完整 TGP 功耗上限");
      tip.SetToolTip(ppabToggle, "允许 CPU 与 GPU 协同动态调配功耗（Dynamic Boost）");
      tip.SetToolTip(dStateSeg, "标准模式释放完整显卡性能；低功耗模式降低待机与轻载功耗");
      tip.SetToolTip(refreshRouteBtn, "通过 Windows DisplayConfig 重新检测笔记本内置屏当前由哪张显卡输出");
      displayDebounce.Tick += (s, e) => {
        displayDebounce.Stop();
        if (tabActive && !IsDisposed && !Disposing) RefreshDisplayRouteAsync();
      };
    }

    int Px(int v) => (int)Math.Round(v * dpi);

    StudioButton Btn(string text, string glyph, int x, int y, int w, int h, Action click, Color bg) {
      var b = new StudioButton(dpi, text, glyph, click) { BackColor = bg };
      b.SetBounds(Px(x), Px(y), Px(w), Px(h));
      inner.Controls.Add(b);
      return b;
    }

    int IndexToFps(int idx) {
      if (frameRates == null || frameRates.Length == 0) return 0;
      if (idx < 0) return frameRates[0];
      if (idx >= frameRates.Length) return frameRates[frameRates.Length - 1];
      return frameRates[idx];
    }

    int FpsToIndex(int fps) {
      if (frameRates == null || frameRates.Length == 0) return 0;
      int best = 0, bestDiff = int.MaxValue;
      for (int i = 0; i < frameRates.Length; i++) {
        int d = Math.Abs(frameRates[i] - fps);
        if (d < bestDiff) { bestDiff = d; best = i; }
      }
      return best;
    }

    internal void Bind(IControlActions ctrl) {
      actions = ctrl;
      diag = ctrl as IControlDiagnostics;
      var caps = actions?.Capabilities;
      bool hasCpu = caps?.HasCpuPower == true;
      cpuSlider.Visible = cpuApplyBtn.Visible = cpuClearBtn.Visible = cpuResetBtn.Visible = hasCpu;
      if (hasCpu) {
        cpuSlider.SetRange(caps.CpuPowerMin, caps.CpuPowerMax);
        draftCpuWatts = caps.CpuPowerDefault > 0 ? caps.CpuPowerDefault : 100;
        cpuSlider.SetValueSilent(draftCpuWatts);
      }

      bool hasTpp = caps?.HasTpp == true;
      if (hasTpp) {
        tppSlider.SetRange(caps.TppMin, caps.TppMax);
        draftTppWatts = Math.Max(caps.TppMin, Math.Min(caps.TppMax, caps.TppDefault));
        tppSlider.SetValueSilent(draftTppWatts);
      }

      frameRates = (caps?.HasNvidiaGpu == true && caps.FrameRates != null && caps.FrameRates.Length > 0)
        ? caps.FrameRates : new int[0];
      if (frameRates.Length > 0) {
        fpsSlider.SetRange(0, frameRates.Length - 1);
        draftFpsIdx = 0;
        fpsSlider.SetValueSilent(0);
      }

      RebuildGfxButtons();
      RelayoutCards();
      inner.Invalidate();
    }

    void RebuildGfxButtons() {
      foreach (var b in gfxButtons) { inner.Controls.Remove(b); b.Dispose(); }
      gfxButtons.Clear();
      gfxOptions.Clear();
      var modes = actions?.Capabilities?.GfxModes;
      if (modes == null || modes.Length == 0) return;

      for (int i = 0; i < modes.Length; i++) {
        var opt = modes[i];
        gfxOptions.Add(opt);
        var b = Btn(opt.Label, opt.Code == 1 ? "gpu" : opt.Code == 2 ? "fast" : "overlay",
          36, 0, 180, 48, () => OnSelectGfxMode(opt), Card);
        b.Profile = true;
        tip.SetToolTip(b, opt.Desc);
        gfxButtons.Add(b);
      }
    }

    void RelayoutCards() {
      var caps = actions?.Capabilities;
      bool hasTpp = caps?.HasTpp == true;
      bool hasFps = frameRates.Length > 0;
      bool hasGfx = gfxOptions.Count > 0;

      int y = 368;
      row2SideBySide = hasTpp && hasFps;

      if (row2SideBySide) {
        yTpp = y;
        yFps = y;

        tppSlider.Visible = tppApplyBtn.Visible = tppClearBtn.Visible = tppResetBtn.Visible = true;
        tppSlider.LabelWidth = 58;
        tppSlider.SetBounds(Px(34), Px(y + 54), Px(349), Px(36));
        tppApplyBtn.Text = "应用限制";
        tppApplyBtn.SetBounds(Px(34), Px(y + 134), Px(108), Px(34));
        tppClearBtn.SetBounds(Px(150), Px(y + 134), Px(88), Px(34));
        tppResetBtn.SetBounds(Px(246), Px(y + 134), Px(72), Px(34));

        fpsSlider.Visible = fpsApplyBtn.Visible = fpsUnlimitBtn.Visible = fpsClearBtn.Visible = fpsResetBtn.Visible = true;
        fpsSlider.LabelWidth = 68;
        fpsSlider.SetBounds(Px(435), Px(y + 54), Px(349), Px(36));
        fpsApplyBtn.Text = "应用";
        fpsApplyBtn.SetBounds(Px(435), Px(y + 134), Px(76), Px(34));
        fpsUnlimitBtn.SetBounds(Px(519), Px(y + 134), Px(82), Px(34));
        fpsClearBtn.SetBounds(Px(609), Px(y + 134), Px(82), Px(34));
        fpsResetBtn.SetBounds(Px(699), Px(y + 134), Px(76), Px(34));

        y += 184 + 16;
      } else {
        if (hasTpp) {
          yTpp = y;
          tppSlider.Visible = tppApplyBtn.Visible = tppClearBtn.Visible = tppResetBtn.Visible = true;
          tppSlider.LabelWidth = 64;
          tppSlider.SetBounds(Px(36), Px(y + 58), Px(746), Px(36));
          tppApplyBtn.Text = "应用限制";
          tppApplyBtn.SetBounds(Px(36), Px(y + 108), Px(114), Px(34));
          tppClearBtn.SetBounds(Px(158), Px(y + 108), Px(92), Px(34));
          tppResetBtn.SetBounds(Px(258), Px(y + 108), Px(72), Px(34));
          y += 160 + 16;
        } else {
          yTpp = -1;
          tppSlider.Visible = tppApplyBtn.Visible = tppClearBtn.Visible = tppResetBtn.Visible = false;
        }

        if (hasFps) {
          yFps = y;
          fpsSlider.Visible = fpsApplyBtn.Visible = fpsUnlimitBtn.Visible = fpsClearBtn.Visible = fpsResetBtn.Visible = true;
          fpsSlider.LabelWidth = 84;
          fpsSlider.SetBounds(Px(36), Px(y + 58), Px(746), Px(36));
          fpsApplyBtn.Text = "应用限帧";
          fpsApplyBtn.SetBounds(Px(36), Px(y + 108), Px(114), Px(34));
          fpsUnlimitBtn.SetBounds(Px(158), Px(y + 108), Px(86), Px(34));
          fpsClearBtn.SetBounds(Px(252), Px(y + 108), Px(86), Px(34));
          fpsResetBtn.SetBounds(Px(346), Px(y + 108), Px(72), Px(34));
          y += 160 + 16;
        } else {
          yFps = -1;
          fpsSlider.Visible = fpsApplyBtn.Visible = fpsUnlimitBtn.Visible = fpsClearBtn.Visible = fpsResetBtn.Visible = false;
        }
      }

      yGfx = y;
      if (hasGfx) {
        int count = gfxButtons.Count;
        int gap = 12;
        int totalW = 746;
        int availW = totalW - gap * (count - 1);
        int xCur = 36;
        // Give wider share to long mode labels (e.g. "Advanced Optimus") when 4 modes are present.
        int[] weights = new int[count];
        int weightSum = 0;
        for (int i = 0; i < count; i++) {
          int w = gfxOptions[i].Label != null && gfxOptions[i].Label.Length > 10 ? 14 : 10;
          weights[i] = w;
          weightSum += w;
        }
        for (int i = 0; i < count; i++) {
          int bw = i == count - 1 ? (36 + totalW - xCur) : (int)Math.Round((double)availW * weights[i] / weightSum);
          gfxButtons[i].Text = (bw < 194 && gfxOptions[i].Code == 2) ? "Adv. Optimus" : gfxOptions[i].Label;
          gfxButtons[i].SetBounds(Px(xCur), Px(yGfx + 90), Px(bw), Px(48));
          xCur += bw + gap;
        }
        refreshRouteBtn.Visible = diag != null;
        refreshRouteBtn.SetBounds(Px(690), Px(yGfx + 200), Px(92), Px(32));
        hotSwitchBtn.SetBounds(Px(582), Px(yGfx + 286), Px(200), Px(34));
        y += 338 + 18;
      } else {
        refreshRouteBtn.Visible = diag != null;
        refreshRouteBtn.SetBounds(Px(690), Px(yGfx + 88), Px(92), Px(32));
        hotSwitchBtn.Visible = false;
        y += 164 + 18;
      }

      totalHeight = Math.Max(674, y);
      inner.Size = new Size(Px(816), Px(totalHeight));
      scroller.ClampToBounds();
    }

    internal void OnTabActivated() {
      tabActive = true;
      if (!displayEventHooked) {
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        displayEventHooked = true;
      }
      if ((routeDirty || routeSnap == null) && !routeLoading) {
        routeDirty = false;
        RefreshDisplayRouteAsync();
      }
    }

    internal void OnTabDeactivated() {
      tabActive = false;
      routeDirty = true;
      scroller.SyncExternal();
      displayDebounce.Stop();
      CancelRouteQuery();
    }

    void OnDisplaySettingsChanged(object sender, EventArgs e) {
      if (IsDisposed || Disposing) return;
      if (!tabActive) {
        routeDirty = true;
        return;
      }
      try {
        BeginInvoke(new Action(() => {
          if (!tabActive || IsDisposed || Disposing) { routeDirty = true; return; }
          displayDebounce.Stop();
          displayDebounce.Start();
        }));
      } catch { }
    }

    void CancelRouteQuery() {
      ++routeVersion;
      try { routeCts?.Cancel(); } catch { }
      try { routeCts?.Dispose(); } catch { }
      routeCts = null;
      routeLoading = false;
      if (!IsDisposed && !Disposing && refreshRouteBtn != null) {
        refreshRouteBtn.Enabled = true;
        refreshRouteBtn.Text = "刷新检测";
      }
    }

    async void RefreshDisplayRouteAsync() {
      if (diag == null || IsDisposed || Disposing) return;
      CancelRouteQuery();
      int ver = ++routeVersion;
      var cts = new CancellationTokenSource();
      routeCts = cts;
      routeLoading = true;
      routeDirty = false;
      refreshRouteBtn.Enabled = false;
      refreshRouteBtn.Text = "检测中…";
      inner.Invalidate();

      DisplayRouteSnapshot res = null;
      try {
        res = await diag.ReadDisplayRouteAsync(cts.Token);
      } catch { }

      if (IsDisposed || Disposing || ver != routeVersion || !ReferenceEquals(routeCts, cts) || !tabActive) return;
      routeLoading = false;
      refreshRouteBtn.Enabled = true;
      refreshRouteBtn.Text = "刷新检测";
      if (res != null && (res.Ok || (!string.IsNullOrEmpty(res.Summary) && res.Summary != "已取消"))) routeSnap = res;
      inner.Invalidate();
    }

    internal void UpdateState(ControlSnapshot next, bool presetChangedHint = false, bool suppressExternalDraftNotice = false) {
      if (next == null) return;
      bool presetChanged = presetChangedHint || (lastPresetKey != null && lastPresetKey != next.CurrentPreset);
      lastPresetKey = next.CurrentPreset;

      snap = next;
      bool locked = !string.IsNullOrEmpty(next.PerfLockedReason);
      var caps = actions?.Capabilities;
      bool hasCpu = caps?.HasCpuPower == true;
      bool hasTpp = caps?.HasTpp == true;
      bool hasFps = frameRates.Length > 0;

      if (presetChanged) {
        CancelAllActiveGestures();
        bool hadDrafts = cpuDraftDirty || tppDraftDirty || fpsDraftDirty;
        cpuDraftDirty = false;
        tppDraftDirty = false;
        fpsDraftDirty = false;
        if (hadDrafts && tabActive && !suppressExternalDraftNotice) {
          NotifyToast?.Invoke($"已切换至「{next.CurrentPresetName ?? "—"}」，未应用草稿已重置", false, true, 3000);
        }
      }

      syncing = true;
      try {
        presetPicker.UpdateState(next.CurrentPreset, next.CurrentPresetName, next.PresetNames, !next.FanCleaning && !IsDraggingSlider);
        string pickerTip = next.FanCleaning
          ? "正在执行风扇反转除尘，暂不可切换预设"
          : $"当前预设：{next.CurrentPresetName ?? "—"}（点击直接切换其他预设）";
        if (tip.GetToolTip(presetPicker) != pickerTip) tip.SetToolTip(presetPicker, pickerTip);

        if (hasCpu) {
          if (!cpuDraftDirty && !cpuSlider.IsDragging) {
            draftCpuWatts = next.CpuPowerWatts ?? (caps.CpuPowerDefault > 0 ? caps.CpuPowerDefault : 100);
            cpuSlider.SetValueSilent(draftCpuWatts);
          }
          cpuSlider.Enabled = !locked;
        }
        if (hasTpp) {
          if (!tppDraftDirty && !tppSlider.IsDragging) {
            draftTppWatts = next.TppWatts ?? Math.Max(caps.TppMin, Math.Min(caps.TppMax, caps.TppDefault));
            tppSlider.SetValueSilent(draftTppWatts);
          }
          tppSlider.Enabled = !locked;
        }
        if (hasFps) {
          if (!fpsDraftDirty && !fpsSlider.IsDragging) {
            int val = next.MaxFrameRate >= 0 ? next.MaxFrameRate : 0;
            draftFpsIdx = FpsToIndex(val);
            fpsSlider.SetValueSilent(draftFpsIdx);
          }
          fpsSlider.Enabled = !locked;
        }

        tgpToggle.SetCheckedSilent(next.TgpOn);
        tgpToggle.Enabled = !locked;
        ppabToggle.SetCheckedSilent(next.PpabOn);
        ppabToggle.Enabled = !locked;
        dStateSeg.SetIndexSilent(next.DState == "low" ? 1 : 0);
        dStateSeg.Enabled = !locked;

        for (int i = 0; i < gfxButtons.Count && i < gfxOptions.Count; i++) {
          gfxButtons[i].Active = gfxOptions[i].Code == next.GfxModeCode;
          gfxButtons[i].Enabled = !locked;
          gfxButtons[i].Invalidate();
        }
        hotSwitchBtn.Visible = gfxOptions.Count > 0 && next.CanHotSwitch;
        hotSwitchBtn.Enabled = !locked;
      } finally {
        syncing = false;
      }
      UpdateDraftButtons();
      inner.Invalidate();
    }

    void UpdateDraftButtons() {
      bool locked = !string.IsNullOrEmpty(snap?.PerfLockedReason);
      bool hasCpuSet = snap?.CpuPowerWatts.HasValue == true;
      cpuApplyBtn.Enabled = !locked && (cpuDraftDirty || !hasCpuSet);
      cpuClearBtn.Enabled = !locked && hasCpuSet;
      cpuResetBtn.Enabled = !locked && cpuDraftDirty;

      bool hasTppSet = snap?.TppWatts.HasValue == true;
      tppApplyBtn.Enabled = !locked && (tppDraftDirty || !hasTppSet);
      tppClearBtn.Enabled = !locked && hasTppSet;
      tppResetBtn.Enabled = !locked && tppDraftDirty;

      bool hasFpsSet = snap != null && snap.MaxFrameRate >= 0;
      fpsApplyBtn.Enabled = !locked && (fpsDraftDirty || !hasFpsSet);
      fpsUnlimitBtn.Enabled = !locked && (snap == null || snap.MaxFrameRate != 0);
      fpsClearBtn.Enabled = !locked && hasFpsSet;
      fpsResetBtn.Enabled = !locked && fpsDraftDirty;
    }

    internal void RefreshTheme() {
      BackColor = Page;
      ApplyScrollTheme(this);
      inner.BackColor = Page;
      foreach (Control c in inner.Controls) {
        c.BackColor = c == presetPicker ? Page : Card;
        c.Invalidate();
      }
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
      if (IsDraggingSlider) return;
      if (scroller != null && scroller.HandleMouseWheel(e.Delta)) return;
      base.OnMouseWheel(e);
      scroller?.InvalidateVisibleViewport();
    }

    void ApplyCpuDraft() {
      if (actions == null) return;
      var res = actions.SetCpuPower(draftCpuWatts);
      if (res.Ok) cpuDraftDirty = false;
      SetFeedback(res, $"CPU 功耗上限已设为 {draftCpuWatts} W");
      UpdateDraftButtons();
    }

    void ClearCpuLimit() {
      if (actions == null) return;
      var res = actions.SetCpuPower(null);
      if (res.Ok) cpuDraftDirty = false;
      SetFeedback(res, "已取消 CPU 功耗限制（改为「不设置」）");
      UpdateDraftButtons();
    }

    void ResetCpuDraft() {
      cpuDraftDirty = false;
      draftCpuWatts = snap?.CpuPowerWatts ?? (actions?.Capabilities?.CpuPowerDefault ?? 100);
      syncing = true;
      try { cpuSlider.SetValueSilent(draftCpuWatts); } finally { syncing = false; }
      NotifyToast?.Invoke("已还原 CPU 功耗草稿", false, false, 2000);
      UpdateDraftButtons();
      inner.Invalidate();
    }

    void ApplyTppDraft() {
      if (actions == null) return;
      var res = actions.SetTppPower(draftTppWatts);
      if (res.Ok) tppDraftDirty = false;
      SetFeedback(res, $"TPP 联合功耗上限已设为 {draftTppWatts} W");
      UpdateDraftButtons();
    }

    void ClearTppLimit() {
      if (actions == null) return;
      var res = actions.SetTppPower(null);
      if (res.Ok) tppDraftDirty = false;
      SetFeedback(res, "TPP 联合功耗已改为「不设置」");
      UpdateDraftButtons();
    }

    void ResetTppDraft() {
      tppDraftDirty = false;
      var caps = actions?.Capabilities;
      draftTppWatts = snap?.TppWatts ?? (caps != null ? Math.Max(caps.TppMin, Math.Min(caps.TppMax, caps.TppDefault)) : 100);
      syncing = true;
      try { tppSlider.SetValueSilent(draftTppWatts); } finally { syncing = false; }
      NotifyToast?.Invoke("已还原 TPP 草稿", false, false, 2000);
      UpdateDraftButtons();
      inner.Invalidate();
    }

    void ApplyFpsDraft() {
      if (actions == null) return;
      int fps = IndexToFps(draftFpsIdx);
      var res = actions.SetMaxFrameRate(fps);
      if (res.Ok) fpsDraftDirty = false;
      SetFeedback(res, fps > 0 ? $"GPU 最大帧率已设为 {fps} FPS" : "GPU 最大帧率已设为不限制");
      UpdateDraftButtons();
    }

    void UnlimitFps() {
      if (actions == null) return;
      var res = actions.SetMaxFrameRate(0);
      if (res.Ok) {
        fpsDraftDirty = false;
        draftFpsIdx = FpsToIndex(0);
        syncing = true;
        try { fpsSlider.SetValueSilent(draftFpsIdx); } finally { syncing = false; }
      }
      SetFeedback(res, "GPU 最大帧率已设为「不限制」");
      UpdateDraftButtons();
    }

    void ClearFpsLimit() {
      if (actions == null) return;
      var res = actions.SetMaxFrameRate(-1);
      if (res.Ok) fpsDraftDirty = false;
      SetFeedback(res, "GPU 最大帧率已解除并改为「不设置」");
      UpdateDraftButtons();
    }

    void ResetFpsDraft() {
      fpsDraftDirty = false;
      draftFpsIdx = FpsToIndex(snap != null && snap.MaxFrameRate >= 0 ? snap.MaxFrameRate : 0);
      syncing = true;
      try { fpsSlider.SetValueSilent(draftFpsIdx); } finally { syncing = false; }
      NotifyToast?.Invoke("已还原限帧草稿", false, false, 2000);
      UpdateDraftButtons();
      inner.Invalidate();
    }

    void ApplyGpuChange() {
      if (syncing || actions == null) return;
      string dStateVal = dStateSeg.SelectedIndex == 1 ? "low" : "normal";
      var res = actions.SetGpuPower(tgpToggle.Checked, ppabToggle.Checked, dStateVal);
      SetFeedback(res, $"GPU 策略已更新（TGP {(tgpToggle.Checked ? "开" : "关")} · PPAB {(ppabToggle.Checked ? "开" : "关")} · {(dStateVal == "low" ? "低功耗" : "标准")}）");
    }

    void OnSelectGfxMode(GfxModeOption opt) {
      if (actions == null || snap == null) return;
      if (snap.GfxModeCode == opt.Code) {
        NotifyToast?.Invoke($"当前 BIOS 显卡模式已是「{opt.Label}」", false, false, 2200);
        return;
      }
      string msg = opt.ConfirmUma
        ? Strings.GfxUMAConfirm
        : $"确定将 BIOS 显卡模式切换为「{opt.Label}」？\n\n{opt.Desc}";
      string title = opt.ConfirmUma ? Strings.GfxUMATitle : "切换 BIOS 显卡模式";
      if (MessageBox.Show(FindForm(), msg, title, MessageBoxButtons.YesNo,
          opt.ConfirmUma ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes) {
        return;
      }
      var res = actions.SetGfxMode(opt.Code);
      SetFeedback(res, res.NeedReboot ? $"BIOS 模式已切换至「{opt.Label}」，请重启电脑后生效" : $"BIOS 模式已切换至「{opt.Label}」");
    }

    void OnHotSwitch() {
      if (actions == null) return;
      var res = actions.TriggerHotSwitch();
      SetFeedback(res, "已打开 NVIDIA Advanced Optimus 热切换面板，切换完成后可点「刷新检测」核对实际输出");
    }

    void SetFeedback(CommandResult res, string okText) {
      if (res == null) return;
      string msg = res.Ok ? (res.Message ?? okText) : (res.Message ?? "操作失败");
      NotifyToast?.Invoke(msg, !res.Ok, res.Ok && res.NeedReboot, res.Ok ? (res.NeedReboot ? 5500 : 3500) : 8000);
      if (!res.Ok && snap != null) UpdateState(snap, false);
      else inner.Invalidate();
    }

    void PaintInner(object sender, PaintEventArgs e) {
      var g = e.Graphics;
      Begin(g, dpi);
      PaintSubPageMica(g, -AutoScrollPosition.Y / dpi, totalHeight);

      Label(g, "性能调校", 16, 16, 220, 42, 24, Ink, true);
      Label(g, "管理 CPU / TPP / GPU 功耗策略、全局限帧以及 BIOS 显卡模式与实际输出。", 17, 58, 600, 24, 13, Muted);

      // Row 1 Left Card: CPU Power Limit (16, 96, 385, 256)
      FluentCard(g, 16, 96, 385, 256, 8);
      Icon(g, "cpu", Mint, 36, 118, 18);
      Label(g, "CPU 功耗限制", 60, 111, 146, 32, 15, Ink, true);
      string liveCpuW = snap?.Reading?.CpuPower != null ? $"实时 {snap.Reading.CpuPower.Value:0} W" : "实时 —";
      Label(g, liveCpuW, 232, 112, 148, 30, 13, Muted, false, StringAlignment.Far, "Segoe UI");

      bool hasCpu = actions?.Capabilities?.HasCpuPower == true;
      if (hasCpu) {
        Label(g, "当前配置", 36, 156, 76, 26, 13, Soft);
        string cfgText = snap?.CpuPowerWatts.HasValue == true ? $"{snap.CpuPowerWatts.Value} W" : "未设置";
        Label(g, cfgText, 112, 156, 150, 26, 13.5f, Ink, true);
        if (cpuDraftDirty) Badge(g, $"未应用 · {draftCpuWatts} W", 272, 158, Warn, Warn);
        Label(g, "调整滑块仅修改草稿，点击「应用限制」后一次性下发。", 36, 192, 346, 24, 12, Soft);
        Label(g, "「取消限制」仅清除 OSH 功耗设置，不会重置 BIOS。", 36, 266, 346, 20, 11.5f, Soft);
      } else {
        Label(g, "当前机型未暴露 CPU 功耗限制接口，此项不可用。", 36, 180, 346, 48, 13, Muted);
      }

      // Row 1 Right Card: GPU Power (417, 96, 385, 256)
      FluentCard(g, 417, 96, 385, 256, 8);
      Icon(g, "gpu", Violet, 437, 118, 18);
      Label(g, "GPU 功耗策略", 461, 111, 146, 32, 15, Ink, true);
      string liveGpuW = snap?.Reading?.GpuPower != null ? $"实时 {snap.Reading.GpuPower.Value:0} W" : "实时 —";
      Label(g, liveGpuW, 634, 112, 148, 30, 13, Muted, false, StringAlignment.Far, "Segoe UI");

      Label(g, "TGP 完整功耗", 437, 160, 220, 22, 13.5f, Ink);
      Label(g, "释放独立显卡完整功耗上限", 437, 182, 260, 20, 12, Soft);
      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 437, 210, 782, 210);

      Label(g, "PPAB 动态加速", 437, 218, 220, 22, 13.5f, Ink);
      Label(g, "CPU 与 GPU 协同动态分配功耗", 437, 240, 260, 20, 12, Soft);
      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 437, 270, 782, 270);

      Label(g, "DState 档位", 437, 286, 150, 22, 13.5f, Ink);
      Label(g, "低功耗档更省电安静", 437, 308, 160, 20, 12, Soft);

      // Row 2 (Dynamic): TPP Concurrent TDP & GPU Max Frame Rate (2-column when both supported)
      if (row2SideBySide) {
        // Left Card: TPP (16, yTpp, 385, 184)
        FluentCard(g, 16, yTpp, 385, 184, 8);
        Icon(g, "perf", Mint, 34, yTpp + 20, 18);
        Label(g, "TPP 联合功耗", 58, yTpp + 14, 150, 30, 15, Ink, true);
        string tppCur = snap?.TppWatts.HasValue == true ? $"当前 {snap.TppWatts.Value} W" : "不设置";
        float tw = BadgeWidth(g, tppCur, 150);
        Badge(g, tppCur, 383 - tw, yTpp + 18, Blue, AccentText, 150);

        if (tppDraftDirty) {
          Badge(g, $"未应用 · {draftTppWatts} W", 34, yTpp + 98, Warn, Warn, 164);
          Label(g, "点击「应用限制」写入硬件", 204, yTpp + 98, 179, 22, 11.5f, Warn, false, StringAlignment.Far);
        } else {
          Label(g, "CPU + GPU 联合上限，「不设置」不重置 BIOS。", 34, yTpp + 98, 349, 22, 11.5f, Soft);
        }

        // Right Card: GPU Max Frame Rate (417, yFps, 385, 184)
        FluentCard(g, 417, yFps, 385, 184, 8);
        Icon(g, "fast", Violet, 435, yFps + 20, 18);
        Label(g, "GPU 最大帧率", 459, yFps + 14, 150, 30, 15, Ink, true);
        string fpsCur = snap == null || snap.MaxFrameRate < 0 ? "不设置"
          : (snap.MaxFrameRate == 0 ? "不限制" : $"{snap.MaxFrameRate} FPS");
        float fw = BadgeWidth(g, fpsCur, 140);
        Badge(g, fpsCur, 784 - fw, yFps + 18, Blue, AccentText, 140);

        if (fpsDraftDirty) {
          int df = IndexToFps(draftFpsIdx);
          string dPill = df > 0 ? $"未应用 · {df} FPS" : "未应用 · 不限制";
          Badge(g, dPill, 435, yFps + 98, Warn, Warn, 172);
          Label(g, "点击「应用」下发驱动", 612, yFps + 98, 172, 22, 11.5f, Warn, false, StringAlignment.Far);
        } else if (!string.IsNullOrEmpty(snap?.MaxFrameRateError)) {
          float ew = Badge(g, "驱动异常", 435, yFps + 98, Danger, Danger, 90);
          Label(g, snap.MaxFrameRateError, 435 + ew + 8, yFps + 98, 784 - (435 + ew + 8), 22, 11.5f, Danger);
        } else {
          Label(g, "「不限制」下发 0；「不设置」本预设不覆盖。", 435, yFps + 98, 349, 22, 11.5f, Soft);
        }
      } else {
        if (yTpp >= 0) {
          FluentCard(g, 16, yTpp, 786, 160, 8);
          Icon(g, "perf", Mint, 36, yTpp + 20, 18);
          Label(g, "TPP 联合功耗上限（CPU + GPU）", 60, yTpp + 14, 290, 30, 15, Ink, true);
          string tppCur = snap?.TppWatts.HasValue == true ? $"当前：{snap.TppWatts.Value} W" : "当前：不设置";
          float tw = BadgeWidth(g, tppCur, 180);
          Badge(g, tppCur, 782 - tw, yTpp + 18, Blue, AccentText, 180);
          if (tppDraftDirty) {
            string dPill = $"未应用 · {draftTppWatts} W";
            float dw = BadgeWidth(g, dPill, 180);
            Badge(g, dPill, 782 - tw - 8 - dw, yTpp + 18, Warn, Warn, 180);
          }
          Label(g, "「不设置」表示停止由 OSH 主动下发联合功耗，不重置 BIOS 默认值。",
            346, yTpp + 112, 436, 26, 12, Soft, false, StringAlignment.Far);
        }

        if (yFps >= 0) {
          FluentCard(g, 16, yFps, 786, 160, 8);
          Icon(g, "fast", Violet, 36, yFps + 20, 18);
          Label(g, "GPU 最大帧率限制", 60, yFps + 14, 220, 30, 15, Ink, true);
          string fpsCur = snap == null || snap.MaxFrameRate < 0 ? "当前：不设置"
            : (snap.MaxFrameRate == 0 ? "当前：不限制" : $"当前：{snap.MaxFrameRate} FPS");
          float fw = BadgeWidth(g, fpsCur, 180);
          Badge(g, fpsCur, 782 - fw, yFps + 18, Blue, AccentText, 180);
          if (fpsDraftDirty) {
            int df = IndexToFps(draftFpsIdx);
            string dPill = df > 0 ? $"未应用 · {df} FPS" : "未应用 · 不限制";
            float dw = BadgeWidth(g, dPill, 180);
            Badge(g, dPill, 782 - fw - 8 - dw, yFps + 18, Warn, Warn, 180);
          } else if (!string.IsNullOrEmpty(snap?.MaxFrameRateError)) {
            string errPill = "驱动下发异常";
            float ew = BadgeWidth(g, errPill, 140);
            Badge(g, errPill, 782 - fw - 8 - ew, yFps + 18, Danger, Danger, 140);
          }
          bool hasFpsErr = !string.IsNullOrEmpty(snap?.MaxFrameRateError);
          Label(g, hasFpsErr ? snap.MaxFrameRateError : "「不限制」下发 0；「不设置」解除限帧且本预设不覆盖",
            426, yFps + 112, 356, 26, 12, hasFpsErr ? Danger : Soft, false, StringAlignment.Far);
        }
      }

      // Card 4: BIOS Graphics Mode & Live Runtime Panel Output
      int gfxCardH = gfxOptions.Count > 0 ? 338 : 164;
      FluentCard(g, 16, yGfx, 786, gfxCardH, 8);
      Icon(g, "overlay", Mint, 36, yGfx + 20, 18);
      Label(g, "BIOS 显卡模式与实际输出", 60, yGfx + 14, 260, 30, 15, Ink, true);

      if (snap != null && snap.GfxModeCode >= 0) {
        string curGfx = "BIOS · " + snap.GfxModeLabel;
        float gw = BadgeWidth(g, curGfx, 240);
        Badge(g, curGfx, 782 - gw, yGfx + 18, snap.GfxModeCode == 1 ? Success : Blue,
          snap.GfxModeCode == 1 ? Success : AccentText, 240);
        if (snap.PendingGfxModeCode >= 0 && !string.IsNullOrEmpty(snap.PendingGfxModeLabel)) {
          string pend = "待重启 → " + snap.PendingGfxModeLabel;
          float pw2 = BadgeWidth(g, pend, 220);
          Badge(g, pend, 782 - gw - 8 - pw2, yGfx + 18, Warn, Warn, 220);
        }
      }

      if (gfxOptions.Count > 0) {
        Label(g, "此处修改的是 HP BIOS 显卡模式（标准切换需重启生效）；在 Advanced Optimus 下可通过 NVIDIA 热切换免重启改变运行时输出。",
          36, yGfx + 50, 746, 32, 12, Muted);

        GfxModeOption activeOpt = null;
        if (snap != null) {
          foreach (var o in gfxOptions) if (o.Code == snap.GfxModeCode) { activeOpt = o; break; }
        }
        if (activeOpt != null) {
          Label(g, "当前 BIOS 模式说明：" + activeOpt.Desc, 36, yGfx + 148, 746, 24, 12, Muted);
        }

        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yGfx + 182, 782, yGfx + 182);
        PaintRuntimeRouteRow(g, yGfx + 196);

        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yGfx + 272, 782, yGfx + 272);
        string statusLine = !string.IsNullOrEmpty(snap?.PerfLockedReason)
          ? "性能控制暂时锁定：" + snap.PerfLockedReason
          : "提示：超频、锁频、ICCMax 与 DB 专家项继续保留在系统托盘右键「性能控制」菜单。";
        Color statusColor = !string.IsNullOrEmpty(snap?.PerfLockedReason) ? Warn : Soft;
        Label(g, statusLine, 36, yGfx + 286, hotSwitchBtn.Visible ? 534 : 746, 34, 12, statusColor);
      } else {
        Label(g, "当前设备未检测到支持切换的 BIOS 双显卡模式（或仅配备集成显卡）。", 36, yGfx + 50, 746, 26, 12.5f, Muted);
        PaintRuntimeRouteRow(g, yGfx + 84);
      }
    }

    void PaintRuntimeRouteRow(Graphics g, int y) {
      Label(g, "内置屏实际输出", 36, y + 2, 118, 24, 13, Soft, true);
      if (routeLoading) {
        Dot(g, Blue, 162, y + 14, 4);
        Label(g, "正在通过 Windows DisplayConfig 检测内置屏活动输出路径…", 174, y + 2, 500, 24, 13, Muted);
      } else if (routeSnap != null) {
        Color dotColor = routeSnap.Kind == DisplayRouteKind.Discrete ? Success
          : routeSnap.Kind == DisplayRouteKind.Integrated ? Blue : Warn;
        Dot(g, dotColor, 162, y + 14, 4.5f);
        string headline = routeSnap.Kind == DisplayRouteKind.PanelInactive || routeSnap.Kind == DisplayRouteKind.Unknown
          ? routeSnap.Summary
          : $"{routeSnap.GpuName}  ·  {routeSnap.Summary}";
        Label(g, headline, 174, y + 1, 504, 24, 13, Ink, true);
        string sub = string.IsNullOrEmpty(routeSnap.Detail)
          ? (string.IsNullOrEmpty(routeSnap.UpdatedAt) ? "" : $"检测时间 {routeSnap.UpdatedAt}")
          : $"{routeSnap.Detail}" + (string.IsNullOrEmpty(routeSnap.UpdatedAt) ? "" : $"  ·  {routeSnap.UpdatedAt} 检测");
        Label(g, sub, 174, y + 28, 504, 22, 11.5f, Soft);
      } else {
        Dot(g, Soft, 162, y + 14, 4);
        Label(g, "尚未检测，点击右侧「刷新检测」查询当前实际输出 GPU。", 174, y + 2, 500, 24, 12.5f, Soft);
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        scroller?.Dispose();
        displayDebounce.Stop();
        displayDebounce.Dispose();
        CancelRouteQuery();
        if (displayEventHooked) {
          SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
          displayEventHooked = false;
        }
        tip.Dispose();
      }
      base.Dispose(disposing);
    }
  }
}
