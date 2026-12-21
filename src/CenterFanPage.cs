using System;
using System.Drawing;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterFanPage : Panel {
    readonly float dpi;
    readonly StudioSegmented modeSeg, tableSeg, respSeg;
    readonly StudioSlider rpmSlider;
    readonly StudioPresetPicker presetPicker;
    readonly StudioButton quickCurveBtn, libraryBtn, backAutoBtn, cleanBtn;
    readonly StudioToggle protectToggle;
    readonly StudioButton[] quickRpmBtns = new StudioButton[4];
    readonly int[] quickRpmValues = { 2000, 3000, 4000, 5000 };
    readonly string[] respKeys = { "realtime", "high", "medium", "low" };
    readonly StudioToolTip tip = new StudioToolTip(320, 120);

    IControlActions actions;
    ControlSnapshot snap;
    FanControlMode viewMode;
    string lastPresetKey;
    int presetVersion, gestureVersion;
    string gesturePreset;
    bool manualEditing, syncing;
    int draftRpm = 3000;
    string lastTipText;
    int hoverInfoZone; // 0=none, 1=protectInfo, 2=cleanInfo
    RectangleF protectInfoRect, cleanInfoRect;

    internal Action<Control> OpenCurveMenu;
    internal Action OpenCurveLibrary;
    internal Action<string> RequestPresetSwitch;
    internal Action<string, bool, bool, int> NotifyToast;
    internal bool IsDraggingSlider => rpmSlider.IsDragging;
    internal bool IsMenuOpen => presetPicker.IsMenuOpen;

    internal void OnPresetChangedExternal(string nextPresetKey) {
      if (lastPresetKey == nextPresetKey && !rpmSlider.IsDragging) return;
      presetVersion++;
      lastPresetKey = nextPresetKey;
      rpmSlider.CancelActiveGesture();
      manualEditing = false;
    }

    internal CenterFanPage(float scale) {
      dpi = scale;
      DoubleBuffered = true;
      BackColor = Page;

      presetPicker = new StudioPresetPicker(dpi) { BackColor = Page };
      presetPicker.SetBounds(Px(600), Px(20), Px(202), Px(BtnHeight));
      presetPicker.PresetSelected += key => RequestPresetSwitch?.Invoke(key);
      Controls.Add(presetPicker);

      // Card 1 (x=16, y=96, w=786, h=152): Mode segmented (top padding 16px, right aligned to 782)
      modeSeg = new StudioSegmented(dpi, new[] { "自动", "狂暴", "手动" }) { BackColor = Card };
      modeSeg.SetBounds(Px(356), Px(140), Px(426), Px(34));
      modeSeg.SelectionChanged += OnModeSelected;
      Controls.Add(modeSeg);

      // Card 2 (x=16, y=264, w=786, h=206): Auto curves + response speed OR Manual RPM OR Max status
      respSeg = new StudioSegmented(dpi, new[] { "实时", "高", "中", "低" }) { BackColor = Card };
      respSeg.SetBounds(Px(554), Px(280), Px(228), Px(30));
      respSeg.SelectionChanged += OnResponseSelected;
      Controls.Add(respSeg);

      tableSeg = new StudioSegmented(dpi, new[] { "静音", "降温", "自定义" }) {
        BackColor = Card,
        AccessibleName = "原版自动风扇曲线"
      };
      tableSeg.SetBounds(Px(36), Px(324), Px(312), Px(BtnHeight));
      tableSeg.SelectionChanged += OnTableSelected;
      Controls.Add(tableSeg);

      quickCurveBtn = Btn("快速切换曲线", "curve", 474, 324, 150, BtnHeight, () => OpenCurveMenu?.Invoke(quickCurveBtn), Card);
      libraryBtn = Btn("打开曲线库", "layout", 634, 324, 148, BtnHeight, () => OpenCurveLibrary?.Invoke(), Card);
      libraryBtn.Primary = true;

      rpmSlider = new StudioSlider(dpi, 0, 6000, " RPM", () => Mint) {
        BackColor = Card, Step = 100, LabelWidth = 84,
        Formatter = v => v == 0 ? "0 RPM" : v + " RPM"
      };
      rpmSlider.SetBounds(Px(36), Px(322), Px(746), Px(36));
      rpmSlider.BeginGesture += () => {
        gestureVersion = presetVersion;
        gesturePreset = snap?.CurrentPreset ?? lastPresetKey;
      };
      rpmSlider.ValueChanged += (s, e) => {
        if (syncing) return;
        draftRpm = rpmSlider.Value;
        Invalidate();
      };
      rpmSlider.Committed += val => {
        if (syncing || actions == null) return;
        string livePreset = actions.GetSnapshot()?.CurrentPreset;
        // Block cross-preset commit if preset changed while dragging (P0-1 guard)
        if (gestureVersion != presetVersion || (!string.IsNullOrEmpty(gesturePreset) && livePreset != gesturePreset)) {
          return;
        }
        draftRpm = val;
        manualEditing = false;
        ApplyResult(actions.SetFanManualRpm(val), $"已设定手动转速 {val} RPM");
      };
      rpmSlider.Cancelled += () => {
        if (snap != null) {
          draftRpm = snap.FanMode == FanControlMode.Manual ? snap.ManualRpm : GuessRpm(snap);
          rpmSlider.SetValueSilent(draftRpm);
        }
        NotifyToast?.Invoke("已取消拖动，保持原转速", false, false, 2000);
        Invalidate();
      };
      Controls.Add(rpmSlider);

      for (int i = 0; i < quickRpmValues.Length; i++) {
        int target = quickRpmValues[i];
        var b = Btn(target + " RPM", null, 36 + i * 102, 372, 92, 32, () => {
          if (actions == null) return;
          draftRpm = target;
          manualEditing = false;
          ApplyResult(actions.SetFanManualRpm(target), $"已设定手动转速 {target} RPM");
        }, Card);
        quickRpmBtns[i] = b;
      }

      backAutoBtn = Btn("切回自动调速", "fan", 634, 326, 148, BtnHeight, () => {
        if (actions == null) return;
        manualEditing = false;
        ApplyResult(actions.SetFanAuto(), "已恢复自动温控调速");
      }, Card);
      backAutoBtn.Primary = true;

      // Card 3 (x=16, y=486, w=786, h=172): High-temp protect toggle & Dust clean button (SettingsRow)
      protectToggle = new StudioToggle(dpi) { Text = "", AccessibleName = "高温自动保护", BackColor = Card };
      protectToggle.SetBounds(Px(738), Px(545), Px(44), Px(30));
      protectToggle.CheckedChanged += OnProtectToggled;
      Controls.Add(protectToggle);

      cleanBtn = Btn("开始除尘…", "fan", 640, 604, 142, BtnHeight, OnStartClean, Card);

      tip.SetToolTip(modeSeg, "选择自动曲线、全速狂暴或手动定速");
      tip.SetToolTip(respSeg, "调整自动风扇跟踪温度变化的响应速度（保存至当前预设）");
      tip.SetToolTip(rpmSlider, "拖动设定目标转速，松手后单次生效；按 Esc 取消");
      tip.SetToolTip(protectToggle, "手动低转速下 CPU 逼近温度上限时，自动切回自动降温模式");
      tip.SetToolTip(cleanBtn, "反转风扇排出散热鳍片积灰，执行前将二次确认");
      SyncVisibility();
    }

    int Px(int v) => (int)Math.Round(v * dpi);

    StudioButton Btn(string text, string glyph, int x, int y, int w, int h, Action click, Color bg) {
      var b = new StudioButton(dpi, text, glyph, click) { BackColor = bg };
      b.SetBounds(Px(x), Px(y), Px(w), Px(h));
      Controls.Add(b);
      return b;
    }

    int GuessRpm(ControlSnapshot s) {
      int cur = s?.Reading?.FanRpm != null ? (int)Math.Round(s.Reading.FanRpm.Value / 100.0) * 100 : 2800;
      int maxRpm = actions?.Capabilities?.MaxFanRpm ?? 5800;
      return Math.Max(1600, Math.Min(maxRpm, cur > 0 ? cur : 2800));
    }

    internal void Bind(IControlActions ctrl) {
      actions = ctrl;
      if (actions?.Capabilities != null) {
        int maxRpm = Math.Max(2000, actions.Capabilities.MaxFanRpm);
        rpmSlider.SetRange(0, maxRpm);
        for (int i = 0; i < quickRpmBtns.Length; i++)
          quickRpmBtns[i].Enabled = quickRpmValues[i] <= maxRpm;
        cleanBtn.Visible = actions.Capabilities.HasFanClean;
      }
      Invalidate();
    }

    internal void UpdateState(ControlSnapshot next, bool presetChangedHint = false) {
      if (next == null) return;
      bool presetChanged = presetChangedHint || (lastPresetKey != null && lastPresetKey != next.CurrentPreset);
      if (presetChanged) presetVersion++;
      lastPresetKey = next.CurrentPreset;

      bool prevWasManual = snap?.FanMode == FanControlMode.Manual;
      snap = next;

      // Preset switch, dust clean, or runtime override cancels active slider drag & uncommitted manual draft.
      if (presetChanged || next.FanCleaning || (prevWasManual && next.FanMode != FanControlMode.Manual)) {
        if (rpmSlider.IsDragging) rpmSlider.CancelActiveGesture();
        manualEditing = false;
      }

      if (!manualEditing) viewMode = next.FanMode;
      bool cleaning = next.FanCleaning;
      int maxRpm = actions?.Capabilities?.MaxFanRpm ?? 5800;
      syncing = true;
      try {
        presetPicker.UpdateState(next.CurrentPreset, next.CurrentPresetName, next.PresetNames, !cleaning && !rpmSlider.IsDragging);
        string pickerTip = cleaning
          ? "正在执行风扇反转除尘，暂不可切换预设"
          : $"当前预设：{next.CurrentPresetName ?? "—"}（点击直接切换其他预设）";
        if (tip.GetToolTip(presetPicker) != pickerTip) tip.SetToolTip(presetPicker, pickerTip);

        modeSeg.SetIndexSilent((int)viewMode);
        modeSeg.Enabled = !cleaning;

        if (!string.IsNullOrEmpty(next.ActiveCurveName)) {
          tableSeg.ClearSelectionSilent($"当前使用曲线库「{next.ActiveCurveName}」，未选择原版曲线");
        } else {
          int tIdx = next.FanTable == "silent" ? 0 : next.FanTable == "custom" ? 2 : 1;
          tableSeg.SetIndexSilent(tIdx);
        }
        tableSeg.Enabled = !cleaning;

        int rIdx = Array.IndexOf(respKeys, next.FanResponse ?? "high");
        respSeg.SetIndexSilent(rIdx >= 0 ? rIdx : 1);
        respSeg.Enabled = !cleaning;

        quickCurveBtn.Enabled = !cleaning && next.IsCustomPreset;
        libraryBtn.Enabled = !cleaning;
        backAutoBtn.Enabled = !cleaning;
        rpmSlider.Enabled = !cleaning;
        for (int i = 0; i < quickRpmBtns.Length; i++)
          quickRpmBtns[i].Enabled = !cleaning && quickRpmValues[i] <= maxRpm;

        if (!rpmSlider.IsDragging && !manualEditing) {
          draftRpm = next.FanMode == FanControlMode.Manual ? next.ManualRpm : GuessRpm(next);
          rpmSlider.SetValueSilent(draftRpm);
        }

        protectToggle.SetCheckedSilent(next.AutoFanProtect);
        protectToggle.Enabled = !cleaning;
        cleanBtn.Visible = actions?.Capabilities?.HasFanClean == true;
        cleanBtn.Enabled = !cleaning;
        cleanBtn.Text = cleaning ? "除尘进行中…" : "开始除尘…";
      } finally {
        syncing = false;
      }
      SyncVisibility();
      Invalidate();
    }

    internal void RefreshTheme() {
      BackColor = Page;
      presetPicker.BackColor = Page; presetPicker.Invalidate();
      modeSeg.BackColor = Card; modeSeg.Invalidate();
      tableSeg.BackColor = Card; tableSeg.Invalidate();
      respSeg.BackColor = Card; respSeg.Invalidate();
      rpmSlider.BackColor = Card; rpmSlider.Invalidate();
      quickCurveBtn.BackColor = Card; quickCurveBtn.Invalidate();
      libraryBtn.BackColor = Card; libraryBtn.Invalidate();
      backAutoBtn.BackColor = Card; backAutoBtn.Invalidate();
      protectToggle.BackColor = Card; protectToggle.Invalidate();
      cleanBtn.BackColor = Card; cleanBtn.Invalidate();
      foreach (var b in quickRpmBtns) { b.BackColor = Card; b.Invalidate(); }
      Invalidate();
    }

    void SyncVisibility() {
      bool isAuto = viewMode == FanControlMode.Auto;
      bool isManual = viewMode == FanControlMode.Manual;
      bool isMax = viewMode == FanControlMode.Max;
      tableSeg.Visible = quickCurveBtn.Visible = libraryBtn.Visible = respSeg.Visible = isAuto;
      rpmSlider.Visible = isManual;
      foreach (var b in quickRpmBtns) b.Visible = isManual;
      backAutoBtn.Visible = isMax;
    }

    void OnModeSelected(int index) {
      if (syncing || actions == null) return;
      var target = (FanControlMode)index;
      if (target == FanControlMode.Auto) {
        manualEditing = false;
        viewMode = FanControlMode.Auto;
        ApplyResult(actions.SetFanAuto(), "已切换至自动曲线调速");
      } else if (target == FanControlMode.Max) {
        manualEditing = false;
        viewMode = FanControlMode.Max;
        ApplyResult(actions.SetFanMax(), "已开启狂暴全速散热");
      } else {
        manualEditing = snap?.FanMode != FanControlMode.Manual;
        viewMode = FanControlMode.Manual;
        draftRpm = snap?.FanMode == FanControlMode.Manual ? snap.ManualRpm : GuessRpm(snap);
        syncing = true;
        try { rpmSlider.SetValueSilent(draftRpm); } finally { syncing = false; }
        if (manualEditing) NotifyToast?.Invoke("请拖动滑块或点选转速档位提交（提交前保持原模式）", false, true, 3500);
        SyncVisibility();
        Invalidate();
      }
    }

    void OnTableSelected(int index) {
      if (syncing || actions == null) return;
      string table = index == 0 ? "silent" : index == 2 ? "custom" : "cool";
      string label = index == 0 ? "静音曲线" : index == 2 ? "自定义曲线" : "降温曲线";
      ApplyResult(actions.SetFanTable(table), "已切换至" + label);
    }

    void OnResponseSelected(int index) {
      if (syncing || actions == null || index < 0 || index >= respKeys.Length) return;
      string[] names = { "实时", "高", "中", "低" };
      ApplyResult(actions.SetFanResponse(respKeys[index]), $"风扇响应速度已设为「{names[index]}」");
    }

    void OnProtectToggled(object sender, EventArgs e) {
      if (syncing || actions == null) return;
      bool nextVal = protectToggle.Checked;
      if (!nextVal) {
        if (StudioDialog.Show(FindForm(),
            "关闭高温自动保护后，手动低转速下 CPU 接近温度上限时将不再自动切回降温曲线。\n\n确定要关闭吗？",
            "关闭高温自动保护", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
          syncing = true;
          try { protectToggle.SetCheckedSilent(true); } finally { syncing = false; }
          return;
        }
      }
      ApplyResult(actions.SetAutoFanProtect(nextVal), nextVal ? "高温自动保护已开启" : "高温自动保护已关闭");
    }

    void OnStartClean() {
      if (actions == null) return;
      ApplyResult(actions.StartFanClean(FindForm()), "风扇反转除尘已完成");
    }

    void ApplyResult(CommandResult res, string okText) {
      if (res == null) return;
      string msg = res.Ok ? (res.Message ?? okText) : (res.Message ?? "操作失败");
      NotifyToast?.Invoke(msg, !res.Ok, false, res.Ok ? 3500 : 8000);
      if (!res.Ok && snap != null) UpdateState(snap, false);
      else { SyncVisibility(); Invalidate(); }
    }

    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      float lx = e.X / dpi, ly = e.Y / dpi;
      int nextZone = 0;
      string wanted = "";
      if (!protectInfoRect.IsEmpty && protectInfoRect.Contains(lx, ly)) {
        nextZone = 1;
        wanted = "手动低转速下 CPU 接近温度上限时，自动接管并切回「自动 + 降温曲线」（关闭需二次确认）。";
      } else if (!cleanInfoRect.IsEmpty && cleanInfoRect.Contains(lx, ly)) {
        nextZone = 2;
        wanted = "反转风扇排出散热鳍片积灰，执行期间将暂停调速与预设切换，可随时点击停止。";
      }
      if (nextZone != hoverInfoZone) {
        hoverInfoZone = nextZone;
        if (lastTipText != wanted) { lastTipText = wanted; tip.SetToolTip(this, wanted); }
        Invalidate();
      }
    }

    protected override void OnMouseLeave(EventArgs e) {
      base.OnMouseLeave(e);
      if (hoverInfoZone != 0) {
        hoverInfoZone = 0;
        if (!string.IsNullOrEmpty(lastTipText)) { lastTipText = ""; tip.SetToolTip(this, ""); }
        Invalidate();
      }
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      Begin(g, dpi);
      g.TranslateTransform(-188, 0);
      PaintMicaCanvas(g, 1032, 674);
      g.TranslateTransform(188, 0);

      Label(g, "风扇与散热", 16, 14, 260, 42, FontTitle, Ink, true);
      Label(g, "管理自动曲线、响应速度、手动固定转速与散热维护，更改同步至托盘菜单。", 17, 58, 600, 24, FontBody, Muted);

      // Card 1: Fan Mode (16, 96, 786, 152)
      FluentCard(g, 16, 96, SubPageCardW, 152, CardRadius);
      Icon(g, "fan", Muted, 36, 118, 16);
      Label(g, "当前转速", 58, 112, 120, 28, FontBody, Muted);
      string rpmText = snap?.Reading?.FanRpm != null ? snap.Reading.FanRpm.Value.ToString("0") : "—";
      Metric(g, rpmText, "RPM", 36, 186, FontMetric, 14, Ink);
      string liveTag = snap == null ? "—" : snap.FanModeLabel();
      bool warnTag = snap?.FanMode == FanControlMode.Max || snap?.FanCleaning == true;
      Badge(g, liveTag, 36, 204, warnTag ? Warn : (Color?)null, warnTag ? Warn : (Color?)null, 240);

      Label(g, "风扇控制模式", 356, 112, 200, 24, FontCaption, Soft, false);
      string modeDesc = snap?.FanCleaning == true
        ? "反转除尘进行中，结束后自动恢复原风扇模式。"
        : viewMode == FanControlMode.Auto
          ? "按 CPU / GPU 温度动态匹配风扇曲线。"
          : viewMode == FanControlMode.Max
            ? "强制全速运转，适合高负载下快速排热。"
            : "拖动滑块或点选转速档位，松手即写入硬件。";
      Label(g, modeDesc, 356, 186, 426, 26, FontCaption, Muted);

      // Card 2: Context Card (16, 264, 786, 206)
      FluentCard(g, 16, 264, SubPageCardW, 206, CardRadius);
      if (viewMode == FanControlMode.Auto) {
        Label(g, "自动调速曲线", 36, 280, 180, 28, FontCardTitle, Ink, true);
        Label(g, "响应速度", 482, 280, 64, 28, FontCaption, Soft, false, StringAlignment.Far);

        string curveNote = !string.IsNullOrEmpty(snap?.ActiveCurveName)
          ? "当前由曲线库接管；点选「静音 / 降温 / 自定义」将解除绑定"
          : "点选原版曲线或从右侧曲线库绑定精细温度曲线";
        Label(g, curveNote, 36, 368, 746, 22, FontCaption, Soft);
        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 402, 782, 402);
        Label(g, "当前生效", 36, 418, 80, 30, FontCaption, Soft);
        Label(g, snap?.CurveDisplayName() ?? "—", 118, 418, 340, 30, FontBody, Ink, true);
        Label(g, snap?.IsCustomPreset == true ? "仅影响当前自定义预设" : "内置预设不支持绑定曲线库",
          456, 418, 326, 30, FontCaption, Soft, false, StringAlignment.Far);
      } else if (viewMode == FanControlMode.Manual) {
        Label(g, "手动目标转速", 36, 280, 200, 28, FontCardTitle, Ink, true);
        string statusPill = manualEditing
          ? $"草稿 {draftRpm} RPM · 未提交"
          : (snap?.FanMode == FanControlMode.Manual ? $"已生效 · {snap.ManualRpm} RPM" : "等待设定");
        float sw = BadgeWidth(g, statusPill, 240);
        Badge(g, statusPill, 782 - sw, 283, manualEditing ? Warn : (Color?)null, manualEditing ? Warn : (Color?)null, 240);
        Label(g, "步进 100 RPM · 松手下发 · 按 Esc 取消拖动", 36, 424, 746, 24, FontCaption, Soft);
      } else {
        Label(g, "狂暴全速模式运行中", 36, 280, 300, 28, FontCardTitle, Ink, true);
        Label(g, "硬件全速散热中，原有温度曲线已保留，切回「自动」立即恢复。", 36, 326, 580, 36, FontBody, Muted);
        using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 402, 782, 402);
        Label(g, "保留曲线", 36, 418, 80, 30, FontCaption, Soft);
        Label(g, snap?.CurveDisplayName() ?? "—", 118, 418, 420, 30, FontBody, Ink, true);
      }

      // Card 3: Safety & Maintenance (16, 486, 786, 172) — unified SettingsRow + hover info icons
      FluentCard(g, 16, 486, SubPageCardW, 172, CardRadius);
      Label(g, "散热安全与维护", 36, 502, 220, 28, FontCardTitle, Ink, true);

      bool prot = snap?.AutoFanProtect != false;
      float protEnd = SettingsRow(g, 36, 532, 746, "高温自动保护", "CPU 逼近温度上限时自动切回降温曲线", 64, true, 56);
      float protInfoX = protEnd;
      if (!prot) {
        float bw = Badge(g, "已关闭", protEnd + 2, 539, Warn, Warn);
        protInfoX = protEnd + bw + 8;
      }
      protectInfoRect = new RectangleF(protInfoX - 3, 539, 20, 20);
      InfoGlyph(g, protInfoX, 543, hoverInfoZone == 1);

      if (actions?.Capabilities?.HasFanClean == true) {
        int cleanSec = Math.Max(5, (actions.Capabilities.FanCleanDurationMs + 500) / 1000);
        string cleanTitle = actions.Capabilities.FanCleanLegacy ? "风扇除尘（兼容模式）" : "风扇反转除尘";
        float cleanEnd = SettingsRow(g, 36, 592, 746, cleanTitle, $"反转排出散热鳍片积灰（约 {cleanSec} 秒）", 160, false, 56);
        cleanInfoRect = new RectangleF(cleanEnd - 3, 599, 20, 20);
        InfoGlyph(g, cleanEnd, 603, hoverInfoZone == 2);
      } else {
        cleanInfoRect = RectangleF.Empty;
        SettingsRow(g, 36, 592, 746, "风扇反转除尘", "当前机型 BIOS 未提供反转除尘能力", 0, false, 56);
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) tip.Dispose();
      base.Dispose(disposing);
    }
  }
}
