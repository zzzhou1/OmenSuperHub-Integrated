using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterPerfPage : Panel, IStudioWheelTarget {
    readonly float dpi;
    readonly Canvas inner;
    readonly StudioSmoothScroller scroller;
    readonly StudioPresetPicker presetPicker;
    readonly StudioSegmented cpuModeSeg, tppModeSeg, fpsModeSeg;
    readonly StudioSlider cpuSlider, tppSlider, fpsSlider;
    readonly StudioButton cpuApplyBtn, cpuResetBtn;
    readonly StudioButton tppApplyBtn, tppResetBtn;
    readonly StudioButton fpsApplyBtn, fpsResetBtn;
    readonly StudioToggle tgpToggle, ppabToggle;
    readonly StudioSegmented dStateSeg;
    readonly StudioButton hotSwitchBtn, refreshRouteBtn;
    readonly List<StudioButton> gfxButtons = new List<StudioButton>();
    readonly List<GfxModeOption> gfxOptions = new List<GfxModeOption>();
    readonly StudioToolTip tip = new StudioToolTip(320, 120);
    readonly System.Windows.Forms.Timer displayDebounce = new System.Windows.Forms.Timer { Interval = 260 };
    RectangleF gfxInfoRect;
    bool hoverGfxInfo;
    string lastInnerTip;

    IControlActions actions;
    IControlDiagnostics diag;
    ControlSnapshot snap;
    DisplayRouteSnapshot routeSnap;
    CancellationTokenSource routeCts;
    int routeVersion;
    bool routeLoading, routeDirty = true, tabActive, displayEventHooked;

    string lastPresetKey;
    bool syncing;
    bool draftCpuCustom;
    int draftCpuWatts = 100, cpuGestureStartWatts = 100;
    bool cpuDraftDirty, cpuGestureStartDirty;
    bool draftTppCustom;
    int draftTppWatts = 100, tppGestureStartWatts = 100;
    bool tppDraftDirty, tppGestureStartDirty;
    int[] frameRates = new int[0];
    int fpsMinCustomIdx;
    int draftFpsMode; // 0=NotSet(-1), 1=Unlimited(0), 2=Custom(>0)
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
      AutoScroll = false;

      inner = new Canvas { BackColor = Page };
      inner.Size = new Size(Px(844), Px(740));
      inner.Paint += PaintInner;
      inner.MouseMove += OnInnerMouseMove;
      inner.MouseLeave += (s, e) => { if (hoverGfxInfo) { hoverGfxInfo = false; lastInnerTip = ""; tip.SetToolTip(inner, ""); inner.Invalidate(); } };
      Controls.Add(inner);
      scroller = new StudioSmoothScroller(this, inner, dpi, () => IsDraggingSlider);

      presetPicker = new StudioPresetPicker(dpi) { BackColor = Page };
      presetPicker.SetBounds(Px(600), Px(20), Px(202), Px(BtnHeight));
      presetPicker.PresetSelected += key => RequestPresetSwitch?.Invoke(key);
      inner.Controls.Add(presetPicker);

      // Row 1 Left Card: CPU Power Limit (x=16, y=96, w=385, h=256)
      cpuModeSeg = new StudioSegmented(dpi, new[] { "不设置", "自定义" }) { BackColor = Card };
      cpuModeSeg.SetBounds(Px(36), Px(156), Px(345), Px(BtnHeight));
      cpuModeSeg.SelectionChanged += idx => {
        if (syncing) return;
        draftCpuCustom = idx == 1;
        RecomputeCpuDirty();
        UpdateDraftButtons();
        inner.Invalidate();
      };
      inner.Controls.Add(cpuModeSeg);

      cpuSlider = new StudioSlider(dpi, 10, 254, " W", () => Mint) { BackColor = Card, LabelWidth = 58 };
      cpuSlider.SetBounds(Px(36), Px(206), Px(345), Px(36));
      cpuSlider.BeginGesture += () => {
        cpuGestureStartWatts = draftCpuWatts;
        cpuGestureStartDirty = cpuDraftDirty;
      };
      cpuSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftCpuCustom = true;
        draftCpuWatts = cpuSlider.Value;
        RecomputeCpuDirty();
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

      cpuResetBtn = Btn("还原", null, 247, 304, 58, CompactBtnH, ResetCpuDraft, Card);
      cpuApplyBtn = Btn("应用", "check", 311, 304, 70, CompactBtnH, ApplyCpuDraft, Card);
      cpuApplyBtn.Primary = true;

      // Row 1 Right Card: GPU Power Controls (x=417, y=96, w=385, h=256)
      tgpToggle = new StudioToggle(dpi) { Text = "", AccessibleName = "TGP 完整功耗", BackColor = Card };
      tgpToggle.SetBounds(Px(738), Px(165), Px(44), Px(30));
      tgpToggle.CheckedChanged += (s, e) => ApplyGpuChange();
      inner.Controls.Add(tgpToggle);

      ppabToggle = new StudioToggle(dpi) { Text = "", AccessibleName = "PPAB 动态加速", BackColor = Card };
      ppabToggle.SetBounds(Px(738), Px(223), Px(44), Px(30));
      ppabToggle.CheckedChanged += (s, e) => ApplyGpuChange();
      inner.Controls.Add(ppabToggle);

      dStateSeg = new StudioSegmented(dpi, new[] { "标准", "低功耗" }) { BackColor = Card };
      dStateSeg.SetBounds(Px(608), Px(281), Px(174), Px(BtnHeight));
      dStateSeg.SelectionChanged += idx => ApplyGpuChange();
      inner.Controls.Add(dStateSeg);

      // Card 2 (Dynamic): TPP Concurrent TDP
      tppModeSeg = new StudioSegmented(dpi, new[] { "不设置", "自定义" }) { BackColor = Card };
      tppModeSeg.SelectionChanged += idx => {
        if (syncing) return;
        draftTppCustom = idx == 1;
        RecomputeTppDirty();
        UpdateDraftButtons();
        inner.Invalidate();
      };
      inner.Controls.Add(tppModeSeg);

      tppSlider = new StudioSlider(dpi, 20, 254, " W", () => Mint) { BackColor = Card, LabelWidth = 58 };
      tppSlider.BeginGesture += () => {
        tppGestureStartWatts = draftTppWatts;
        tppGestureStartDirty = tppDraftDirty;
      };
      tppSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftTppCustom = true;
        draftTppWatts = tppSlider.Value;
        RecomputeTppDirty();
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

      tppResetBtn = Btn("还原", null, 247, 0, 58, CompactBtnH, ResetTppDraft, Card);
      tppApplyBtn = Btn("应用", "check", 311, 0, 70, CompactBtnH, ApplyTppDraft, Card);
      tppApplyBtn.Primary = true;

      // Card 3 (Dynamic): GPU Max Frame Rate
      fpsModeSeg = new StudioSegmented(dpi, new[] { "不设置", "不限制", "自定义" }) { BackColor = Card };
      fpsModeSeg.SelectionChanged += idx => {
        if (syncing) return;
        draftFpsMode = idx;
        RecomputeFpsDirty();
        UpdateDraftButtons();
        inner.Invalidate();
      };
      inner.Controls.Add(fpsModeSeg);

      fpsSlider = new StudioSlider(dpi, 0, 1, "", () => DataGpu) {
        BackColor = Card,
        LabelWidth = 72,
        Formatter = idx => {
          int fps = IndexToFps(idx);
          return fps > 0 ? fps + " FPS" : "—";
        }
      };
      fpsSlider.BeginGesture += () => {
        fpsGestureStartIdx = draftFpsIdx;
        fpsGestureStartDirty = fpsDraftDirty;
      };
      fpsSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftFpsMode = 2;
        draftFpsIdx = fpsSlider.Value;
        RecomputeFpsDirty();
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

      fpsResetBtn = Btn("还原", null, 648, 0, 58, CompactBtnH, ResetFpsDraft, Card);
      fpsApplyBtn = Btn("应用", "check", 712, 0, 70, CompactBtnH, ApplyFpsDraft, Card);
      fpsApplyBtn.Primary = true;

      // Card 4 (Dynamic): BIOS Graphics Mode & Live Output Route
      refreshRouteBtn = Btn("刷新检测", null, 690, 0, 92, CompactBtnH, () => RefreshDisplayRouteAsync(), Card);
      hotSwitchBtn = Btn("NVIDIA 热切换 (DDS)", "fast", 582, 0, 200, BtnHeight, OnHotSwitch, Card);

      tip.SetToolTip(cpuModeSeg, "选择「不设置」清除 OSH 限制，或选「自定义」设定 CPU 功耗上限（点击应用生效）");
      tip.SetToolTip(cpuSlider, "拖动调整 CPU PL1 功耗草稿，点击底部「应用」后一次性写入硬件");
      tip.SetToolTip(tppModeSeg, "选择「不设置」或「自定义」CPU + GPU 联合功耗上限（点击应用生效）");
      tip.SetToolTip(tppSlider, "拖动调整 TPP 联合功耗草稿，点击底部「应用」后写入硬件");
      tip.SetToolTip(fpsModeSeg, "「不设置」不覆盖驱动；「不限制」下发 0；「自定义」按下方滑块限帧");
      tip.SetToolTip(fpsSlider, "拖动调整 NVIDIA 全局最大帧率草稿，点击底部「应用」后下发驱动");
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

    int FpsToCustomIndex(int fps) {
      if (frameRates == null || frameRates.Length == 0) return 0;
      int start = Math.Min(fpsMinCustomIdx, frameRates.Length - 1);
      int best = start, bestDiff = int.MaxValue;
      for (int i = start; i < frameRates.Length; i++) {
        int d = Math.Abs(frameRates[i] - fps);
        if (d < bestDiff) { bestDiff = d; best = i; }
      }
      return best;
    }

    int TargetFpsValue() => draftFpsMode == 0 ? -1 : draftFpsMode == 1 ? 0 : IndexToFps(draftFpsIdx);

    void RecomputeCpuDirty() {
      bool liveCustom = snap?.CpuPowerWatts.HasValue == true;
      int liveWatts = snap?.CpuPowerWatts ?? draftCpuWatts;
      cpuDraftDirty = (draftCpuCustom != liveCustom) || (draftCpuCustom && draftCpuWatts != liveWatts);
    }

    void RecomputeTppDirty() {
      bool liveCustom = snap?.TppWatts.HasValue == true;
      int liveWatts = snap?.TppWatts ?? draftTppWatts;
      tppDraftDirty = (draftTppCustom != liveCustom) || (draftTppCustom && draftTppWatts != liveWatts);
    }

    void RecomputeFpsDirty() {
      int liveVal = snap != null ? snap.MaxFrameRate : -1;
      fpsDraftDirty = TargetFpsValue() != liveVal;
    }

    internal void Bind(IControlActions ctrl) {
      actions = ctrl;
      diag = ctrl as IControlDiagnostics;
      var caps = actions?.Capabilities;
      bool hasCpu = caps?.HasCpuPower == true;
      cpuModeSeg.Visible = cpuSlider.Visible = hasCpu;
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
      fpsMinCustomIdx = (frameRates.Length > 1 && frameRates[0] == 0) ? 1 : 0;
      if (frameRates.Length > 0) {
        fpsSlider.SetRange(fpsMinCustomIdx, Math.Max(fpsMinCustomIdx, frameRates.Length - 1));
        draftFpsIdx = FpsToCustomIndex(120);
        fpsSlider.SetValueSilent(draftFpsIdx);
      }

      RebuildGfxButtons();
      RelayoutCards();
      UpdateDraftButtons();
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

        tppModeSeg.Visible = tppSlider.Visible = true;
        tppModeSeg.SetBounds(Px(36), Px(y + 56), Px(345), Px(30));
        tppSlider.LabelWidth = 58;
        tppSlider.SetBounds(Px(36), Px(y + 98), Px(345), Px(36));
        tppResetBtn.SetBounds(Px(247), Px(y + 162), Px(58), Px(CompactBtnH));
        tppApplyBtn.SetBounds(Px(311), Px(y + 162), Px(70), Px(CompactBtnH));

        fpsModeSeg.Visible = fpsSlider.Visible = true;
        fpsModeSeg.SetBounds(Px(437), Px(y + 56), Px(345), Px(30));
        fpsSlider.LabelWidth = 68;
        fpsSlider.SetBounds(Px(437), Px(y + 98), Px(345), Px(36));
        fpsResetBtn.SetBounds(Px(648), Px(y + 162), Px(58), Px(CompactBtnH));
        fpsApplyBtn.SetBounds(Px(712), Px(y + 162), Px(70), Px(CompactBtnH));

        y += 206 + 16;
      } else {
        if (hasTpp) {
          yTpp = y;
          tppModeSeg.Visible = tppSlider.Visible = true;
          tppModeSeg.SetBounds(Px(36), Px(y + 56), Px(220), Px(30));
          tppSlider.LabelWidth = 64;
          tppSlider.SetBounds(Px(272), Px(y + 53), Px(510), Px(36));
          tppResetBtn.SetBounds(Px(648), Px(y + 124), Px(58), Px(CompactBtnH));
          tppApplyBtn.SetBounds(Px(712), Px(y + 124), Px(70), Px(CompactBtnH));
          y += 168 + 16;
        } else {
          yTpp = -1;
          tppModeSeg.Visible = tppSlider.Visible = tppApplyBtn.Visible = tppResetBtn.Visible = false;
        }

        if (hasFps) {
          yFps = y;
          fpsModeSeg.Visible = fpsSlider.Visible = true;
          fpsModeSeg.SetBounds(Px(36), Px(y + 56), Px(250), Px(30));
          fpsSlider.LabelWidth = 76;
          fpsSlider.SetBounds(Px(302), Px(y + 53), Px(480), Px(36));
          fpsResetBtn.SetBounds(Px(648), Px(y + 124), Px(58), Px(CompactBtnH));
          fpsApplyBtn.SetBounds(Px(712), Px(y + 124), Px(70), Px(CompactBtnH));
          y += 168 + 16;
        } else {
          yFps = -1;
          fpsModeSeg.Visible = fpsSlider.Visible = fpsApplyBtn.Visible = fpsResetBtn.Visible = false;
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
      inner.Size = new Size(Px(844), Px(totalHeight));
      scroller.ClampToBounds();
    }

    internal void OnTabActivated() {
      tabActive = true;
      scroller?.FlashThumb();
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
            draftCpuCustom = next.CpuPowerWatts.HasValue;
            draftCpuWatts = next.CpuPowerWatts ?? (caps.CpuPowerDefault > 0 ? caps.CpuPowerDefault : 100);
            cpuModeSeg.SetIndexSilent(draftCpuCustom ? 1 : 0);
            cpuSlider.SetValueSilent(draftCpuWatts);
          }
          cpuModeSeg.Enabled = !locked;
        }
        if (hasTpp) {
          if (!tppDraftDirty && !tppSlider.IsDragging) {
            draftTppCustom = next.TppWatts.HasValue;
            draftTppWatts = next.TppWatts ?? Math.Max(caps.TppMin, Math.Min(caps.TppMax, caps.TppDefault));
            tppModeSeg.SetIndexSilent(draftTppCustom ? 1 : 0);
            tppSlider.SetValueSilent(draftTppWatts);
          }
          tppModeSeg.Enabled = !locked;
        }
        if (hasFps) {
          if (!fpsDraftDirty && !fpsSlider.IsDragging) {
            draftFpsMode = next.MaxFrameRate < 0 ? 0 : next.MaxFrameRate == 0 ? 1 : 2;
            if (next.MaxFrameRate > 0) draftFpsIdx = FpsToCustomIndex(next.MaxFrameRate);
            else if (draftFpsIdx < fpsMinCustomIdx) draftFpsIdx = FpsToCustomIndex(120);
            fpsModeSeg.SetIndexSilent(draftFpsMode);
            fpsSlider.SetValueSilent(draftFpsIdx);
          }
          fpsModeSeg.Enabled = !locked;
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
      var caps = actions?.Capabilities;
      bool hasCpu = caps?.HasCpuPower == true;
      bool hasTpp = caps?.HasTpp == true;
      bool hasFps = frameRates.Length > 0;

      cpuSlider.Enabled = hasCpu && !locked && draftCpuCustom;
      cpuApplyBtn.Visible = cpuResetBtn.Visible = hasCpu && cpuDraftDirty;
      cpuApplyBtn.Enabled = cpuResetBtn.Enabled = !locked && cpuDraftDirty;

      tppSlider.Enabled = hasTpp && !locked && draftTppCustom;
      tppApplyBtn.Visible = tppResetBtn.Visible = hasTpp && tppDraftDirty;
      tppApplyBtn.Enabled = tppResetBtn.Enabled = !locked && tppDraftDirty;

      fpsSlider.Enabled = hasFps && !locked && draftFpsMode == 2;
      fpsApplyBtn.Visible = fpsResetBtn.Visible = hasFps && fpsDraftDirty;
      fpsApplyBtn.Enabled = fpsResetBtn.Enabled = !locked && fpsDraftDirty;
    }

    internal void RefreshTheme() {
      BackColor = Page;
      inner.BackColor = Page;
      scroller?.RefreshTheme();
      foreach (Control c in inner.Controls) {
        c.BackColor = c == presetPicker ? Page : Card;
        c.Invalidate();
      }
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
      if (IsDraggingSlider) return;
      if (scroller != null && scroller.HandleMouseWheel(e.Delta)) return;
      base.OnMouseWheel(e);
    }

    void ApplyCpuDraft() {
      if (actions == null) return;
      int? target = draftCpuCustom ? (int?)draftCpuWatts : null;
      var res = actions.SetCpuPower(target);
      if (res.Ok) cpuDraftDirty = false;
      SetFeedback(res, target.HasValue ? $"CPU 功耗上限已设为 {target.Value} W" : "CPU 功耗已改为「不设置」");
      UpdateDraftButtons();
    }

    void ResetCpuDraft() {
      cpuDraftDirty = false;
      draftCpuCustom = snap?.CpuPowerWatts.HasValue == true;
      draftCpuWatts = snap?.CpuPowerWatts ?? (actions?.Capabilities?.CpuPowerDefault ?? 100);
      syncing = true;
      try {
        cpuModeSeg.SetIndexSilent(draftCpuCustom ? 1 : 0);
        cpuSlider.SetValueSilent(draftCpuWatts);
      } finally { syncing = false; }
      NotifyToast?.Invoke("已还原 CPU 功耗草稿", false, false, 2000);
      UpdateDraftButtons();
      inner.Invalidate();
    }

    void ApplyTppDraft() {
      if (actions == null) return;
      int? target = draftTppCustom ? (int?)draftTppWatts : null;
      var res = actions.SetTppPower(target);
      if (res.Ok) tppDraftDirty = false;
      SetFeedback(res, target.HasValue ? $"TPP 联合功耗上限已设为 {target.Value} W" : "TPP 联合功耗已改为「不设置」");
      UpdateDraftButtons();
    }

    void ResetTppDraft() {
      tppDraftDirty = false;
      var caps = actions?.Capabilities;
      draftTppCustom = snap?.TppWatts.HasValue == true;
      draftTppWatts = snap?.TppWatts ?? (caps != null ? Math.Max(caps.TppMin, Math.Min(caps.TppMax, caps.TppDefault)) : 100);
      syncing = true;
      try {
        tppModeSeg.SetIndexSilent(draftTppCustom ? 1 : 0);
        tppSlider.SetValueSilent(draftTppWatts);
      } finally { syncing = false; }
      NotifyToast?.Invoke("已还原 TPP 草稿", false, false, 2000);
      UpdateDraftButtons();
      inner.Invalidate();
    }

    void ApplyFpsDraft() {
      if (actions == null) return;
      int fps = TargetFpsValue();
      var res = actions.SetMaxFrameRate(fps);
      if (res.Ok) fpsDraftDirty = false;
      string msg = fps > 0 ? $"GPU 最大帧率已设为 {fps} FPS" : fps == 0 ? "GPU 最大帧率已设为「不限制」" : "GPU 最大帧率已改为「不设置」";
      SetFeedback(res, msg);
      UpdateDraftButtons();
    }

    void ResetFpsDraft() {
      fpsDraftDirty = false;
      int live = snap != null ? snap.MaxFrameRate : -1;
      draftFpsMode = live < 0 ? 0 : live == 0 ? 1 : 2;
      if (live > 0) draftFpsIdx = FpsToCustomIndex(live);
      syncing = true;
      try {
        fpsModeSeg.SetIndexSilent(draftFpsMode);
        fpsSlider.SetValueSilent(draftFpsIdx);
      } finally { syncing = false; }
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
      if (StudioDialog.Show(FindForm(), msg, title, MessageBoxButtons.YesNo,
          opt.ConfirmUma ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
          opt.ConfirmUma ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.Yes) {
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

    void OnInnerMouseMove(object sender, MouseEventArgs e) {
      float lx = e.X / dpi, ly = e.Y / dpi;
      bool over = !gfxInfoRect.IsEmpty && gfxInfoRect.Contains(lx, ly);
      if (over != hoverGfxInfo) {
        hoverGfxInfo = over;
        string wanted = over
          ? "此处修改的是 HP BIOS 显卡模式（标准切换需重启生效）；在 Advanced Optimus 下可通过右下角 NVIDIA 热切换免重启改变运行时输出。超频、锁频、ICCMax 与 DB 专家项保留在系统托盘右键菜单。"
          : "";
        if (lastInnerTip != wanted) { lastInnerTip = wanted; tip.SetToolTip(inner, wanted); }
        inner.Invalidate();
      }
    }

    void PaintInner(object sender, PaintEventArgs e) {
      var g = e.Graphics;
      Begin(g, dpi);
      PaintSubPageMica(g, scroller.ScrollY / dpi, totalHeight);

      Label(g, "性能调校", 16, 14, 220, 42, FontTitle, Ink, true);
      Label(g, "管理 CPU / TPP / GPU 功耗策略、全局限帧以及 BIOS 显卡模式与实际输出。", 17, 58, 600, 24, FontBody, Muted);

      // Row 1 Left Card: CPU Power Limit (16, 96, 385, 256)
      FluentCard(g, 16, 96, 385, 256, CardRadius);
      Icon(g, "cpu", Muted, 36, 118, 16);
      Label(g, "CPU 功耗限制", 58, 112, 148, 28, FontCardTitle, Ink, true);
      string liveCpuW = snap?.Reading?.CpuPower != null ? $"实时 {snap.Reading.CpuPower.Value:0} W" : "实时 —";
      Label(g, liveCpuW, 232, 112, 149, 28, FontCaption, Muted, false, StringAlignment.Far, "Segoe UI");

      bool hasCpu = actions?.Capabilities?.HasCpuPower == true;
      if (hasCpu) {
        string cpuCur = snap?.CpuPowerWatts.HasValue == true ? $"当前生效：{snap.CpuPowerWatts.Value} W" : "当前生效：不设置";
        Label(g, cpuCur, 36, 254, 345, 22, FontCaption, Muted);
        if (cpuDraftDirty) {
          using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 290, 381, 290);
          Dot(g, Warn, 41, 318, 3.5f);
          string dText = draftCpuCustom ? $"未应用 · {draftCpuWatts} W" : "未应用 · 不设置";
          Label(g, dText, 51, 304, 190, CompactBtnH, FontCaption, Warn, false);
        } else {
          Label(g, "「不设置」仅清除 OSH 限制，不会重置 BIOS。", 36, 306, 345, 22, FontCaption, Soft);
        }
      } else {
        Label(g, "当前机型未暴露 CPU 功耗限制接口，此项不可用。", 36, 180, 345, 48, FontBody, Muted);
      }

      // Row 1 Right Card: GPU Power (417, 96, 385, 256) — unified SettingsRow
      FluentCard(g, 417, 96, 385, 256, CardRadius);
      Icon(g, "gpu", Muted, 437, 118, 16);
      Label(g, "GPU 功耗策略", 459, 112, 148, 28, FontCardTitle, Ink, true);
      string liveGpuW = snap?.Reading?.GpuPower != null ? $"实时 {snap.Reading.GpuPower.Value:0} W" : "实时 —";
      Label(g, liveGpuW, 634, 112, 148, 28, FontCaption, Muted, false, StringAlignment.Far, "Segoe UI");

      SettingsRow(g, 437, 152, 345, "TGP 完整功耗", "释放独立显卡完整功耗上限", 56, true, 56);
      SettingsRow(g, 437, 210, 345, "PPAB 动态加速", "CPU 与 GPU 协同动态分配功耗", 56, true, 56);
      SettingsRow(g, 437, 268, 345, "DState 档位", "低功耗档更省电安静", 184, false, 56);

      // Row 2 (Dynamic): TPP Concurrent TDP & GPU Max Frame Rate
      if (row2SideBySide) {
        // Left Card: TPP (16, yTpp, 385, 206)
        FluentCard(g, 16, yTpp, 385, 206, CardRadius);
        Icon(g, "perf", Muted, 36, yTpp + 22, 16);
        Label(g, "TPP 联合功耗", 58, yTpp + 16, 150, 28, FontCardTitle, Ink, true);
        string tppCur = snap?.TppWatts.HasValue == true ? $"{snap.TppWatts.Value} W" : "不设置";
        Label(g, tppCur, 232, yTpp + 16, 149, 28, FontCaption, Muted, false, StringAlignment.Far, "Segoe UI");

        if (tppDraftDirty) {
          using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yTpp + 148, 381, yTpp + 148);
          Dot(g, Warn, 41, yTpp + 176, 3.5f);
          string dText = draftTppCustom ? $"未应用 · {draftTppWatts} W" : "未应用 · 不设置";
          Label(g, dText, 51, yTpp + 162, 190, CompactBtnH, FontCaption, Warn, false);
        } else {
          Label(g, "CPU + GPU 联合上限，「不设置」不重置 BIOS。", 36, yTpp + 164, 345, 22, FontCaption, Soft);
        }

        // Right Card: GPU Max Frame Rate (417, yFps, 385, 206)
        FluentCard(g, 417, yFps, 385, 206, CardRadius);
        Icon(g, "fast", Muted, 437, yFps + 22, 16);
        Label(g, "GPU 最大帧率", 459, yFps + 16, 150, 28, FontCardTitle, Ink, true);
        string fpsCur = snap == null || snap.MaxFrameRate < 0 ? "不设置"
          : (snap.MaxFrameRate == 0 ? "不限制" : $"{snap.MaxFrameRate} FPS");
        Label(g, fpsCur, 634, yFps + 16, 148, 28, FontCaption, Muted, false, StringAlignment.Far, "Segoe UI");

        if (fpsDraftDirty) {
          using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 437, yFps + 148, 782, yFps + 148);
          Dot(g, Warn, 442, yFps + 176, 3.5f);
          int tf = TargetFpsValue();
          string dText = tf > 0 ? $"未应用 · {tf} FPS" : tf == 0 ? "未应用 · 不限制" : "未应用 · 不设置";
          Label(g, dText, 452, yFps + 162, 190, CompactBtnH, FontCaption, Warn, false);
        } else if (!string.IsNullOrEmpty(snap?.MaxFrameRateError)) {
          float ew = Badge(g, "驱动异常", 437, yFps + 164, Danger, Danger, 90);
          Label(g, snap.MaxFrameRateError, 437 + ew + 8, yFps + 164, 782 - (437 + ew + 8), 22, FontCaption, Danger);
        } else {
          Label(g, "「不限制」下发 0；「不设置」本预设不覆盖。", 437, yFps + 164, 345, 22, FontCaption, Soft);
        }
      } else {
        if (yTpp >= 0) {
          FluentCard(g, 16, yTpp, SubPageCardW, 168, CardRadius);
          Icon(g, "perf", Muted, 36, yTpp + 22, 16);
          Label(g, "TPP 联合功耗上限（CPU + GPU）", 58, yTpp + 16, 290, 28, FontCardTitle, Ink, true);
          string tppCur = snap?.TppWatts.HasValue == true ? $"当前 {snap.TppWatts.Value} W" : "当前 不设置";
          Label(g, tppCur, 560, yTpp + 16, 222, 28, FontCaption, Muted, false, StringAlignment.Far);
          if (tppDraftDirty) {
            using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yTpp + 110, 782, yTpp + 110);
            Dot(g, Warn, 41, yTpp + 138, 3.5f);
            string dText = draftTppCustom ? $"未应用 · {draftTppWatts} W" : "未应用 · 不设置";
            Label(g, dText, 51, yTpp + 124, 360, CompactBtnH, FontCaption, Warn, false);
          } else {
            Label(g, "「不设置」表示停止由 OSH 主动下发联合功耗，不重置 BIOS 默认值。", 36, yTpp + 126, 746, 22, FontCaption, Soft);
          }
        }

        if (yFps >= 0) {
          FluentCard(g, 16, yFps, SubPageCardW, 168, CardRadius);
          Icon(g, "fast", Muted, 36, yFps + 22, 16);
          Label(g, "GPU 最大帧率限制", 58, yFps + 16, 220, 28, FontCardTitle, Ink, true);
          string fpsCur = snap == null || snap.MaxFrameRate < 0 ? "当前 不设置"
            : (snap.MaxFrameRate == 0 ? "当前 不限制" : $"当前 {snap.MaxFrameRate} FPS");
          Label(g, fpsCur, 560, yFps + 16, 222, 28, FontCaption, Muted, false, StringAlignment.Far);
          if (fpsDraftDirty) {
            using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yFps + 110, 782, yFps + 110);
            Dot(g, Warn, 41, yFps + 138, 3.5f);
            int tf = TargetFpsValue();
            string dText = tf > 0 ? $"未应用 · {tf} FPS" : tf == 0 ? "未应用 · 不限制" : "未应用 · 不设置";
            Label(g, dText, 51, yFps + 124, 360, CompactBtnH, FontCaption, Warn, false);
          } else if (!string.IsNullOrEmpty(snap?.MaxFrameRateError)) {
            float ew = Badge(g, "驱动异常", 36, yFps + 126, Danger, Danger, 90);
            Label(g, snap.MaxFrameRateError, 36 + ew + 8, yFps + 126, 746 - ew - 8, 22, FontCaption, Danger);
          } else {
            Label(g, "「不限制」下发 0；「不设置」解除限帧且本预设不覆盖。", 36, yFps + 126, 746, 22, FontCaption, Soft);
          }
        }
      }

      // Card 4: BIOS Graphics Mode & Live Runtime Panel Output
      int gfxCardH = gfxOptions.Count > 0 ? 338 : 164;
      FluentCard(g, 16, yGfx, SubPageCardW, gfxCardH, CardRadius);
      Icon(g, "overlay", Muted, 36, yGfx + 22, 16);
      Label(g, "BIOS 显卡模式与实际输出", 58, yGfx + 16, 198, 28, FontCardTitle, Ink, true);
      float gfxTitleEnd = 58 + MeasureText(g, "BIOS 显卡模式与实际输出", FontCardTitle, true) + 8;
      gfxInfoRect = new RectangleF(gfxTitleEnd - 3, yGfx + 20, 20, 20);
      InfoGlyph(g, gfxTitleEnd, yGfx + 24, hoverGfxInfo);

      if (snap != null && snap.GfxModeCode >= 0) {
        string curGfx = "BIOS · " + snap.GfxModeLabel;
        float gw = BadgeWidth(g, curGfx, 240);
        Badge(g, curGfx, 782 - gw, yGfx + 19, null, null, 240);
        if (snap.PendingGfxModeCode >= 0 && !string.IsNullOrEmpty(snap.PendingGfxModeLabel)) {
          string pend = "待重启 → " + snap.PendingGfxModeLabel;
          float pw2 = BadgeWidth(g, pend, 220);
          Badge(g, pend, 782 - gw - 8 - pw2, yGfx + 19, Warn, Warn, 220);
        }
      }

      if (gfxOptions.Count > 0) {
        Label(g, "切换 BIOS 显卡输出模式（标准切换需重启生效）；Advanced Optimus 支持免重启热切换。",
          36, yGfx + 54, 746, 22, FontCaption, Muted);

        GfxModeOption activeOpt = null;
        if (snap != null) {
          foreach (var o in gfxOptions) if (o.Code == snap.GfxModeCode) { activeOpt = o; break; }
        }
        if (activeOpt != null) {
          Label(g, activeOpt.Desc, 36, yGfx + 148, 746, 24, FontCaption, Soft);
        }

        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yGfx + 182, 782, yGfx + 182);
        PaintRuntimeRouteRow(g, yGfx + 196);

        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yGfx + 272, 782, yGfx + 272);
        string statusLine = !string.IsNullOrEmpty(snap?.PerfLockedReason)
          ? "性能控制暂时锁定：" + snap.PerfLockedReason
          : "超频、锁频、ICCMax 与 DB 专家项保留在托盘右键「性能控制」菜单。";
        Color statusColor = !string.IsNullOrEmpty(snap?.PerfLockedReason) ? Warn : Soft;
        Label(g, statusLine, 36, yGfx + 286, hotSwitchBtn.Visible ? 534 : 746, 32, FontCaption, statusColor);
      } else {
        Label(g, "当前设备未检测到支持切换的 BIOS 双显卡模式（或仅配备集成显卡）。", 36, yGfx + 50, 746, 26, FontCaption, Muted);
        PaintRuntimeRouteRow(g, yGfx + 84);
      }
    }

    void PaintRuntimeRouteRow(Graphics g, int y) {
      Label(g, "内置屏实际输出", 36, y + 2, 118, 24, FontCaption, Soft, false);
      if (routeLoading) {
        Dot(g, Blue, 162, y + 14, 4);
        Label(g, "正在通过 Windows DisplayConfig 检测内置屏活动输出路径…", 174, y + 2, 500, 24, FontBody, Muted);
      } else if (routeSnap != null) {
        Color dotColor = routeSnap.Kind == DisplayRouteKind.Discrete ? Success
          : routeSnap.Kind == DisplayRouteKind.Integrated ? Blue : Warn;
        Dot(g, dotColor, 162, y + 14, 4.5f);
        string headline = routeSnap.Kind == DisplayRouteKind.PanelInactive || routeSnap.Kind == DisplayRouteKind.Unknown
          ? routeSnap.Summary
          : $"{routeSnap.GpuName}  ·  {routeSnap.Summary}";
        Label(g, headline, 174, y + 1, 504, 24, FontBody, Ink, false);
        string sub = string.IsNullOrEmpty(routeSnap.Detail)
          ? (string.IsNullOrEmpty(routeSnap.UpdatedAt) ? "" : $"检测时间 {routeSnap.UpdatedAt}")
          : $"{routeSnap.Detail}" + (string.IsNullOrEmpty(routeSnap.UpdatedAt) ? "" : $"  ·  {routeSnap.UpdatedAt} 检测");
        Label(g, sub, 174, y + 28, 504, 22, FontCaption, Soft);
      } else {
        Dot(g, Soft, 162, y + 14, 4);
        Label(g, "尚未检测，点击右侧「刷新检测」查询当前实际输出 GPU。", 174, y + 2, 500, 24, FontCaption, Soft);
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
