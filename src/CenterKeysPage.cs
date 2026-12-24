using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterKeysPage : Panel {
    readonly float dpi;
    readonly StudioSegmented actionSeg;
    readonly string[] actionKeys = {
      OmenKeyActions.Default,
      OmenKeyActions.Preset,
      OmenKeyActions.Overlay,
      OmenKeyActions.App,
      OmenKeyActions.Shortcut,
      OmenKeyActions.None
    };
    readonly string[] actionLabels = {
      "系统默认", "切换预设", "开关浮窗", "启动应用", "组合键", "禁用"
    };

    readonly List<StudioButton> candidateBtns = new List<StudioButton>();
    readonly List<string> candidateKeys = new List<string>();
    readonly StudioButton pickDesktopBtn, pickUwpBtn, clearAppBtn;
    readonly StudioButton recordShortcutBtn, clearShortcutBtn;
    readonly StudioToggle hotkeysToggle;
    readonly StudioButton editHotkeysBtn;
    readonly StudioToolTip tip = new StudioToolTip(320, 120);

    IControlActions actions;
    ControlSnapshot snap;
    string viewingAction; // Allows inspecting/configuring App or Shortcut before committing an empty target
    string lastActiveAction;
    int card1H = 232, yCard2 = 344;
    bool syncing;

    internal Action OpenHotkeys;
    internal Action<string, bool, bool, int> NotifyToast;

    internal CenterKeysPage(float scale) {
      dpi = scale;
      DoubleBuffered = true;
      BackColor = Page;

      // Card 1 (x=16, y=96, w=786, dynamic h): OMEN Key action selector segmented control
      actionSeg = new StudioSegmented(dpi, actionLabels) { BackColor = Card };
      actionSeg.SetBounds(Px(36), Px(152), Px(746), Px(34));
      actionSeg.SelectionChanged += idx => {
        if (syncing || idx < 0 || idx >= actionKeys.Length) return;
        OnSelectAction(actionKeys[idx], actionLabels[idx]);
      };
      tip.SetToolTip(actionSeg, "选择暗影精灵物理 OMEN 键按下后的触发行为");
      Controls.Add(actionSeg);

      // Context controls for App action
      pickDesktopBtn = Btn("选择桌面应用…", "external", 36, 278, 152, BtnHeight, () => actions?.SelectOmenApp(false), Card);
      pickDesktopBtn.Primary = true;
      pickUwpBtn = Btn("开始菜单 / UWP 应用…", null, 198, 278, 184, BtnHeight, () => actions?.SelectOmenApp(true), Card);
      clearAppBtn = Btn("清除应用", null, 392, 278, 102, BtnHeight, () => {
        if (actions == null) return;
        ApplyResult(actions.ClearOmenApp(), "已清除启动应用");
      }, Card);

      // Context controls for Shortcut action
      recordShortcutBtn = Btn("录制组合键…", "keys", 36, 278, 146, BtnHeight, () => actions?.SelectOmenShortcut(), Card);
      recordShortcutBtn.Primary = true;
      clearShortcutBtn = Btn("清除组合键", null, 192, 278, 112, BtnHeight, () => {
        if (actions == null) return;
        ApplyResult(actions.ClearOmenShortcut(), "已清除组合键");
      }, Card);

      // Card 2 (dynamic yCard2, h=236): Global Hotkeys summary + inline toggle + launcher
      hotkeysToggle = new StudioToggle(dpi) { Text = "启用", BackColor = Card };
      hotkeysToggle.CheckedChanged += OnHotkeysToggled;
      tip.SetToolTip(hotkeysToggle, "直接启用或关闭系统级全局快捷键");
      Controls.Add(hotkeysToggle);

      editHotkeysBtn = Btn("编辑全局快捷键…", "keys", 604, 360, 178, BtnHeight, () => OpenHotkeys?.Invoke(), Card);
      editHotkeysBtn.Primary = true;
      tip.SetToolTip(editHotkeysBtn, "打开全局快捷键配置窗口（支持系统级热键录制与冲突检测）");

      SyncActionContext();
    }

    int Px(int v) => (int)Math.Round(v * dpi);

    StudioButton Btn(string text, string glyph, int x, int y, int w, int h, Action click, Color bg) {
      var b = new StudioButton(dpi, text, glyph, click) { BackColor = bg };
      b.SetBounds(Px(x), Px(y), Px(w), Px(h));
      Controls.Add(b);
      return b;
    }

    internal void Bind(IControlActions ctrl) {
      actions = ctrl;
    }

    internal void UpdateState(ControlSnapshot next) {
      if (next == null) return;
      snap = next;
      string liveAct = next.OmenKeyAction ?? OmenKeyActions.Default;
      if (lastActiveAction != liveAct) {
        // Real OMEN key action changed externally or after completing picker -> sync viewingAction to liveAct.
        lastActiveAction = liveAct;
        viewingAction = liveAct;
      } else if (string.IsNullOrEmpty(viewingAction)) {
        viewingAction = liveAct;
      }

      string shownAct = viewingAction ?? liveAct;
      int segIdx = Array.IndexOf(actionKeys, shownAct);
      syncing = true;
      try {
        actionSeg.SetIndexSilent(segIdx >= 0 ? segIdx : 0);
        hotkeysToggle.SetCheckedSilent(next.HotkeysEnabled);
      } finally {
        syncing = false;
      }
      RebuildCandidateButtons(next);
      clearAppBtn.Enabled = next.OmenKeyHasApp;
      clearShortcutBtn.Enabled = next.OmenKeyHasShortcut;
      SyncActionContext();
      Invalidate();
    }

    void OnHotkeysToggled(object sender, EventArgs e) {
      if (syncing || actions == null) return;
      bool wantOn = hotkeysToggle.Checked;
      if (wantOn && (snap?.HotkeysConfiguredCount ?? 0) == 0) {
        syncing = true;
        try { hotkeysToggle.SetCheckedSilent(false); } finally { syncing = false; }
        NotifyToast?.Invoke("尚未绑定任何快捷键，请先在编辑窗口中设置组合键", false, true, 3500);
        OpenHotkeys?.Invoke();
        return;
      }
      var res = actions.SetHotkeysEnabled(wantOn);
      if (res == null || !res.Ok) {
        syncing = true;
        try { hotkeysToggle.SetCheckedSilent(snap?.HotkeysEnabled == true); } finally { syncing = false; }
      }
      ApplyResult(res, wantOn ? "全局快捷键已启用" : "全局快捷键已关闭");
    }

    void RebuildCandidateButtons(ControlSnapshot next) {
      var avail = next.OmenKeyAvailablePresets ?? new PresetOption[0];
      var selected = new HashSet<string>(next.OmenKeyCandidates ?? new string[0]);

      int count = Math.Min(8, avail.Length);
      bool sameStructure = count == candidateKeys.Count;
      if (sameStructure) {
        for (int i = 0; i < count; i++) {
          if (avail[i].Key != candidateKeys[i]) { sameStructure = false; break; }
        }
      }

      if (!sameStructure) {
        foreach (var b in candidateBtns) { Controls.Remove(b); b.Dispose(); }
        candidateBtns.Clear();
        candidateKeys.Clear();

        // Adaptive grid within 746px content width (36..782): 1..5 in 1 row; 6 -> 3+3; 7..8 -> 4+3 / 4+4.
        int cols = count <= 5 ? Math.Max(1, count) : (count == 6 ? 3 : 4);
        int gapX = 9;
        int totalW = 746;
        int colW = Math.Min(178, (totalW - (cols - 1) * gapX) / cols);
        int rowH = BtnHeight;
        int gapY = 8;
        int startY = 248;
        for (int i = 0; i < count; i++) {
          var opt = avail[i];
          string key = opt.Key;
          int col = i % cols;
          int row = i / cols;
          var b = Btn(opt.Name, null, 36 + col * (colW + gapX), startY + row * (rowH + gapY), colW, rowH,
            () => ToggleCandidate(key), Card);
          b.CheckChip = true;
          candidateBtns.Add(b);
          candidateKeys.Add(key);
        }
      }

      bool onlyOneSelected = selected.Count <= 1;
      for (int i = 0; i < candidateBtns.Count && i < count; i++) {
        var opt = avail[i];
        bool isOn = selected.Contains(opt.Key);
        bool locked = isOn && onlyOneSelected;
        var b = candidateBtns[i];
        string wantTip = locked
          ? opt.Name + "（至少保留 1 项参与循环切换）"
          : opt.Name + (isOn ? "（已参与循环切换，点击取消）" : "（未参与，点击加入）");
        bool dirty = b.Text != opt.Name || b.Active != isOn || b.Enabled == locked;
        if (dirty) {
          b.Text = opt.Name;
          b.Active = isOn;
          b.Enabled = !locked;
          b.AccessibleName = locked ? opt.Name + "（至少保留 1 项）" : opt.Name;
          b.Invalidate();
        }
        if (tip.GetToolTip(b) != wantTip) tip.SetToolTip(b, wantTip);
      }
    }

    void SyncActionContext() {
      string act = viewingAction ?? snap?.OmenKeyAction ?? OmenKeyActions.Default;
      bool isPreset = act == OmenKeyActions.Preset;
      bool isApp = act == OmenKeyActions.App;
      bool isShortcut = act == OmenKeyActions.Shortcut;
      foreach (var b in candidateBtns) b.Visible = isPreset;
      pickDesktopBtn.Visible = pickUwpBtn.Visible = clearAppBtn.Visible = isApp;
      recordShortcutBtn.Visible = clearShortcutBtn.Visible = isShortcut;

      // Dynamic Card 1 height = last element bottom + 20px (zero wasted empty band)
      if (isPreset) {
        int rows = candidateBtns.Count > 5 ? 2 : 1;
        int hintY = 248 + rows * BtnHeight + (rows - 1) * 8 + 12;
        card1H = (hintY + 22 + 18) - 96;
      } else if (isApp || isShortcut) {
        card1H = (322 + 22 + 18) - 96;
      } else {
        card1H = (252 + 26 + 20) - 96;
      }
      yCard2 = 96 + card1H + 16;
      hotkeysToggle.SetBounds(Px(502), Px(yCard2 + 16), Px(92), Px(BtnHeight));
      editHotkeysBtn.SetBounds(Px(604), Px(yCard2 + 16), Px(178), Px(BtnHeight));
    }

    void OnSelectAction(string action, string label) {
      if (actions == null) return;
      if (action == OmenKeyActions.App && snap?.OmenKeyHasApp != true) {
        viewingAction = OmenKeyActions.App;
        NotifyToast?.Invoke("尚未绑定启动目标，请在下方选择桌面程序或开始菜单 (UWP) 应用", false, true, 3500);
        SyncActionContext();
        Invalidate();
        return;
      }
      if (action == OmenKeyActions.Shortcut && snap?.OmenKeyHasShortcut != true) {
        viewingAction = OmenKeyActions.Shortcut;
        NotifyToast?.Invoke("尚未设置组合键，请点击下方「录制组合键…」完成绑定", false, true, 3500);
        SyncActionContext();
        Invalidate();
        return;
      }
      viewingAction = action;
      ApplyResult(actions.SetOmenKeyAction(action), $"OMEN 键动作已设为「{label}」");
      SyncActionContext();
    }

    void ToggleCandidate(string presetKey) {
      if (actions == null || snap == null) return;
      bool currentlyOn = snap.OmenKeyCandidates != null && snap.OmenKeyCandidates.Contains(presetKey);
      ApplyResult(actions.SetOmenKeyCandidate(presetKey, !currentlyOn),
        !currentlyOn ? "已加入 OMEN 键切换候选列表" : "已移出 OMEN 键切换候选列表");
    }

    void ApplyResult(CommandResult res, string okText) {
      if (res == null) return;
      string msg = res.Ok ? (res.Message ?? okText) : (res.Message ?? "操作失败");
      NotifyToast?.Invoke(msg, !res.Ok, false, res.Ok ? 3500 : 8000);
      Invalidate();
    }

    internal void RefreshTheme() {
      BackColor = Page;
      actionSeg.BackColor = Card; actionSeg.Invalidate();
      foreach (var b in candidateBtns) { b.BackColor = Card; b.Invalidate(); }
      pickDesktopBtn.BackColor = Card; pickDesktopBtn.Invalidate();
      pickUwpBtn.BackColor = Card; pickUwpBtn.Invalidate();
      clearAppBtn.BackColor = Card; clearAppBtn.Invalidate();
      recordShortcutBtn.BackColor = Card; recordShortcutBtn.Invalidate();
      clearShortcutBtn.BackColor = Card; clearShortcutBtn.Invalidate();
      hotkeysToggle.BackColor = Card; hotkeysToggle.Invalidate();
      editHotkeysBtn.BackColor = Card; editHotkeysBtn.Invalidate();
      Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      Begin(g, dpi);
      g.TranslateTransform(-188, 0);
      PaintMicaCanvas(g, 1032, 674);
      g.TranslateTransform(188, 0);

      Label(g, "键位设置", 16, 14, 220, 42, FontTitle, Ink, true);
      Label(g, "自定义暗影精灵物理 OMEN 键触发动作，并统一管理全局系统快捷键。", 17, 58, 620, 24, FontBody, Muted);

      // Card 1: OMEN Physical Key (16, 96, 786, dynamic card1H)
      FluentCard(g, 16, 96, SubPageCardW, card1H, CardRadius);
      Icon(g, "fast", Muted, 36, 118, 16);
      Label(g, "OMEN 物理键动作", 58, 112, 200, 28, FontCardTitle, Ink, true);

      string liveAct = snap?.OmenKeyAction ?? OmenKeyActions.Default;
      string act = viewingAction ?? liveAct;
      int liveIdx = Array.IndexOf(actionKeys, liveAct);
      string liveName = liveIdx >= 0 ? actionLabels[liveIdx] : "系统默认";
      bool pendingSetup = act != liveAct;
      string actBadge = pendingSetup ? $"已生效 · {liveName}（待绑定目标）" : "当前 · " + liveName;
      float abw = BadgeWidth(g, actBadge, 280);
      Badge(g, actBadge, 782 - abw, 115,
        pendingSetup ? Warn : (Color?)null,
        pendingSetup ? Warn : (Color?)null, 280);

      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 202, 782, 202);

      if (act == OmenKeyActions.Preset) {
        int selCount = snap?.OmenKeyCandidates?.Length ?? 0;
        Label(g, $"循环切换候选预设（已选 {selCount} 项，至少保留 1 项）", 36, 214, 520, 24, FontBody, Ink, false);
        int rows = candidateBtns.Count > 5 ? 2 : 1;
        int hintY = 248 + rows * BtnHeight + (rows - 1) * 8 + 12;
        Label(g, "按下物理 OMEN 键依次切换勾选预设，与托盘菜单实时同步。", 36, hintY, 746, 22, FontCaption, Soft);
      } else if (act == OmenKeyActions.App) {
        Label(g, "启动目标应用程序", 36, 214, 200, 24, FontBody, Ink, false);
        Label(g, "当前应用", 36, 244, 72, 24, FontCaption, Soft);
        Label(g, string.IsNullOrWhiteSpace(snap?.OmenKeyAppName) ? "未选择应用" : snap.OmenKeyAppName,
          112, 244, 660, 24, FontBody, snap?.OmenKeyHasApp == true ? Ink : Muted, snap?.OmenKeyHasApp == true);
        Label(g, "支持常规 .exe 程序或开始菜单 / 微软商店 (UWP) 应用。", 36, 322, 746, 22, FontCaption, Soft);
      } else if (act == OmenKeyActions.Shortcut) {
        Label(g, "模拟发送组合键", 36, 214, 200, 24, FontBody, Ink, false);
        Label(g, "当前组合键", 36, 244, 82, 24, FontCaption, Soft);
        string sc = string.IsNullOrWhiteSpace(snap?.OmenKeyShortcutText) ? "未设置组合键" : snap.OmenKeyShortcutText;
        Label(g, sc, 122, 244, 640, 24, FontBody, snap?.OmenKeyHasShortcut == true ? Ink : Muted, snap?.OmenKeyHasShortcut == true, StringAlignment.Near, "Segoe UI");
        Label(g, "点击「录制组合键…」后按下目标按键组合（支持 Ctrl / Shift / Alt / Win）。", 36, 322, 746, 22, FontCaption, Soft);
      } else if (act == OmenKeyActions.Overlay) {
        Label(g, "快速开关桌面悬浮窗", 36, 218, 240, 24, FontBody, Ink, false);
        Label(g, "按下物理 OMEN 键即时显示或隐藏桌面监控浮窗。", 36, 250, 740, 26, FontCaption, Muted);
      } else if (act == OmenKeyActions.None) {
        Label(g, "已禁用 OMEN 物理键", 36, 218, 240, 24, FontBody, Ink, false);
        Label(g, "按下 OMEN 键不触发任何操作，防止游戏或打字误触。", 36, 250, 740, 26, FontCaption, Muted);
      } else {
        Label(g, "惠普系统默认行为", 36, 218, 240, 24, FontBody, Ink, false);
        Label(g, "保持惠普出厂默认行为；如未安装 OGH，推荐改为「切换预设」或「开关浮窗」。", 36, 250, 740, 26, FontCaption, Muted);
      }

      // Card 2: Global Hotkeys Summary (16, yCard2, 786, 236)
      FluentCard(g, 16, yCard2, SubPageCardW, 236, CardRadius);
      Icon(g, "keys", Muted, 36, yCard2 + 22, 16);
      Label(g, "全局快捷键", 58, yCard2 + 16, 112, 28, FontCardTitle, Ink, true);
      bool hkOn = snap?.HotkeysEnabled == true;
      bool hkActive = snap?.HotkeysActive == true;
      bool hkHasError = hkOn && !hkActive && !string.IsNullOrEmpty(snap?.HotkeysError);
      int hkCnt = snap?.HotkeysConfiguredCount ?? 0;
      bool hkZeroUnbound = hkOn && !hkHasError && hkCnt == 0;
      if (hkOn) {
        string hkBadge = hkHasError ? (snap.HotkeysError.Contains("已被占用") ? "注册冲突" : "启用失败")
          : hkZeroUnbound ? "尚未配置"
          : (hkActive ? $"已启用 · {hkCnt} 项" : $"已配置 · {hkCnt} 项");
        Color? hkTint = hkHasError ? Danger : hkZeroUnbound ? Warn : (Color?)null;
        Color? hkInk = hkHasError ? Danger : hkZeroUnbound ? Warn : (Color?)null;
        Badge(g, hkBadge, 166, yCard2 + 19, hkTint, hkInk, 156);
        if (hkHasError) {
          Label(g, snap.HotkeysError, 328, yCard2 + 18, 180, 26, FontCaption, Danger);
        }
      }

      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, yCard2 + 60, 782, yCard2 + 60);

      var list = snap?.HotkeySummary ?? new HotkeySummaryItem[0];
      if (list.Length > 0) {
        bool visuallyOn = hkOn && !hkHasError && !hkZeroUnbound;
        int colW = 360;
        int startY = yCard2 + 76;
        for (int i = 0; i < list.Length && i < 8; i++) {
          int col = i / 4;
          int row = i % 4;
          int x = 36 + col * (colW + 26);
          int y = startY + row * 35;
          var item = list[i];
          Label(g, item.Label ?? "—", x, y, 164, 26, FontBody, visuallyOn ? Ink : Muted);
          string bind = string.IsNullOrWhiteSpace(item.Binding) ? "未设置" : item.Binding;
          bool hasBind = bind != "未设置";
          if (!hasBind) {
            float bw = MeasureText(g, bind, FontCaption) + 16;
            Box(g, x + colW - bw, y + 1, bw, 24, ControlRadius, Page, Divider);
            Label(g, bind, x + colW - bw, y + 1, bw, 24, FontCaption, Soft, false, StringAlignment.Center);
          } else {
            DrawKeycaps(g, bind, x + colW, y + 1, visuallyOn);
          }
        }
      } else {
        Label(g, "点击右上角「编辑全局快捷键…」启用或自定义系统级快捷键。", 36, yCard2 + 102, 740, 28, FontBody, Muted);
      }
    }

    static void DrawKeycaps(Graphics g, string binding, float rightX, float y, bool active) {
      var parts = binding.Split('+');
      float[] widths = new float[parts.Length];
      float total = 0;
      for (int i = 0; i < parts.Length; i++) {
        widths[i] = Math.Max(26, MeasureText(g, parts[i], FontCaption, false, "Segoe UI") + 14);
        total += widths[i] + (i > 0 ? 12 : 0);
      }
      float cx = rightX - total;
      Color capFill = active ? ControlFill : SurfaceAlt;
      Color capInk = active ? Ink : Soft;
      for (int i = 0; i < parts.Length; i++) {
        if (i > 0) {
          Label(g, "+", cx, y, 12, 24, FontCaption, Soft, false, StringAlignment.Center, "Segoe UI");
          cx += 12;
        }
        Box(g, cx, y, widths[i], 24, ControlRadius, capFill);
        if (active) ControlEdge(g, cx, y, widths[i], 24, ControlRadius);
        else Box(g, cx, y, widths[i], 24, ControlRadius, Color.Transparent, Divider);
        Label(g, parts[i], cx, y, widths[i], 24, FontCaption, capInk, false, StringAlignment.Center, "Segoe UI");
        cx += widths[i];
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) tip.Dispose();
      base.Dispose(disposing);
    }
  }
}
