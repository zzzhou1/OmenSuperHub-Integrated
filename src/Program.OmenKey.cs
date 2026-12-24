using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using static OmenSuperHub.OmenHardware;

namespace OmenSuperHub {
  internal static class OmenKeyActions {
    public const string Default = "default";
    public const string Overlay = "custom"; // Registry compatibility: "custom" means toggle overlay.
    public const string App = "app";
    public const string Shortcut = "shortcut";
    public const string Preset = "preset";
    public const string None = "none";

    public static bool UsesPipe(string action) {
      return action == Overlay || action == App || action == Shortcut || action == Preset;
    }

    public static bool IsKnown(string action) {
      return action == Default || action == Overlay || action == App ||
          action == Shortcut || action == Preset || action == None;
    }
  }

  static partial class Program {
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    const uint INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_KEYUP = 0x0002;
    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;
    const int VK_LWIN = 0x5B;
    const int VK_RWIN = 0x5C;

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT {
      public uint type;
      public InputUnion u;
    }

    // MOUSEINPUT is the largest union member; including it ensures Marshal.SizeOf(INPUT)
    // matches what Windows expects (28 bytes on 32-bit, 40 bytes on 64-bit).
    // Without it, SendInput returns 0 and GetLastWin32Error returns 87 (ERROR_INVALID_PARAMETER).
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT {
      public int dx;
      public int dy;
      public uint mouseData;
      public uint dwFlags;
      public uint time;
      public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion {
      [FieldOffset(0)]
      public MOUSEINPUT mi;   // Largest member — sets the union's marshalled size
      [FieldOffset(0)]
      public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT {
      public ushort wVk;
      public ushort wScan;
      public uint dwFlags;
      public uint time;
      public IntPtr dwExtraInfo;
    }

    private static Form omenKeyDesktopAppForm;
    private static Form omenKeyUwpAppForm;
    private static Form omenKeyShortcutForm;
    private static int omenUwpLoadVersion;

    static void TryPostToOmenDialog(Form form, Action action) {
      if (form == null || form.IsDisposed || form.Disposing) return;
      try {
        if (!form.IsHandleCreated) return;
        form.BeginInvoke(new Action(() => {
          if (!form.IsDisposed && !form.Disposing) action();
        }));
      } catch (ObjectDisposedException) { }
      catch (InvalidOperationException) { }
    }

    private static void ActivateForm(Form form) {
      if (form == null || form.IsDisposed) return;
      if (form.WindowState == FormWindowState.Minimized) {
        form.WindowState = FormWindowState.Normal;
      }
      form.Show();
      form.BringToFront();
      form.Activate();
    }

    private static void CloseFormField(ref Form field, Form keepForm) {
      if (field == null || ReferenceEquals(field, keepForm)) return;
      try { if (!field.IsDisposed) field.Close(); } catch { }
      field = null;
    }

    private static void CloseOtherOmenKeyForms(Form keepForm) {
      CloseFormField(ref omenKeyDesktopAppForm, keepForm);
      CloseFormField(ref omenKeyUwpAppForm, keepForm);
      CloseFormField(ref omenKeyShortcutForm, keepForm);
    }

    static long omenKeyPendingToken;
    static long omenKeyTokenSeq;
    static int omenKeyActionVersion;

    static void HandleOmenKeyAction(long token, int capturedActionVer) {
      if (Interlocked.CompareExchange(ref omenKeyPendingToken, 0, token) != token) return;
      if (monitorClosing || monitorSleeping || phaseBusy || restartAfterRestore) return;
      if (capturedActionVer != Volatile.Read(ref omenKeyActionVersion)) return;
      switch (omenKey) {
        case OmenKeyActions.Overlay:
          ToggleFloatingBar();
          break;
        case OmenKeyActions.App:
          LaunchOmenKeyApp();
          break;
        case OmenKeyActions.Shortcut:
          SendOmenKeyShortcut();
          break;
        case OmenKeyActions.Preset:
          SwitchPresetByOmenKey();
          break;
      }
    }

    static void ApplyOmenKeyAction(string action, bool save = true) {
      Interlocked.Increment(ref omenKeyActionVersion);
      Interlocked.Exchange(ref omenKeyPendingToken, 0);
      omenKey = OmenKeyActions.IsKnown(action) ? action : OmenKeyActions.Default;
      if (OmenKeyActions.UsesPipe(omenKey)) StartOmenKeyPipe();
      else StopOmenKeyPipe();

      OmenKeyOff();
      if (omenKey != OmenKeyActions.None)
        OmenKeyOn(omenKey);

      if (save)
        SaveConfig("OmenKey");
      NotifyControlStateChanged();
    }

    static void RestoreOmenKeyAction() {
      ApplyOmenKeyAction(omenKey, save: false);
      UpdateCheckedState("omenKeyGroup", GetOmenKeyActionMenuText(omenKey));
    }

    static string GetOmenKeyActionMenuText(string action) {
      switch (action) {
        case OmenKeyActions.Default:
          return Strings.OmenKeyDefault;
        case OmenKeyActions.Overlay:
          return Strings.OmenKeyToggle;
        case OmenKeyActions.App:
          return Strings.OmenKeyLaunchApp;
        case OmenKeyActions.Shortcut:
          return Strings.OmenKeyShortcut;
        case OmenKeyActions.Preset:
          return Strings.OmenKeySwitchPreset;
        case OmenKeyActions.None:
          return Strings.OmenKeyNone;
        default:
          return Strings.OmenKeyDefault;
      }
    }

    static void ToggleFloatingBar() {
      if (phaseBusy || restartAfterRestore) return;
      try {
        if (floatingBar == "on") {
          floatingBar = "off";
          CloseFloatingForm();
          UpdateCheckedState("floatingBarGroup", Strings.FloatingHide);
        } else {
          floatingBar = "on";
          ShowFloatingForm();
          UpdateCheckedState("floatingBarGroup", Strings.FloatingShow);
        }
        SaveConfig("FloatingBar");
        NotifyControlStateChanged();
      } catch (Exception ex) {
        Logger.Error($"Error toggling floating bar: {ex.Message}");
      }
    }

    static void LaunchOmenKeyApp() {
      if (!IsOmenKeyAppTargetAvailable()) {
        StudioDialog.Show(DialogOwner, Strings.OmenKeyAppNotFound, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return;
      }

      try {
        if (IsOmenKeyShellAppTarget(omenKeyAppPath)) {
          Process.Start(new ProcessStartInfo {
            FileName = "explorer.exe",
            Arguments = QuoteProcessArgument(omenKeyAppPath),
            UseShellExecute = false
          });
        } else {
          string workingDirectory = Path.GetDirectoryName(omenKeyAppPath);
          var startInfo = new ProcessStartInfo {
            FileName = omenKeyAppPath,
            UseShellExecute = true
          };
          if (!string.IsNullOrWhiteSpace(workingDirectory)) {
            startInfo.WorkingDirectory = workingDirectory;
          }
          Process.Start(startInfo);
        }
      } catch (Exception ex) {
        Logger.Error($"Failed to launch Omen key app: {ex.Message}");
        StudioDialog.Show(DialogOwner, Strings.OmenKeyAppLaunchFailed(ex.Message), Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
      }
    }

    static bool IsOmenKeyShellAppTarget(string target) {
      return !string.IsNullOrWhiteSpace(target) && target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsOmenKeyAppTargetAvailable() {
      if (string.IsNullOrWhiteSpace(omenKeyAppPath)) return false;
      return IsOmenKeyShellAppTarget(omenKeyAppPath) || File.Exists(omenKeyAppPath);
    }

    static string QuoteProcessArgument(string value) {
      if (value == null) return "\"\"";
      return "\"" + value.Replace("\"", "\\\"") + "\"";
    }

    static string GetOmenKeyAppDisplayName() {
      if (string.IsNullOrWhiteSpace(omenKeyAppPath)) return Strings.OmenKeyNoAppSelected;
      if (IsOmenKeyShellAppTarget(omenKeyAppPath)) {
        return string.IsNullOrWhiteSpace(omenKeyAppName) ? GetOmenKeyUwpAppId() : omenKeyAppName;
      }
      return Path.GetFileName(omenKeyAppPath);
    }

    static string GetOmenKeyUwpAppId() {
      const string prefix = @"shell:AppsFolder\";
      if (string.IsNullOrWhiteSpace(omenKeyAppPath)) return "";
      if (omenKeyAppPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        return omenKeyAppPath.Substring(prefix.Length);
      return omenKeyAppPath;
    }

    static bool IsPresetAvailable(string presetKey) {
      switch (presetKey) {
        case "PresetExtreme":
        case "PresetGpuPriority":
        case "PresetLightUse":
          return isCPUPowerControlSupported;
        default:
          return IsCustomPreset(presetKey);
      }
    }

    static List<string> GetAvailablePresetKeys() {
      return PresetOrder.Where(IsPresetAvailable).ToList();
    }

    static string GetDefaultOmenKeyPresetCandidates() {
      return string.Join(";", GetAvailablePresetKeys());
    }

    static List<string> GetOmenKeyPresetCandidateKeysReadOnly() {
      var available = GetAvailablePresetKeys();
      var candidates = (omenKeyPresetCandidates ?? "")
          .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
          .Where(available.Contains)
          .Distinct()
          .OrderBy(key => Array.IndexOf(PresetOrder, key))
          .ToList();

      if (candidates.Count == 0) {
        if (IsPresetAvailable(currentPreset)) {
          candidates.Add(currentPreset);
        } else if (available.Count > 0) {
          candidates.Add(available[0]);
        }
      }
      return candidates;
    }

    static List<string> GetOmenKeyPresetCandidateKeys() {
      var candidates = GetOmenKeyPresetCandidateKeysReadOnly();
      omenKeyPresetCandidates = string.Join(";", candidates);
      return candidates;
    }

    static bool SetOmenKeyPresetCandidate(string presetKey, bool enabled) {
      if (!IsPresetAvailable(presetKey)) return false;

      var candidates = GetOmenKeyPresetCandidateKeys();
      if (enabled) {
        if (!candidates.Contains(presetKey))
          candidates.Add(presetKey);
      } else {
        if (candidates.Count <= 1 && candidates.Contains(presetKey))
          return false;
        candidates.Remove(presetKey);
      }

      candidates = candidates
          .Distinct()
          .OrderBy(key => Array.IndexOf(PresetOrder, key))
          .ToList();
      omenKeyPresetCandidates = string.Join(";", candidates);
      return true;
    }

    static void CyclePresetCandidate(int delta) {
      if (phaseBusy || restartAfterRestore || IsFanCleaning) return;
      var candidates = GetOmenKeyPresetCandidateKeys();
      if (candidates.Count == 0) return;
      int idx = candidates.IndexOf(currentPreset);
      if (idx < 0) idx = delta < 0 ? 0 : -1;
      int next = (idx + delta + candidates.Count) % candidates.Count;
      string targetPreset = candidates[next];
      if (targetPreset != currentPreset) applyPresetLogic(targetPreset);
      else UpdateTrayIconText();
    }

    static void SwitchPresetByOmenKey() {
      CyclePresetCandidate(1);
      if (phaseStore != null) return;
      // 当鼠标不悬停在托盘图标上时才通知
      if (GetTrayIconRect().IsEmpty || !GetTrayIconRect().Contains(Control.MousePosition))
        ShowOmenKeyPresetNotification();
    }

    static void ShowOmenKeyPresetNotification() {
      if (trayIcon == null || (trayIcon.ContextMenuStrip != null && trayIcon.ContextMenuStrip.Visible)) return;
      trayIcon.BalloonTipTitle = Strings.OmenKeyPresetBalloonTitle;
      trayIcon.BalloonTipText = Strings.OmenKeyPresetBalloonText(GetCurrentPresetDisplayName());
      trayIcon.BalloonTipIcon = ToolTipIcon.Info;
      trayIcon.ShowBalloonTip(3000);
    }

    static Form CreateOmenKeyDialog(string title, int logicalW, int logicalH, bool keyPreview, Action clearRef) {
      CloseOtherOmenKeyForms(null);
      float dpi = StudioUi.Dpi();
      var form = new Form {
        Text = title,
        StartPosition = FormStartPosition.CenterScreen,
        FormBorderStyle = FormBorderStyle.FixedDialog,
        AutoScaleMode = AutoScaleMode.None,
        ClientSize = new System.Drawing.Size((int)Math.Round(logicalW * dpi), (int)Math.Round(logicalH * dpi)),
        BackColor = StudioUi.Page,
        ForeColor = StudioUi.Ink,
        Icon = Properties.Resources.fan,
        MinimizeBox = false,
        MaximizeBox = false,
        ShowInTaskbar = false,
        KeyPreview = keyPreview
      };
      StudioUi.CaptionTheme(form);
      form.FormClosed += (s, e) => { clearRef(); NotifyControlStateChanged(); };
      return form;
    }

    static StudioButton CreateStudioDlgButton(float dpi, string text, int x, int y, int w, int h,
        bool primary = false, bool enabled = true, DialogResult result = DialogResult.None, Action click = null) {
      var btn = new StudioButton(dpi, text, primary ? "check" : null, click) {
        Primary = primary,
        Enabled = enabled,
        DialogResult = result,
        BackColor = StudioUi.SurfaceAlt
      };
      btn.SetBounds((int)Math.Round(x * dpi), (int)Math.Round(y * dpi), (int)Math.Round(w * dpi), (int)Math.Round(h * dpi));
      return btn;
    }

    static void CommitOmenKeyApp(string path, string name, Form form) {
      omenKeyAppPath = path;
      omenKeyAppName = name;
      InvalidateOmenKeyAppCache();
      SaveConfig("OmenKeyAppPath");
      SaveConfig("OmenKeyAppName");
      ApplyOmenKeyAction(OmenKeyActions.App);
      UpdateCheckedState("omenKeyGroup", Strings.OmenKeyLaunchApp);
      NotifyControlStateChanged();
      form.Close();
    }

    static void SelectOmenKeyApp() {
      if (omenKeyDesktopAppForm != null && !omenKeyDesktopAppForm.IsDisposed) {
        ActivateForm(omenKeyDesktopAppForm);
        return;
      }
      float dpi = StudioUi.Dpi();
      int Px(int v) => (int)Math.Round(v * dpi);
      Form form = null;
      form = CreateOmenKeyDialog(Strings.OmenKeySelectDesktopApp, 560, 210, false, () => {
        if (ReferenceEquals(omenKeyDesktopAppForm, form)) omenKeyDesktopAppForm = null;
      });
      omenKeyDesktopAppForm = form;

      string previewText = GetOmenKeyAppDisplayName();
      form.Paint += (s, e) => {
        var g = e.Graphics;
        StudioUi.Begin(g, dpi);
        StudioUi.Label(g, Strings.OmenKeySelectApp, 20, 16, 520, 24, StudioUi.FontBody, StudioUi.Ink);
        StudioUi.Label(g, previewText, 20, 96, 520, 24, StudioUi.FontCaption, StudioUi.Muted);
        using (var fb = new System.Drawing.SolidBrush(StudioUi.SurfaceAlt)) g.FillRectangle(fb, 0, 146, 560, 64);
        using (var pen = new System.Drawing.Pen(StudioUi.Divider, StudioUi.Hair(g))) g.DrawLine(pen, 0, 146, 560, 146);
      };

      var pathBox = new StudioTextBox(dpi, omenKeyAppPath ?? "") { BackColor = StudioUi.Page };
      pathBox.SetBounds(Px(20), Px(50), Px(424), Px(36));
      var browseButton = new StudioButton(dpi, "浏览…", null, null) { BackColor = StudioUi.Page };
      browseButton.SetBounds(Px(454), Px(52), Px(86), Px(StudioUi.BtnHeight));

      var okButton = CreateStudioDlgButton(dpi, Strings.OK, 356, 162, 88, StudioUi.BtnHeight, primary: true);
      var cancelButton = CreateStudioDlgButton(dpi, Strings.Cancel, 452, 162, 88, StudioUi.BtnHeight, result: DialogResult.Cancel, click: () => form.Close());

      Action refreshPreview = () => {
        string path = pathBox.Text.Trim();
        previewText = string.IsNullOrWhiteSpace(path) ? Strings.OmenKeyNoAppSelected : (File.Exists(path) ? "目标文件：" + Path.GetFileName(path) : path);
        okButton.Enabled = !string.IsNullOrWhiteSpace(path);
        okButton.Invalidate();
        form.Invalidate();
      };

      browseButton.Click += (s, e) => {
        using (var dialog = new System.Windows.Forms.OpenFileDialog {
          Title = Strings.OmenKeySelectApp, Filter = Strings.OmenKeyAppFilter,
          CheckFileExists = true, Multiselect = false, RestoreDirectory = true
        }) {
          string currentPath = pathBox.Text.Trim();
          if (!string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath)) {
            dialog.InitialDirectory = Path.GetDirectoryName(currentPath);
            dialog.FileName = Path.GetFileName(currentPath);
          } else {
            dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
          }
          if (dialog.ShowDialog(form) != DialogResult.OK) return;
          pathBox.Text = dialog.FileName;
          refreshPreview();
        }
      };

      pathBox.TextChanged += (s, e) => refreshPreview();
      okButton.Click += (s, e) => {
        string selectedPath = pathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(selectedPath) || !File.Exists(selectedPath)) {
          StudioDialog.Show(form, Strings.OmenKeyAppNotFound, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
          return;
        }
        CommitOmenKeyApp(selectedPath, "", form);
      };

      form.Controls.AddRange(new Control[] { pathBox, browseButton, okButton, cancelButton });
      form.CancelButton = cancelButton;
      form.AcceptButton = okButton;
      refreshPreview();
      ActivateForm(form);
    }

    class OmenKeyStartApp {
      public string Name { get; set; }
      public string AppId { get; set; }
    }

    static List<OmenKeyStartApp> LoadStartApps() {
      string command = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
          "Get-StartApps | Sort-Object Name | Select-Object Name, AppID | ConvertTo-Json -Compress";
      string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
      var startInfo = new ProcessStartInfo {
        FileName = "powershell.exe",
        Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + encodedCommand,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
      };

      using (var process = new Process { StartInfo = startInfo }) {
        process.Start();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10000)) {
          try { process.Kill(); } catch { }
          throw new TimeoutException("Get-StartApps timed out.");
        }

        string output = outputTask.Result;
        string error = errorTask.Result;
        if (process.ExitCode != 0) {
          throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Get-StartApps failed." : error.Trim());
        }

        if (string.IsNullOrWhiteSpace(output)) return new List<OmenKeyStartApp>();
        JToken token = JToken.Parse(output);
        IEnumerable<JToken> items;
        if (token.Type == JTokenType.Array) {
          items = token.Children();
        } else {
          items = new[] { token };
        }
        return items
            .Select(item => new OmenKeyStartApp {
              Name = (string)item["Name"],
              AppId = (string)item["AppID"]
            })
            .Where(app => !string.IsNullOrWhiteSpace(app.Name) && !string.IsNullOrWhiteSpace(app.AppId))
            .GroupBy(app => app.AppId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
      }
    }

    static void SelectOmenKeyUwpApp() {
      if (omenKeyUwpAppForm != null && !omenKeyUwpAppForm.IsDisposed) {
        ActivateForm(omenKeyUwpAppForm);
        return;
      }

      float dpi = StudioUi.Dpi();
      int Px(int v) => (int)Math.Round(v * dpi);
      Form form = null;
      form = CreateOmenKeyDialog(Strings.OmenKeySelectUwpApp, 640, 480, false, () => {
        if (ReferenceEquals(omenKeyUwpAppForm, form)) omenKeyUwpAppForm = null;
      });
      omenKeyUwpAppForm = form;

      form.Paint += (s, e) => {
        var g = e.Graphics;
        StudioUi.Begin(g, dpi);
        StudioUi.Label(g, "搜索并选择要通过 OMEN 键启动的开始菜单 / UWP 应用", 20, 14, 580, 22, StudioUi.FontCaption, StudioUi.Muted);
        using (var fb = new System.Drawing.SolidBrush(StudioUi.SurfaceAlt)) g.FillRectangle(fb, 0, 416, 640, 64);
        using (var pen = new System.Drawing.Pen(StudioUi.Divider, StudioUi.Hair(g))) g.DrawLine(pen, 0, 416, 640, 416);
      };

      var searchBox = new StudioTextBox(dpi, "") { BackColor = StudioUi.Page, Enabled = false };
      searchBox.SetBounds(Px(20), Px(42), Px(600), Px(36));

      var listBox = new StudioScrollListBox {
        BorderStyle = BorderStyle.None,
        DrawMode = DrawMode.OwnerDrawFixed,
        ItemHeight = Px(34),
        IntegralHeight = false,
        BackColor = StudioUi.Card,
        ForeColor = StudioUi.Ink
      };
      listBox.SetBounds(Px(20), Px(88), Px(600), Px(314));
      listBox.Items.Add("正在读取开始菜单应用列表…");
      listBox.DrawItem += (s, e) => {
        if (e.Index < 0 || e.Index >= listBox.Items.Count) return;
        var g = e.Graphics;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new System.Drawing.SolidBrush(sel ? StudioUi.Selected : StudioUi.Card)) g.FillRectangle(bg, e.Bounds);
        int pad = Px(10);
        var item = listBox.Items[e.Index];
        using (var fName = new System.Drawing.Font("Microsoft YaHei UI", 9.5f))
        using (var fId = new System.Drawing.Font("Segoe UI", 8.5f)) {
          if (item is OmenKeyStartApp app) {
            int nameW = Math.Max(Px(160), (e.Bounds.Width - pad * 3) * 45 / 100);
            TextRenderer.DrawText(g, app.Name, fName, new System.Drawing.Rectangle(e.Bounds.X + pad, e.Bounds.Y, nameW, e.Bounds.Height),
              StudioUi.Ink, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, app.AppId, fId, new System.Drawing.Rectangle(e.Bounds.X + pad * 2 + nameW, e.Bounds.Y, e.Bounds.Width - pad * 3 - nameW, e.Bounds.Height),
              StudioUi.Soft, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
          } else {
            TextRenderer.DrawText(g, item?.ToString() ?? "", fName, new System.Drawing.Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad * 2, e.Bounds.Height),
              StudioUi.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
          }
        }
        using (var pen = new System.Drawing.Pen(StudioUi.Divider, 1f))
          g.DrawLine(pen, e.Bounds.X + pad, e.Bounds.Bottom - 1, e.Bounds.Right - pad, e.Bounds.Bottom - 1);
      };

      var okButton = CreateStudioDlgButton(dpi, Strings.OK, 436, 432, 88, StudioUi.BtnHeight, primary: true, enabled: false);
      var cancelButton = CreateStudioDlgButton(dpi, Strings.Cancel, 532, 432, 88, StudioUi.BtnHeight, result: DialogResult.Cancel, click: () => form.Close());

      List<OmenKeyStartApp> apps = new List<OmenKeyStartApp>();
      Action refreshList = () => {
        string filter = searchBox.Text.Trim();
        listBox.BeginUpdate();
        listBox.Items.Clear();
        int matchIdx = -1;
        string currentAppId = GetOmenKeyUwpAppId();
        foreach (var app in apps.Where(app =>
            string.IsNullOrWhiteSpace(filter) ||
            app.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            app.AppId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)) {
          int idx = listBox.Items.Add(app);
          if (matchIdx < 0 && !string.IsNullOrWhiteSpace(currentAppId) && string.Equals(app.AppId, currentAppId, StringComparison.OrdinalIgnoreCase))
            matchIdx = idx;
        }
        if (listBox.Items.Count > 0) listBox.SelectedIndex = matchIdx >= 0 ? matchIdx : 0;
        okButton.Enabled = listBox.SelectedItem is OmenKeyStartApp;
        okButton.Invalidate();
        listBox.EndUpdate();
      };

      searchBox.TextChanged += (s, e) => refreshList();
      listBox.SelectedIndexChanged += (s, e) => { okButton.Enabled = listBox.SelectedItem is OmenKeyStartApp; okButton.Invalidate(); };
      listBox.DoubleClick += (s, e) => { if (listBox.SelectedItem is OmenKeyStartApp) okButton.PerformClick(); };
      okButton.Click += (s, e) => {
        if (!(listBox.SelectedItem is OmenKeyStartApp selectedApp)) return;
        CommitOmenKeyApp(@"shell:AppsFolder\" + selectedApp.AppId, selectedApp.Name, form);
      };

      form.Controls.AddRange(new Control[] { searchBox, listBox, okButton, cancelButton });
      form.CancelButton = cancelButton;
      ActivateForm(form);

      int loadVer = Interlocked.Increment(ref omenUwpLoadVersion);
      System.Threading.Tasks.Task.Run(() => {
        try {
          var loaded = LoadStartApps();
          if (loadVer != Volatile.Read(ref omenUwpLoadVersion)) return;
          TryPostToOmenDialog(form, () => {
            if (!ReferenceEquals(omenKeyUwpAppForm, form) || loadVer != Volatile.Read(ref omenUwpLoadVersion)) return;
            if (loaded.Count == 0) {
              StudioDialog.Show(form, Strings.OmenKeyUwpNoApps, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Information);
              form.Close();
              return;
            }
            apps = loaded;
            searchBox.Enabled = true;
            refreshList();
            searchBox.SelectAllAndFocus();
          });
        } catch (Exception ex) {
          Logger.Error($"Failed to load UWP apps: {ex.Message}");
          if (loadVer != Volatile.Read(ref omenUwpLoadVersion)) return;
          TryPostToOmenDialog(form, () => {
            if (!ReferenceEquals(omenKeyUwpAppForm, form)) return;
            StudioDialog.Show(form, Strings.OmenKeyUwpLoadFailed(ex.Message), Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            form.Close();
          });
        }
      });
    }

    static void SendOmenKeyShortcut() {
      List<ushort> modifierKeys;
      ushort keyCode;
      if (!TryParseOmenKeyShortcut(omenKeyShortcut, out modifierKeys, out keyCode)) {
        StudioDialog.Show(DialogOwner, Strings.OmenKeyShortcutNotSet, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return;
      }

      var inputs = new List<INPUT>();
      foreach (ushort modifier in modifierKeys) {
        inputs.Add(CreateKeyboardInput(modifier, false));
      }
      inputs.Add(CreateKeyboardInput(keyCode, false));
      inputs.Add(CreateKeyboardInput(keyCode, true));
      for (int i = modifierKeys.Count - 1; i >= 0; i--) {
        inputs.Add(CreateKeyboardInput(modifierKeys[i], true));
      }

      uint sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
      if (sent != inputs.Count) {
        int error = Marshal.GetLastWin32Error();
        Logger.Error($"Failed to send Omen key shortcut. Sent {sent}/{inputs.Count}, Win32Error={error}");
        StudioDialog.Show(DialogOwner, Strings.OmenKeyShortcutSendFailed(error), Strings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
      }
    }

    static INPUT CreateKeyboardInput(ushort keyCode, bool keyUp) {
      return new INPUT {
        type = INPUT_KEYBOARD,
        u = new InputUnion {
          ki = new KEYBDINPUT {
            wVk = keyCode,
            wScan = 0,
            dwFlags = keyUp ? KEYEVENTF_KEYUP : 0,
            time = 0,
            dwExtraInfo = IntPtr.Zero
          }
        }
      };
    }

    static void SelectOmenKeyShortcut() {
      if (omenKeyShortcutForm != null && !omenKeyShortcutForm.IsDisposed) {
        ActivateForm(omenKeyShortcutForm);
        return;
      }

      float dpi = StudioUi.Dpi();
      Form form = null;
      form = CreateOmenKeyDialog(Strings.OmenKeySetShortcut, 440, 196, true, () => {
        if (ReferenceEquals(omenKeyShortcutForm, form)) omenKeyShortcutForm = null;
      });
      omenKeyShortcutForm = form;

      string capturedShortcut = omenKeyShortcut;
      form.Paint += (s, e) => {
        var g = e.Graphics;
        StudioUi.Begin(g, dpi);
        StudioUi.Label(g, Strings.OmenKeyShortcutCapturePrompt, 20, 16, 400, 26, StudioUi.FontBody, StudioUi.Ink);
        StudioUi.Box(g, 20, 54, 400, 44, StudioUi.ControlRadius, StudioUi.Card, StudioUi.CardStroke);
        string shown = string.IsNullOrWhiteSpace(capturedShortcut) ? "请直接按下组合键…" : FormatOmenKeyShortcut(capturedShortcut);
        StudioUi.Label(g, shown, 20, 54, 400, 44, 15, string.IsNullOrWhiteSpace(capturedShortcut) ? StudioUi.Soft : StudioUi.Mint, true, System.Drawing.StringAlignment.Center, "Segoe UI");
        using (var fb = new System.Drawing.SolidBrush(StudioUi.SurfaceAlt)) g.FillRectangle(fb, 0, 132, 440, 64);
        using (var pen = new System.Drawing.Pen(StudioUi.Divider, StudioUi.Hair(g))) g.DrawLine(pen, 0, 132, 440, 132);
      };

      var okButton = CreateStudioDlgButton(dpi, Strings.OK, 156, 148, 86, StudioUi.BtnHeight, primary: true, enabled: !string.IsNullOrWhiteSpace(omenKeyShortcut));
      var clearButton = CreateStudioDlgButton(dpi, Strings.Clear, 250, 148, 82, StudioUi.BtnHeight);
      var cancelButton = CreateStudioDlgButton(dpi, Strings.Cancel, 340, 148, 80, StudioUi.BtnHeight, result: DialogResult.Cancel, click: () => form.Close());

      form.KeyDown += (s, e) => {
        if (IsModifierKey(e.KeyCode)) { e.SuppressKeyPress = true; return; }
        capturedShortcut = BuildOmenKeyShortcut(e.KeyCode, e.Modifiers, IsWinKeyDown());
        okButton.Enabled = !string.IsNullOrWhiteSpace(capturedShortcut);
        okButton.Invalidate();
        form.Invalidate();
        e.SuppressKeyPress = true;
      };
      okButton.Click += (s, e) => {
        if (string.IsNullOrWhiteSpace(capturedShortcut)) {
          StudioDialog.Show(form, Strings.OmenKeyShortcutNotSet, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
          return;
        }
        omenKeyShortcut = capturedShortcut;
        SaveConfig("OmenKeyShortcut");
        ApplyOmenKeyAction(OmenKeyActions.Shortcut);
        UpdateCheckedState("omenKeyGroup", Strings.OmenKeyShortcut);
        NotifyControlStateChanged();
        form.Close();
      };
      clearButton.Click += (s, e) => { capturedShortcut = ""; okButton.Enabled = false; okButton.Invalidate(); form.Invalidate(); };

      form.Controls.AddRange(new Control[] { okButton, clearButton, cancelButton });
      form.CancelButton = cancelButton;
      form.AcceptButton = okButton;
      ActivateForm(form);
    }

    static bool IsWinKeyDown() {
      return (GetAsyncKeyState(VK_LWIN) & unchecked((short)0x8000)) != 0 ||
          (GetAsyncKeyState(VK_RWIN) & unchecked((short)0x8000)) != 0;
    }

    static bool IsModifierKey(Keys keyCode) {
      return keyCode == Keys.ControlKey || keyCode == Keys.ShiftKey || keyCode == Keys.Menu ||
          keyCode == Keys.LWin || keyCode == Keys.RWin;
    }

    static string BuildOmenKeyShortcut(Keys keyCode, Keys modifiers, bool winDown) {
      var parts = new List<string>();
      if ((modifiers & Keys.Control) == Keys.Control) parts.Add("Ctrl");
      if ((modifiers & Keys.Shift) == Keys.Shift) parts.Add("Shift");
      if ((modifiers & Keys.Alt) == Keys.Alt) parts.Add("Alt");
      if (winDown) parts.Add("Win");
      parts.Add((keyCode & Keys.KeyCode).ToString());
      return string.Join("+", parts);
    }

    static string FormatOmenKeyShortcut(string shortcut) {
      if (string.IsNullOrWhiteSpace(shortcut)) return Strings.OmenKeyNoShortcutSelected;
      return string.Join("+", shortcut
          .Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries)
          .Select(GetShortcutPartDisplayName));
    }

    static readonly Dictionary<string, string> ShortcutDisplayAliases = new Dictionary<string, string>(StringComparer.Ordinal) {
      { "Control", "Ctrl" }, { "ControlKey", "Ctrl" }, { "Ctrl", "Ctrl" },
      { "Menu", "Alt" }, { "Alt", "Alt" },
      { "ShiftKey", "Shift" }, { "Shift", "Shift" },
      { "LWin", "Win" }, { "RWin", "Win" }, { "Win", "Win" },
      { "Escape", "Esc" }, { "Return", "Enter" }, { "Prior", "PageUp" }, { "Next", "PageDown" },
      { "Snapshot", "PrintScreen" }, { "OemMinus", "-" }, { "Oemplus", "=" }, { "Oemcomma", "," }, { "OemPeriod", "." }
    };

    static readonly Dictionary<string, int> ShortcutModifierVk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) {
      { "ctrl", VK_CONTROL }, { "control", VK_CONTROL }, { "controlkey", VK_CONTROL },
      { "shift", VK_SHIFT }, { "shiftkey", VK_SHIFT },
      { "alt", VK_MENU }, { "menu", VK_MENU },
      { "win", VK_LWIN }, { "lwin", VK_LWIN }, { "rwin", VK_LWIN }
    };

    static string GetShortcutPartDisplayName(string part) {
      string trimmed = part.Trim();
      return ShortcutDisplayAliases.TryGetValue(trimmed, out string alias) ? alias : trimmed;
    }

    static bool TryParseOmenKeyShortcut(string shortcut, out List<ushort> modifierKeys, out ushort keyCode) {
      modifierKeys = new List<ushort>();
      keyCode = 0;
      if (string.IsNullOrWhiteSpace(shortcut)) return false;

      foreach (string rawPart in shortcut.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries)) {
        string part = rawPart.Trim();
        if (ShortcutModifierVk.TryGetValue(part, out int modVk)) {
          AddUniqueVirtualKey(modifierKeys, modVk);
          continue;
        }
        if (!Enum.TryParse(part, true, out Keys parsedKey)) return false;
        parsedKey &= Keys.KeyCode;
        if (IsModifierKey(parsedKey) || parsedKey == Keys.None || keyCode != 0) return false;
        keyCode = (ushort)parsedKey;
      }

      return keyCode != 0;
    }

    static void AddUniqueVirtualKey(List<ushort> keys, int keyCode) {
      ushort value = (ushort)keyCode;
      if (!keys.Contains(value)) keys.Add(value);
    }

    static readonly object pipeLifecycleLock = new object();
    static string OmenKeyPipeName = "OmenSuperHubPipe";
    static CancellationTokenSource _pipeCts;
    static NamedPipeServerStream _activePipeServer;
    static System.Threading.Tasks.Task _pipeTask;
    static int _pipeGen;

    static void StartOmenKeyPipe() {
      lock (pipeLifecycleLock) {
        if (monitorClosing || _pipeCts != null) return;
        int gen = Interlocked.Increment(ref _pipeGen);
        var prevTask = _pipeTask;
        var cts = new CancellationTokenSource();
        _pipeCts = cts;
        _pipeTask = System.Threading.Tasks.Task.Run(() => RunOmenKeyPipeLoopAsync(cts, gen, prevTask));
      }
    }

    static void StopOmenKeyPipe() {
      CancellationTokenSource cts;
      NamedPipeServerStream activeServer;
      lock (pipeLifecycleLock) {
        Interlocked.Increment(ref _pipeGen);
        cts = _pipeCts;
        _pipeCts = null;
        activeServer = _activePipeServer;
        _activePipeServer = null;
      }
      Interlocked.Exchange(ref omenKeyPendingToken, 0);
      if (cts != null) {
        try { cts.Cancel(); } catch { }
      }
      if (activeServer != null) {
        try { activeServer.Dispose(); } catch { }
      }
    }

    static async System.Threading.Tasks.Task<string> ReadPipeMessageBoundedAsync(NamedPipeServerStream pipe, CancellationToken token) {
      const int maxBytes = 256;
      const int readTimeoutMs = 2000;
      byte[] buf = new byte[maxBytes];
      int total = 0;
      using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token)) {
        timeoutCts.CancelAfter(readTimeoutMs);
        // .NET Framework 4.8 PipeStream does not override Stream.ReadAsync, so CancellationToken alone
        // cannot abort an in-flight read; actively dispose the pipe when timeout/cancel fires.
        using (timeoutCts.Token.Register(() => { try { pipe.Dispose(); } catch { } })) {
          try {
            while (total < maxBytes) {
              int read = await pipe.ReadAsync(buf, total, maxBytes - total, timeoutCts.Token).ConfigureAwait(false);
              if (read <= 0) break;
              total += read;
              string partial = System.Text.Encoding.UTF8.GetString(buf, 0, total);
              if (partial.IndexOf("OmenKeyTriggered", StringComparison.Ordinal) >= 0) return partial;
            }
          } catch (Exception ex) when ((ex is ObjectDisposedException || ex is IOException || ex is OperationCanceledException)
              && timeoutCts.IsCancellationRequested && !token.IsCancellationRequested) {
            return "";
          }
        }
      }
      return total > 0 ? System.Text.Encoding.UTF8.GetString(buf, 0, total) : "";
    }

    static async System.Threading.Tasks.Task RunOmenKeyPipeLoopAsync(CancellationTokenSource cts, int gen, System.Threading.Tasks.Task prevTask) {
      var token = cts.Token;
      try {
        if (prevTask != null) {
          try { await System.Threading.Tasks.Task.WhenAny(prevTask, System.Threading.Tasks.Task.Delay(1500, token)).ConfigureAwait(false); }
          catch { }
        }
        while (!token.IsCancellationRequested && !monitorClosing && gen == Volatile.Read(ref _pipeGen)) {
          NamedPipeServerStream pipeServer = null;
          try {
            pipeServer = new NamedPipeServerStream(OmenKeyPipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            lock (pipeLifecycleLock) {
              if (token.IsCancellationRequested || gen != Volatile.Read(ref _pipeGen)) {
                pipeServer.Dispose();
                pipeServer = null;
                break;
              }
              _activePipeServer = pipeServer;
            }
            await pipeServer.WaitForConnectionAsync(token).ConfigureAwait(false);
            int capturedActionVer = Volatile.Read(ref omenKeyActionVersion);
            string message = await ReadPipeMessageBoundedAsync(pipeServer, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested && !monitorClosing && gen == Volatile.Read(ref _pipeGen)
                && message != null && message.Contains("OmenKeyTriggered")) {
              long triggerToken = Interlocked.Increment(ref omenKeyTokenSeq);
              if (Interlocked.CompareExchange(ref omenKeyPendingToken, triggerToken, 0) == 0) {
                var ctx = uiContext;
                if (ctx != null) {
                  ctx.Post(_ => {
                    if (gen != Volatile.Read(ref _pipeGen) || monitorClosing) {
                      Interlocked.CompareExchange(ref omenKeyPendingToken, 0, triggerToken);
                      return;
                    }
                    HandleOmenKeyAction(triggerToken, capturedActionVer);
                  }, null);
                } else {
                  Interlocked.CompareExchange(ref omenKeyPendingToken, 0, triggerToken);
                }
              }
            }
          } catch (OperationCanceledException) {
            if (token.IsCancellationRequested || monitorClosing || gen != Volatile.Read(ref _pipeGen)) break;
          } catch (ObjectDisposedException) when (token.IsCancellationRequested || gen != Volatile.Read(ref _pipeGen)) {
            break;
          } catch (Exception ex) {
            if (token.IsCancellationRequested || monitorClosing || gen != Volatile.Read(ref _pipeGen)) break;
            Logger.Error("Pipe error: " + ex.Message);
            try { await System.Threading.Tasks.Task.Delay(500, token).ConfigureAwait(false); } catch { break; }
          } finally {
            lock (pipeLifecycleLock) {
              if (ReferenceEquals(_activePipeServer, pipeServer)) _activePipeServer = null;
            }
            if (pipeServer != null) {
              try { pipeServer.Dispose(); } catch { }
            }
          }
        }
      } finally {
        try { cts.Dispose(); } catch { }
      }
    }
  }
}
