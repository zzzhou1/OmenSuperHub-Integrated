using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterKeysPage : Panel {
    readonly float dpi;
    readonly StudioButton[] actionBtns = new StudioButton[6];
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
    readonly string[] actionTips = {
      "恢复惠普默认 OMEN 键行为（启动 OMEN Gaming Hub）",
      "按一次 OMEN 键在下方勾选的候选预设之间循环切换",
      "按一次 OMEN 键快速显示或隐藏桌面硬件悬浮窗",
      "按一次 OMEN 键启动指定的桌面程序或开始菜单 (UWP) 应用",
      "按一次 OMEN 键模拟发送一组自定义键盘快捷键",
      "禁用物理 OMEN 键，防止误触"
    };

    readonly List<StudioButton> candidateBtns = new List<StudioButton>();
    readonly List<string> candidateKeys = new List<string>();
    readonly StudioButton pickDesktopBtn, pickUwpBtn, clearAppBtn;
    readonly StudioButton recordShortcutBtn, clearShortcutBtn;
    readonly StudioToggle hotkeysToggle;
    readonly StudioButton editHotkeysBtn;
    readonly ToolTip tip = new ToolTip { InitialDelay = 320, ReshowDelay = 120 };

    IControlActions actions;
    ControlSnapshot snap;
    string viewingAction; // Allows inspecting/configuring App or Shortcut before committing an empty target
    string lastActiveAction;
    bool syncing;

    internal Action OpenHotkeys;
    internal Action<string, bool, bool, int> NotifyToast;

    internal CenterKeysPage(float scale) {
      dpi = scale;
      DoubleBuffered = true;
      BackColor = Page;

      // Card 1 (y=96, h=298): OMEN Key action selector row
      for (int i = 0; i < 6; i++) {
        string act = actionKeys[i];
        string lbl = actionLabels[i];
        var b = Btn(lbl, null, 36 + i * 128, 150, 120, 36, () => OnSelectAction(act, lbl), Card);
        tip.SetToolTip(b, actionTips[i]);
        actionBtns[i] = b;
      }

      // Context controls for App action
      pickDesktopBtn = Btn("选择桌面应用…", "external", 36, 286, 152, 34, () => actions?.SelectOmenApp(false), Card);
      pickDesktopBtn.Primary = true;
      pickUwpBtn = Btn("开始菜单 / UWP 应用…", null, 198, 286, 184, 34, () => actions?.SelectOmenApp(true), Card);
      clearAppBtn = Btn("清除应用", null, 392, 286, 102, 34, () => {
        if (actions == null) return;
        ApplyResult(actions.ClearOmenApp(), "已清除启动应用");
      }, Card);

      // Context controls for Shortcut action
      recordShortcutBtn = Btn("录制组合键…", "keys", 36, 286, 146, 34, () => actions?.SelectOmenShortcut(), Card);
      recordShortcutBtn.Primary = true;
      clearShortcutBtn = Btn("清除组合键", null, 192, 286, 112, 34, () => {
        if (actions == null) return;
        ApplyResult(actions.ClearOmenShortcut(), "已清除组合键");
      }, Card);

      // Card 2 (y=410, h=238): Global Hotkeys summary + inline toggle + launcher
      hotkeysToggle = new StudioToggle(dpi) { Text = "启用", BackColor = Card };
      hotkeysToggle.SetBounds(Px(524), Px(425), Px(92), Px(32));
      hotkeysToggle.CheckedChanged += OnHotkeysToggled;
      tip.SetToolTip(hotkeysToggle, "直接启用或关闭系统级全局快捷键");
      Controls.Add(hotkeysToggle);

      editHotkeysBtn = Btn("编辑全局快捷键…", "keys", 626, 424, 170, 34, () => OpenHotkeys?.Invoke(), Card);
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
      for (int i = 0; i < actionBtns.Length; i++) {
        bool wantActive = actionKeys[i] == shownAct;
        if (actionBtns[i].Active != wantActive) {
          actionBtns[i].Active = wantActive;
          actionBtns[i].Invalidate();
        }
      }
      RebuildCandidateButtons(next);
      clearAppBtn.Enabled = next.OmenKeyHasApp;
      clearShortcutBtn.Enabled = next.OmenKeyHasShortcut;
      syncing = true;
      try {
        hotkeysToggle.SetCheckedSilent(next.HotkeysEnabled);
      } finally {
        syncing = false;
      }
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

        // Adaptive grid: 1..5 items in one balanced row (matching Home); 6 -> 3+3; 7..8 -> 4+3 / 4+4.
        int cols = count <= 5 ? Math.Max(1, count) : (count == 6 ? 3 : 4);
        int gapX = 10;
        int totalW = 760;
        int colW = Math.Min(182, (totalW - (cols - 1) * gapX) / cols);
        int rowH = 36;
        int gapY = 10;
        int startY = count <= 5 ? 256 : 246;
        for (int i = 0; i < count; i++) {
          var opt = avail[i];
          string key = opt.Key;
          int col = i % cols;
          int row = i / cols;
          var b = Btn(opt.Name, "check", 36 + col * (colW + gapX), startY + row * (rowH + gapY), colW, rowH,
            () => ToggleCandidate(key), Card);
          candidateBtns.Add(b);
          candidateKeys.Add(key);
        }
      }

      for (int i = 0; i < candidateBtns.Count && i < count; i++) {
        var opt = avail[i];
        bool isOn = selected.Contains(opt.Key);
        var b = candidateBtns[i];
        string wantGlyph = isOn ? "check" : null;
        string wantTip = opt.Name + (isOn ? "（已参与循环切换，点击取消）" : "（未参与，点击加入）");
        bool dirty = b.Text != opt.Name || b.Active != isOn || b.Glyph != wantGlyph;
        if (dirty) {
          b.Text = opt.Name;
          b.Active = isOn;
          b.Glyph = wantGlyph;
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
    }

    void OnSelectAction(string action, string label) {
      if (actions == null) return;
      // When App or Shortcut has no target configured yet, expand the inline config section first
      // so the user can freely pick Desktop OR UWP app (or record a shortcut) without a modal trap.
      if (action == OmenKeyActions.App && snap?.OmenKeyHasApp != true) {
        viewingAction = OmenKeyActions.App;
        NotifyToast?.Invoke("尚未绑定启动目标，请在下方选择桌面程序或开始菜单 (UWP) 应用", false, true, 3500);
        for (int i = 0; i < actionBtns.Length; i++) { actionBtns[i].Active = actionKeys[i] == viewingAction; actionBtns[i].Invalidate(); }
        SyncActionContext();
        Invalidate();
        return;
      }
      if (action == OmenKeyActions.Shortcut && snap?.OmenKeyHasShortcut != true) {
        viewingAction = OmenKeyActions.Shortcut;
        NotifyToast?.Invoke("尚未设置组合键，请点击下方「录制组合键…」完成绑定", false, true, 3500);
        for (int i = 0; i < actionBtns.Length; i++) { actionBtns[i].Active = actionKeys[i] == viewingAction; actionBtns[i].Invalidate(); }
        SyncActionContext();
        Invalidate();
        return;
      }
      viewingAction = action;
      ApplyResult(actions.SetOmenKeyAction(action), $"OMEN 键动作已设为「{label}」");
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
      foreach (var b in actionBtns) { b.BackColor = Card; b.Invalidate(); }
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

      Label(g, "键位设置", 16, 16, 220, 42, 24, Ink, true);
      Label(g, "自定义暗影精灵物理 OMEN 键触发动作，并统一管理全局系统快捷键。", 17, 58, 620, 24, 13, Muted);

      // Card 1: OMEN Physical Key (y=96, h=298)
      FluentCard(g, 16, 96, 801, 298, 8);
      Icon(g, "fast", Mint, 36, 116, 18);
      Label(g, "OMEN 物理键动作", 60, 110, 200, 30, 15, Ink, true);

      string liveAct = snap?.OmenKeyAction ?? OmenKeyActions.Default;
      string act = viewingAction ?? liveAct;
      int liveIdx = Array.IndexOf(actionKeys, liveAct);
      string liveName = liveIdx >= 0 ? actionLabels[liveIdx] : "系统默认";
      bool pendingSetup = act != liveAct;
      string actBadge = pendingSetup ? $"已生效 · {liveName}（待绑定目标）" : "当前 · " + liveName;
      float abw = BadgeWidth(g, actBadge, 280);
      Badge(g, actBadge, 796 - abw, 114,
        pendingSetup ? Warn : (liveAct == OmenKeyActions.None ? Soft : Blue),
        pendingSetup ? Warn : (liveAct == OmenKeyActions.None ? Muted : AccentText), 280);

      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 202, 796, 202);

      if (act == OmenKeyActions.Preset) {
        int selCount = snap?.OmenKeyCandidates?.Length ?? 0;
        Label(g, $"参与循环切换的预设（已选 {selCount} 项，至少保留 1 项）", 36, 214, 520, 24, 13, Ink, true);
        int hintY = candidateBtns.Count <= 5 ? 314 : 352;
        Label(g, "按一次物理 OMEN 键将按顺序切换至下一个勾选预设，与托盘右键菜单实时同步。", 36, hintY, 756, 24, 12, Soft);
      } else if (act == OmenKeyActions.App) {
        Label(g, "启动目标应用程序", 36, 214, 200, 24, 13, Ink, true);
        Label(g, "当前应用", 36, 248, 76, 24, 12.5f, Soft);
        Label(g, string.IsNullOrWhiteSpace(snap?.OmenKeyAppName) ? "未选择应用" : snap.OmenKeyAppName,
          116, 248, 660, 24, 13.5f, snap?.OmenKeyHasApp == true ? Ink : Muted, true);
        Label(g, "支持常规 .exe 桌面程序或 Windows 开始菜单 / 微软商店 (UWP) 应用。", 36, 346, 756, 24, 12, Soft);
      } else if (act == OmenKeyActions.Shortcut) {
        Label(g, "模拟发送组合键", 36, 214, 200, 24, 13, Ink, true);
        Label(g, "当前组合键", 36, 248, 86, 24, 12.5f, Soft);
        string sc = string.IsNullOrWhiteSpace(snap?.OmenKeyShortcutText) ? "未设置组合键" : snap.OmenKeyShortcutText;
        Label(g, sc, 126, 248, 640, 24, 13.5f, snap?.OmenKeyHasShortcut == true ? Ink : Muted, true, StringAlignment.Near, "Segoe UI");
        Label(g, "点击「录制组合键…」后直接按下想要的按键组合（支持 Ctrl / Shift / Alt / Win）。", 36, 346, 756, 24, 12, Soft);
      } else if (act == OmenKeyActions.Overlay) {
        Label(g, "快速开关桌面悬浮窗", 36, 224, 240, 26, 14, Ink, true);
        Label(g, "按下物理 OMEN 键时，即时显示或隐藏桌面硬件监控浮窗，适合游戏全屏或观影时一键切换。", 36, 262, 740, 46, 13, Muted);
      } else if (act == OmenKeyActions.None) {
        Label(g, "已禁用 OMEN 物理键", 36, 224, 240, 26, 14, Ink, true);
        Label(g, "当前按下 OMEN 键不会触发任何操作，可有效防止打字或游戏中误触弹窗。", 36, 262, 740, 46, 13, Muted);
      } else {
        Label(g, "惠普系统默认行为", 36, 224, 240, 26, 14, Ink, true);
        Label(g, "保持惠普出厂计划任务行为（拉起 OMEN Gaming Hub）；如已卸载 OGH，推荐改为「切换预设」或「开关浮窗」。", 36, 262, 740, 46, 13, Muted);
      }

      // Card 2: Global Hotkeys Summary (y=410, h=238)
      FluentCard(g, 16, 410, 801, 238, 8);
      Icon(g, "keys", Violet, 36, 430, 18);
      Label(g, "全局快捷键", 60, 424, 112, 30, 15, Ink, true);
      bool hkOn = snap?.HotkeysEnabled == true;
      bool hkActive = snap?.HotkeysActive == true;
      bool hkHasError = hkOn && !hkActive && !string.IsNullOrEmpty(snap?.HotkeysError);
      int hkCnt = snap?.HotkeysConfiguredCount ?? 0;
      bool hkZeroUnbound = hkOn && !hkHasError && hkCnt == 0;
      string hkBadge = !hkOn ? "已关闭"
        : hkHasError ? (snap.HotkeysError.Contains("已被占用") ? "注册冲突" : "启用失败")
        : hkZeroUnbound ? "尚未配置"
        : (hkActive ? $"已启用 · {hkCnt} 项生效" : $"已启用 · {hkCnt} 项");
      Color hkTint = !hkOn ? Soft : hkHasError ? Danger : hkZeroUnbound ? Warn : Success;
      Color hkInk = !hkOn ? Muted : hkHasError ? Danger : hkZeroUnbound ? Warn : Success;
      Badge(g, hkBadge, 174, 428, hkTint, hkInk, 156);
      if (hkHasError) {
        Label(g, snap.HotkeysError, 336, 426, 182, 26, 11.5f, Danger);
      }

      using (var p = new Pen(Divider, Hair(g))) g.DrawLine(p, 36, 470, 796, 470);

      var list = snap?.HotkeySummary ?? new HotkeySummaryItem[0];
      if (list.Length > 0) {
        bool visuallyOn = hkOn && !hkHasError && !hkZeroUnbound;
        int colW = 368;
        int startY = 486;
        for (int i = 0; i < list.Length && i < 8; i++) {
          int col = i / 4;
          int row = i % 4;
          int x = 36 + col * (colW + 24);
          int y = startY + row * 34;
          var item = list[i];
          Label(g, item.Label ?? "—", x, y, 172, 26, 12.5f, visuallyOn ? Ink : Muted);
          string bind = string.IsNullOrWhiteSpace(item.Binding) ? "未设置" : item.Binding;
          bool hasBind = bind != "未设置";
          if (!hasBind) {
            float bw = MeasureText(g, bind, 11.5f) + 16;
            Box(g, x + colW - bw, y + 2, bw, 22, 5, Page, Divider);
            Label(g, bind, x + colW - bw, y + 1, bw, 24, 11.5f, Soft, false, StringAlignment.Center);
          } else {
            DrawKeycaps(g, bind, x + colW, y + 2, visuallyOn);
          }
        }
      } else {
        Label(g, "点击右上角「编辑全局快捷键…」启用或自定义系统级快捷键。", 36, 512, 740, 28, 13, Muted);
      }
    }

    static void DrawKeycaps(Graphics g, string binding, float rightX, float y, bool active) {
      var parts = binding.Split('+');
      float[] widths = new float[parts.Length];
      float total = 0;
      for (int i = 0; i < parts.Length; i++) {
        widths[i] = Math.Max(22, MeasureText(g, parts[i], 11f, false, "Segoe UI") + 12);
        total += widths[i] + (i > 0 ? 10 : 0);
      }
      float cx = rightX - total;
      Color capFill = active ? ControlFill : SurfaceAlt;
      Color capStroke = active ? CardStroke : Divider;
      Color capInk = active ? Ink : Soft;
      for (int i = 0; i < parts.Length; i++) {
        if (i > 0) {
          Label(g, "+", cx, y, 10, 22, 11f, Soft, false, StringAlignment.Center, "Segoe UI");
          cx += 10;
        }
        Box(g, cx, y, widths[i], 22, 4, capFill, capStroke);
        Label(g, parts[i], cx, y - 0.5f, widths[i], 22, 11f, capInk, false, StringAlignment.Center, "Segoe UI");
        cx += widths[i];
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) tip.Dispose();
      base.Dispose(disposing);
    }
  }
}
