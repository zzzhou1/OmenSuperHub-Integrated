using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  // Pure native Win11 Fluent 2 About & Quick-Reference window (zero WebBrowser / MSHTML dependency).
  public partial class HelpForm : Form {
    private static HelpForm _instance;
    internal static Func<Tuple<string, string>> LiveHintsProvider;

    private readonly float dpi;
    private readonly Bitmap brandIcon;
    private readonly StudioButton githubBtn, closeBtn;

    public HelpForm() {
      dpi = Dpi();
      CaptionTheme(this);
      Text = Strings.HelpWindowTitle;
      Icon = Properties.Resources.fan;
      FormBorderStyle = FormBorderStyle.FixedDialog;
      MaximizeBox = false;
      MinimizeBox = false;
      StartPosition = FormStartPosition.CenterScreen;
      AutoScaleMode = AutoScaleMode.None;
      DoubleBuffered = true;
      BackColor = Page;
      ForeColor = Ink;
      ClientSize = new Size(Px(560), Px(510));

      try {
        int iconPx = Math.Max(36, Px(42));
        using (var ico = new Icon(Properties.Resources.fan, new Size(iconPx, iconPx)))
          brandIcon = ico.ToBitmap();
      } catch { }

      githubBtn = new StudioButton(dpi, L("GitHub 仓库", "GitHub 儲存庫", "GitHub Repo"), "external", () => OpenUrl("https://github.com/zzzhou1/OmenSuperHub-Integrated")) {
        BackColor = SurfaceAlt
      };
      githubBtn.SetBounds(Px(24), Px(460), Px(132), Px(BtnHeight));

      var upstreamBtn = new StudioButton(dpi, L("上游项目", "上游專案", "Upstream"), "external", () => OpenUrl("https://github.com/breadeding/OmenSuperHub")) {
        BackColor = SurfaceAlt
      };
      upstreamBtn.SetBounds(Px(166), Px(460), Px(112), Px(BtnHeight));

      closeBtn = new StudioButton(dpi, L("关闭", "關閉", "Close"), null, Close) {
        Primary = true,
        BackColor = SurfaceAlt,
        DialogResult = DialogResult.Cancel
      };
      closeBtn.SetBounds(Px(448), Px(460), Px(88), Px(BtnHeight));

      Controls.AddRange(new Control[] { githubBtn, upstreamBtn, closeBtn });
      CancelButton = closeBtn;
      AcceptButton = closeBtn;

      ThemeChanged += OnThemeChanged;
      FormClosed += HelpForm_FormClosed;
    }

    static string L(string sc, string tc, string en) {
      if (Strings.Current == AppLanguage.English) return en;
      if (Strings.Current == AppLanguage.TraditionalChinese) return tc;
      return sc;
    }

    int Px(int v) => (int)Math.Round(v * dpi);

    void OnThemeChanged() {
      if (IsDisposed || Disposing) return;
      ApplyWindowChrome(this);
      BackColor = Page;
      ForeColor = Ink;
      foreach (Control c in Controls) {
        c.BackColor = SurfaceAlt;
        c.Invalidate();
      }
      Invalidate();
    }

    static void OpenUrl(string url) {
      try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
      catch { }
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      using (var bg = new SolidBrush(Page)) g.FillRectangle(bg, ClientRectangle);
      Begin(g, dpi);

      // Header
      if (brandIcon != null) {
        var st = g.Save();
        g.ResetTransform();
        g.DrawImageUnscaled(brandIcon, Px(24), Px(22));
        g.Restore(st);
      }
      Label(g, "OSH-Integrated", 76, 18, 280, 30, 20, Ink, true, StringAlignment.Near, "Segoe UI");
      var asm = Assembly.GetExecutingAssembly();
      Version ver = asm.GetName().Version;
      var infoAttr = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(asm, typeof(AssemblyInformationalVersionAttribute));
      string infoVer = infoAttr != null && !string.IsNullOrWhiteSpace(infoAttr.InformationalVersion)
        ? infoAttr.InformationalVersion.Trim() : (ver != null ? ver.ToString() : "dev");
      string badgeText = $"v{infoVer}  ·  Win11 Fluent 2 x64";
      float bw = BadgeWidth(g, badgeText, 240);
      Badge(g, badgeText, 536 - bw, 22, Mint, AccentText, 240);
      Label(g, L(
        "纯原生控制中心 · 透明监控浮窗 · 7 天历史 · 独立曲线库",
        "純原生控制中心 · 透明監控浮窗 · 7 天歷史 · 獨立曲線庫",
        "Native Control Center · Overlay · 7-Day History · Curve Library"),
        76, 48, 460, 20, FontSmall, Muted);

      // Card 1: Live Quick Actions (24, 84, 512, 186)
      FluentCard(g, 24, 84, 512, 186, CardRadius);
      Label(g, L("快捷操作与当前绑定", "快捷操作與目前綁定", "Quick Actions & Current Bindings"), 42, 98, 300, 24, FontCardTitle, Ink, true);

      Tuple<string, string> hints = null;
      try { hints = LiveHintsProvider?.Invoke(); } catch { }
      string scrollStatus = hints?.Item1 ?? L("可在「系统与设置」中开启或关闭", "可在「系統與設定」中開啟或關閉", "Toggle in Settings");
      string omenStatus = hints?.Item2 ?? L("可在「键位设置」中配置", "可在「鍵位設定」中設定", "Configure in Keys");

      var rows = new (string key, string val)[] {
        (L("托盘左键 / 中键", "托盤左鍵 / 中鍵", "Tray Left / Mid"), L("左键打开控制中心 · 中键快速显示 / 隐藏浮窗", "左鍵開啟控制中心 · 中鍵快速顯示 / 隱藏浮窗", "Left: Control Center · Middle: Toggle Overlay")),
        (L("托盘滚轮切档", "托盤滾輪切檔", "Tray Scroll"), scrollStatus),
        (L("OMEN 物理键", "OMEN 實體鍵", "OMEN Key"), omenStatus),
        (L("控制中心快捷键", "控制中心快速鍵", "Center Hotkeys"), L("Ctrl+1..6 切页 · Ctrl+H 历史 · F5 刷新 · Esc 关闭", "Ctrl+1..6 切頁 · Ctrl+H 歷史 · F5 重新整理 · Esc 關閉", "Ctrl+1..6 Tabs · Ctrl+H History · F5 Refresh · Esc Close")),
        (L("曲线编辑器", "曲線編輯器", "Curve Editor"), L("拖动调速 · 双击节点精确输入 · Ctrl+Z/Y 撤销重做", "拖曳調速 · 雙擊節點精確輸入 · Ctrl+Z/Y 復原重做", "Drag points · Double-click edit · Ctrl+Z/Y Undo/Redo"))
      };
      for (int i = 0; i < rows.Length; i++) {
        float ry = 130 + i * 26;
        Label(g, rows[i].key, 42, ry, 126, 22, FontCaption, Soft);
        Label(g, rows[i].val, 172, ry, 346, 22, FontCaption, Ink);
      }

      // Card 2: Tips & Safety (24, 284, 512, 148)
      FluentCard(g, 24, 284, 512, 148, CardRadius);
      Label(g, L("使用提示与安全说明", "使用提示與安全說明", "Tips & Safety Notes"), 42, 298, 260, 24, FontCardTitle, Ink, true);
      var notes = new[] {
        L("•  CPU 温度与功耗依赖 PawnIO 驱动；请关闭 OGH 后台避免控扇冲突。",
          "•  CPU 溫度與功耗依賴 PawnIO 驅動；請關閉 OGH 背景服務避免控扇衝突。",
          "•  CPU telemetry requires PawnIO; stop OGH services to avoid fan conflicts."),
        L("•  高级专家项（DB 解锁、ICCMax、超频/锁频、WMI 灯控）保留在托盘右键。",
          "•  進階專家項（DB 解鎖、ICCMax、超頻/鎖頻、WMI 燈控）保留在托盤右鍵。",
          "•  Expert options (DB unlock, ICCMax, OC/clock lock, WMI RGB) stay in tray menu."),
        L("•  Preview 版本为纯只读模拟，不会修改注册表、硬件状态或全局热键。",
          "•  Preview 版本為純唯讀模擬，不會修改登錄檔、硬體狀態或全域快速鍵。",
          "•  Preview mode is strictly read-only: no registry, hardware, or hotkey writes."),
        L("•  基于 breadeding/OmenSuperHub 衍生改造，遵循 GNU GPL v3.0 协议开源。",
          "•  基於 breadeding/OmenSuperHub 衍生改造，遵循 GNU GPL v3.0 協議開源。",
          "•  Derived from breadeding/OmenSuperHub under the GNU GPL v3.0 license.")
      };
      for (int i = 0; i < notes.Length; i++) {
        Label(g, notes[i], 42, 330 + i * 24, 476, 22, FontCaption, Muted);
      }

      // Footer bar
      using (var fb = new SolidBrush(SurfaceAlt)) g.FillRectangle(fb, 0, 446, 560, 64);
      using (var pen = new Pen(Divider, Hair(g))) g.DrawLine(pen, 0, 446, 560, 446);
    }

    public static HelpForm Instance {
      get {
        if (_instance == null || _instance.IsDisposed) {
          _instance = new HelpForm();
        }
        return _instance;
      }
    }

    private void HelpForm_FormClosed(object sender, FormClosedEventArgs e) {
      ThemeChanged -= OnThemeChanged;
      brandIcon?.Dispose();
      if (ReferenceEquals(_instance, this)) _instance = null;
    }
  }
}
