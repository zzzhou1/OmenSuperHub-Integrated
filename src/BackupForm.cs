using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace OmenSuperHub {
  internal sealed class BackupForm : Form {
    const string Filter = "OSH 配置备份 (*.oshbackup)|*.oshbackup";
    static Color Ink => StudioUi.Ink;
    static Color Muted => StudioUi.Muted;
    static Color Accent => StudioUi.Mint;
    static Color Page => StudioUi.Page;
    static Color Surface => StudioUi.Card;
    readonly bool preview;
    readonly Font body, title;
    readonly Label summary;
    readonly Button restore;
    readonly float dpi;
    int Px(int value) => (int)Math.Round(value * dpi);
    JObject selected;

    internal BackupForm(bool preview) {
      StudioUi.CaptionTheme(this);
      SuspendLayout();
      this.preview = preview;
      Text = preview ? "配置备份 · 只读预览" : "配置备份与恢复";
      StartPosition = FormStartPosition.CenterScreen;
      FormBorderStyle = FormBorderStyle.FixedDialog;
      MinimizeBox = MaximizeBox = false;
      BackColor = Page;
      ForeColor = Ink;
      Icon = Properties.Resources.fan;
      dpi = StudioUi.Dpi();
      AutoScaleMode = AutoScaleMode.None;
      ClientSize = new Size(Px(632), Px(514));
      AutoScroll = true;
      AutoScrollMinSize = ClientSize;
      var area = Screen.FromPoint(Cursor.Position).WorkingArea;
      Size = new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
      Font = body = new Font("Microsoft YaHei UI", 9.5f);
      title = new Font(body.FontFamily, 18, FontStyle.Bold);
      AddLabel("备份与恢复",22,12,258,38,Ink).Font=title;
      var badge = new StudioBadge(dpi, preview ? "试用模式 · 仅演练恢复" : "当前 Windows 账户专用");
      badge.SetBounds(Px(350), Px(18), Px(260), Px(28));
      Controls.Add(badge);
      AddLabel("包含五档预设、风扇曲线、浮窗、快捷键和常用偏好。",23,53,590,25,Muted);
      AddLabel("不含外部程序、OMEN 模拟按键、启动任务、设备缓存和监控历史。",23,77,590,25,Muted);
      AddButton("导出当前配置",23,120,183,true).Click+=Export;
      AddButton("选择备份并验证",219,120,185,false).Click+=LoadArchive;
      var card=new StudioCard(dpi){Bounds=new Rectangle(Px(22),Px(175),Px(588),Px(256))};
      Controls.Add(card);
      summary=new Label {Text="",BackColor=Surface,ForeColor=Ink,UseMnemonic=false,
        AutoEllipsis=true,Bounds=new Rectangle(Px(16),Px(10),Px(556),Px(236)),
        TextAlign=ContentAlignment.MiddleLeft};
      summary.Paint+=(s,e)=>{
        if(!string.IsNullOrEmpty(summary.Text))return;
        var g=e.Graphics;StudioUi.Begin(g,dpi);
        StudioUi.Box(g,254,36,48,48,8,StudioUi.Selected,StudioUi.CardStroke);
        StudioUi.Icon(g,"backup",Accent,266,48,24);
        StudioUi.Label(g,"等待选择备份",0,96,556,34,15,Ink,true,StringAlignment.Center);
        StudioUi.Label(g,"选择本机当前账户导出的 .oshbackup 文件",0,142,556,27,13,Muted,false,StringAlignment.Center);
        StudioUi.Label(g,"验证通过后可查看预设、曲线和快捷键摘要",0,168,556,27,13,Muted,false,StringAlignment.Center);
      };
      card.Controls.Add(summary);
      AddLabel(preview?"演练只在临时目录中运行。":"恢复前会自动备份现有设置。",23,449,320,37,Muted);
      restore=AddButton(preview?"演练恢复":"恢复配置…",465,449,144,true);
      restore.Enabled = false;
      restore.Click += Restore;
      var close = AddButton("关闭", 354, 449, 100, false);
      close.DialogResult = DialogResult.Cancel;
      CancelButton = close;
      ResumeLayout(true);
    }

    Label AddLabel(string text, int x, int y, int w, int h, Color color) {
      var label = new Label { Text = text, ForeColor = color, UseMnemonic = false,
        Bounds = new Rectangle(Px(x), Px(y), Px(w), Px(h)), TextAlign = ContentAlignment.MiddleLeft };
      Controls.Add(label);
      return label;
    }

    Button AddButton(string text, int x, int y, int w, bool primary) {
      var button = new StudioButton(dpi,text,null,null){Primary=primary,BackColor=Page,
        Bounds=new Rectangle(Px(x),Px(y),Px(w),Px(36))};
      Controls.Add(button);
      return button;
    }

    void Export(object sender, EventArgs args) {
      using (var save = new SaveFileDialog { Filter = Filter, DefaultExt = "oshbackup", AddExtension = true,
          RestoreDirectory = true, FileName = "OSH-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".oshbackup" }) {
        if (save.ShowDialog(this) != DialogResult.OK) return;
        try {
          SettingsBackup.Export(save.FileName);
          StudioDialog.Show(this, "备份已保存并通过回读校验。\r\n" + save.FileName, Text,
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        } catch (Exception ex) { Error(ex); }
      }
    }

    void LoadArchive(object sender, EventArgs args) {
      using (var open = new OpenFileDialog { Filter = Filter, RestoreDirectory = true, CheckFileExists = true }) {
        if (open.ShowDialog(this) != DialogResult.OK) return;
        restore.Enabled = false;
        selected = null;
        summary.Text = "正在验证备份…";
        try {
          var doc = SettingsBackup.Open(open.FileName);
          summary.Text = Summary(doc);
          selected = doc;
          restore.Enabled = true;
        } catch (Exception ex) {
          summary.Text = "验证未通过，未更改当前配置。";
          Error(ex);
        }
      }
    }

    static string Summary(JObject doc) {
      var created = DateTime.Parse((string)doc["Created"], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
      var settings = doc["Settings"];
      var global = settings["Global"];
      string current = (string)global["CurrentPreset"];
      var text = new StringBuilder("已验证  ·  " + created.ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
        "    当前档  " + ((string)global[current + "Name"] ?? current));
      foreach (string slot in CurveLibrary.Slots) {
        var values = settings[slot];
        string name = (string)global[slot + "Name"] ?? slot;
        if (name.Length > 12) name = name.Substring(0, 11) + "…";
        text.AppendLine().Append(slot.Last()).Append("    ").Append(name);
        if (!values.HasValues) { text.Append("    未设置"); continue; }
        text.Append("    CPU ").Append((string)values["CpuPower"] ?? "默认")
          .Append("    TPP ").Append((string)values["TppPower"] ?? "默认")
          .Append("    GPU 偏移 ").Append((int?)values["GpuCoreOverclock"] >= 0 ?
            "+" + (int)values["GpuCoreOverclock"] + " MHz" : "默认");
      }
      string phase = (string)doc["Files"][PhaseOptions.FileName];
      string curves = (string)doc["Files"][CurveLibrary.FileName];
      int count = curves == null ? 0 : JObject.Parse(curves.TrimStart('\uFEFF'))["Curves"].Count();
      var options = phase == null ? new PhaseOptions() : PhaseOptions.Parse(phase.TrimStart('\uFEFF'));
      text.AppendLine().Append("自定义曲线 ").Append(count).Append(" 条    风扇模板 3 份    全局快捷键 ")
        .Append(options.Hotkeys.Enabled ? "开启" : "关闭");
      if (phase == null || curves == null) text.AppendLine().Append("缺少的配置文件将恢复为默认值。");
      var lowCurves = FindLowRpmLegacyCurves(doc["Files"] as JObject);
      if (lowCurves.Count > 0) {
        string list = lowCurves.Count <= 3
          ? string.Join("、", lowCurves)
          : string.Join("、", lowCurves.Take(3)) + $" 等 {lowCurves.Count} 条";
        text.AppendLine().Append("注意：含低于 ").Append(FanCurveProfile.MinHighTempFanRpm)
          .Append(" RPM 的旧版曲线（").Append(list).Append("），恢复后将回退安全默认曲线，需调高最高温转速方可启用。");
      }
      return text.ToString();
    }

    static List<string> FindLowRpmLegacyCurves(JObject files) {
      var low = new List<string>();
      if (files == null) return low;
      var templates = new[] {
        Tuple.Create("silent.txt", "静音模板(silent.txt)"),
        Tuple.Create("cool.txt", "降温模板(cool.txt)"),
        Tuple.Create("custom.txt", "原自定义(custom.txt)")
      };
      foreach (var item in templates) {
        string raw = (string)files[item.Item1];
        if (string.IsNullOrWhiteSpace(raw)) continue;
        try {
          var prof = FanCurveProfile.ParseText(raw.TrimStart('\uFEFF'), out _);
          if (!FanCurveProfile.IsSafeCurvePoints(prof.CpuPoints, out _) ||
              !FanCurveProfile.IsSafeCurvePoints(prof.GpuPoints, out _)) {
            low.Add(item.Item2);
          }
        } catch { }
      }
      string curvesJson = (string)files[CurveLibrary.FileName];
      if (!string.IsNullOrWhiteSpace(curvesJson)) {
        try {
          var curves = JObject.Parse(curvesJson.TrimStart('\uFEFF'))["Curves"] as JArray;
          if (curves != null) {
            foreach (var c in curves) {
              string name = (string)c["Name"] ?? (string)c["Id"] ?? "未命名曲线";
              if (IsLowRpmPairArray(c["Cpu"] as JArray) || IsLowRpmPairArray(c["Gpu"] as JArray))
                low.Add("曲线「" + name + "」");
            }
          }
        } catch { }
      }
      return low;
    }

    static bool IsLowRpmPairArray(JArray pts) {
      if (pts == null || pts.Count == 0) return false;
      int maxTemp = int.MinValue, speedAtMax = 0;
      foreach (var p in pts) {
        var arr = p as JArray;
        if (arr == null || arr.Count != 2) continue;
        int t = (int)arr[0], s = (int)arr[1];
        if (t > maxTemp) { maxTemp = t; speedAtMax = s; }
      }
      return maxTemp != int.MinValue && speedAtMax < FanCurveProfile.MinHighTempFanRpm;
    }

    void Restore(object sender, EventArgs args) {
      if (selected == null) return;
      try {
        if (preview) {
          SettingsBackup.Rehearse(selected);
          StudioDialog.Show(this, "隔离演练通过。已核对预设和配置文件，未更改现用配置。", Text,
            MessageBoxButtons.OK, MessageBoxIcon.Information);
          return;
        }
        if (StudioDialog.Show(this, Summary(selected) + "\r\n\r\n恢复前会将当前设置自动备份到\r\n" +
            SettingsBackup.BackupFolder + "\r\n\r\n恢复后将重新启动 OSH，应用所选档位的功耗、频率和风扇设置。确定恢复？", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SettingsBackup.Restore(selected);
        DialogResult = DialogResult.OK;
      } catch (Exception ex) { Error(ex); }
    }

    void Error(Exception ex) => StudioDialog.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    protected override void Dispose(bool disposing) {
      base.Dispose(disposing);
      if (disposing) { title?.Dispose(); body?.Dispose(); }
    }
  }
}
