using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal sealed class HotkeySettings {
    public bool Enabled { get; set; }
    public Dictionary<string,string> Bindings { get; set; } = new Dictionary<string,string> {
      { "next", "Ctrl+Alt+N" }, { "PresetCustom1", "Ctrl+Alt+1" },
      { "PresetCustom2", "Ctrl+Alt+2" }, { "PresetCustom3", "Ctrl+Alt+3" },
      { "PresetCustom4", "Ctrl+Alt+4" }, { "PresetCustom5", "Ctrl+Alt+5" },
      { "toggle", "Ctrl+Alt+O" }, { "history", "Ctrl+Alt+H" }
    };
  }

  // Owned by the UI thread. No native handle is needed while the feature is unused.
  internal sealed class PhaseHotkeys : NativeWindow, IDisposable {
    const int WmHotkey = 0x0312;
    const uint ModNoRepeat = 0x4000;
    static readonly string[] Commands = {
      "next", "PresetCustom1", "PresetCustom2", "PresetCustom3", "PresetCustom4", "PresetCustom5",
      "toggle", "history"
    };
    static readonly string[] Labels = {
      "下一预设", "办公", "日常", "游戏", "续航", "性能", "显示或隐藏浮窗", "打开硬件历史"
    };
    [ThreadStatic] static Editor editor;
    readonly Action<string> invoke;
    readonly Func<int,uint,uint,int> register;
    readonly Action<int> unregister;
    Dictionary<int,string> active = new Dictionary<int,string>();
    bool disposed;
    internal int ActiveCount => active.Count;
    internal string LastError { get; private set; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr window, int id);

    internal PhaseHotkeys(Action<string> invoke) {
      this.invoke = invoke;
      register = Register;
      unregister = id => UnregisterHotKey(Handle, id);
    }

    internal PhaseHotkeys(Action<string> invoke, Func<int,uint,uint,int> add, Action<int> remove) {
      this.invoke = invoke;
      register = add;
      unregister = remove;
    }

    int Register(int id, uint modifiers, uint key) {
#if PREVIEW
      return 5;
#else
      if (Handle == IntPtr.Zero) CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
      if (RegisterHotKey(Handle, id, modifiers, key)) return 0;
      int error = Marshal.GetLastWin32Error();
      return error == 0 ? -1 : error;
#endif
    }

    // A combination has a stable ID, even when two commands swap keys.
    // High byte = MOD_ALT / MOD_CONTROL / MOD_SHIFT, low byte = virtual key.
    static int Chord(Keys keys) {
      int key = (int)(keys & Keys.KeyCode);
      if (!(key >= 'A' && key <= 'Z' || key >= '0' && key <= '9' ||
            key >= (int)Keys.F1 && key <= (int)Keys.F11)) return 0;
      int mods = ((keys & Keys.Alt) != 0 ? 1 : 0) | ((keys & Keys.Control) != 0 ? 2 : 0);
      if (mods == 0) return 0;
      return key | mods << 8 | ((keys & Keys.Shift) != 0 ? 0x400 : 0);
    }

    static string Format(int id) {
      int key = id & 255;
      return ((id & 0x200) != 0 ? "Ctrl+" : "") + ((id & 0x100) != 0 ? "Alt+" : "") +
        ((id & 0x400) != 0 ? "Shift+" : "") +
        (key >= (int)Keys.F1 ? ((Keys)key).ToString() : ((char)key).ToString());
    }

    static int Parse(string value) {
      if (string.IsNullOrEmpty(value) || value.Length > 20) return 0;
      var keys = Keys.None;
      foreach (string part in value.Split('+')) {
        if (part == "Ctrl") keys |= Keys.Control;
        else if (part == "Alt") keys |= Keys.Alt;
        else if (part == "Shift") keys |= Keys.Shift;
        else if (part.Length == 1) keys |= (Keys)part[0];
        else if (part.StartsWith("F", StringComparison.Ordinal) &&
                 int.TryParse(part.Substring(1), out int f) && f >= 1 && f <= 11)
          keys |= (Keys)((int)Keys.F1 + f - 1);
        else return 0;
      }
      int id = Chord(keys);
      return id != 0 && Format(id) == value ? id : 0;
    }

    static Dictionary<int,string> Map(HotkeySettings settings) {
      var map = new Dictionary<int,string>();
      var bindings = settings?.Bindings;
      if (bindings == null || bindings.Count != Commands.Length)
        throw new InvalidDataException("快捷键配置不完整，请恢复推荐组合。");
      foreach (string command in Commands) {
        if (!bindings.TryGetValue(command, out string value))
          throw new InvalidDataException("缺少快捷键配置：" + command);
        if (value == "") continue;
        int id = Parse(value);
        if (id == 0) throw new InvalidDataException("快捷键格式无效：" + command);
        if (map.ContainsKey(id)) throw new InvalidDataException(value + " 已分配给多个操作，请更换组合。");
        map.Add(id, command);
      }
      return map;
    }

    internal static void Validate(HotkeySettings settings) { Map(settings); }

    internal bool TryApply(HotkeySettings settings, out string error) {
      return TryApplyAndSave(settings, null, out error);
    }

    internal bool TryApplyAndSave(HotkeySettings settings, Func<string> persist, out string error) {
      if (disposed) { error = "快捷键服务已关闭。"; return false; }
      var added = new List<int>();
      try {
        var next = Map(settings);
        if (!settings.Enabled) next.Clear();
        foreach (int id in next.Keys) {
          if (active.ContainsKey(id)) continue;
          int code = register(id, (uint)(id >> 8) | ModNoRepeat, (uint)(id & 255));
          if (code != 0) {
            error = Format(id) + (code == 1409 ? " 已被占用" : " 无法注册（错误 " + code + "）") +
              "，请更换组合或停用此项。原设置已保留。";
            LastError = error;
            return false;
          }
          added.Add(id);
        }
        error = persist?.Invoke();
        if (error != null) { LastError = error; return false; }
        var previous = active;
        active = next;
        added.Clear();
        LastError = null;
        foreach (int id in previous.Keys) if (!active.ContainsKey(id)) unregister(id);
        return true;
      } catch (Exception ex) {
        error = ex.Message;
        LastError = error;
        return false;
      } finally {
        foreach (int id in added) unregister(id);
      }
    }

    internal void Dispatch(int id) {
      if (disposed || !active.TryGetValue(id, out string command)) return;
      // Windows routes already registered combinations here, even during recording.
      if (editor == null) invoke(command);
      else if (editor.ContainsFocus) editor.Input(id);
    }

    protected override void WndProc(ref Message m) {
      if (m.Msg == WmHotkey) {
        Dispatch(unchecked((int)m.WParam.ToInt64()));
        return;
      }
      base.WndProc(ref m);
    }

    public void Dispose() {
      if (disposed) return;
      disposed = true;
      foreach (int id in active.Keys) unregister(id);
      active.Clear();
      if (Handle != IntPtr.Zero) DestroyHandle();
    }

    internal static bool Edit(IWin32Window owner, HotkeySettings settings,
        Dictionary<string,string> presetNames, bool preview, Func<HotkeySettings,string> save) {
      if (editor != null) { editor.Activate(); return false; }
      using (var dialog = new Editor(settings, presetNames, preview, save)) {
        editor = dialog;
        try { return dialog.ShowDialog(owner) == DialogResult.OK; }
        finally { editor = null; }
      }
    }

    sealed class Editor : Form {
      static Color Page => StudioUi.Page;
      static Color Ink => StudioUi.Ink;
      static Color Muted => StudioUi.Muted;
      static Color Accent => StudioUi.Mint;
      static Color Warning => StudioUi.Warn;
      readonly Font body = new Font("Microsoft YaHei UI", 9.5f);
      readonly Font heading = new Font("Microsoft YaHei UI", 18, FontStyle.Bold);
      readonly CheckBox enabled;
      readonly StudioCard commandsCard;
      readonly Button[] clearKeys=new Button[Commands.Length];
      readonly Button[] record = new Button[Commands.Length];
      readonly string[] captions = (string[])Labels.Clone();
      readonly Label feedback = new Label { AutoEllipsis = true, UseMnemonic = false };
      readonly float dpi;
      readonly HotkeySettings draft;
      int recording = -1;

      internal Editor(HotkeySettings settings, Dictionary<string,string> names, bool preview,
          Func<HotkeySettings,string> save) {
        draft = new HotkeySettings { Enabled = settings.Enabled,
          Bindings = new Dictionary<string,string>(settings.Bindings) };
        StudioUi.CaptionTheme(this);
        dpi = StudioUi.Dpi();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowIcon = false;
        StartPosition = FormStartPosition.CenterScreen;
        Text = preview ? "快捷键 · 仅试用" : "全局快捷键";
        BackColor = Page; ForeColor = Ink; Font = body;
        ClientSize = new Size(Px(588), Px(620));
        AutoScroll = true;
        AutoScrollMinSize = ClientSize;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(Width,area.Width), Math.Min(Height,area.Height));
        Place(new Label { Text = "全局快捷键", Font = heading }, 22, 14, 260, 36);
        enabled=new StudioToggle(dpi){Checked=draft.Enabled,Text=preview?"模拟启用":"启用快捷键"};
        Place(enabled, 436, 16, 133, 32);
        Place(new Label { Text = preview ? "试按组合键可查看对应操作。试用期间不会注册系统热键。" :
          "编辑期间只显示试按结果，保存并启用后可在其他应用中使用。", ForeColor = Muted },
          22, 53, 544, 27);
        commandsCard=new StudioCard(dpi);
        commandsCard.Paint+=(s,e)=>{
          var st=e.Graphics.Save();StudioUi.Begin(e.Graphics,dpi);
          using(var p=new Pen(StudioUi.Divider,StudioUi.Hair(e.Graphics))) e.Graphics.DrawLine(p,18,39,530,39);
          e.Graphics.Restore(st);
        };
        Place(commandsCard,20,95,548,400);
        Place(new Label{Text="操作",ForeColor=Muted},18,10,140,28,true);
        var keyHeader = new Label{Text="按键组合",ForeColor=Muted};
        Place(keyHeader,234,10,192,28,true);
        keyHeader.TextAlign=ContentAlignment.MiddleCenter;
        for (int i = 0; i < Commands.Length; i++) {
          int index = i, y = 46 + i * 43;
          string command = Commands[i];
          if (i >= 1 && i <= 5) {
            if (names != null && names.TryGetValue(command, out string name) && !string.IsNullOrWhiteSpace(name))
              captions[i] = name;
            captions[i] = "预设 " + i + "  ·  " + captions[i];
          }
          Place(new Label { Text = captions[i], AutoEllipsis = true, UseMnemonic = false }, 18, y, 200, 33,true);
          var rec = MakeButton("", 234, y, 192,true);
          ((StudioButton)rec).Keycaps = true;
          record[i] = rec;
          record[i].AccessibleName = captions[i] + " 快捷键";
          record[i].Click += (s,e) => Record(recording == index ? -1 : index);
          record[i].Leave += (s,e) => { if (recording == index) Record(-1); };
          var clear = clearKeys[i] = MakeButton("停用", 441, y, 88,true);
          clear.AccessibleName = "停用 " + captions[i];
          clear.Click += (s,e) => { draft.Bindings[command] = ""; Record(-1); };
        }
        Place(feedback, 22, 501, 546, 47);
        MakeButton("恢复推荐组合", 22, 563, 140).Click += (s,e) => {
          draft.Bindings = new HotkeySettings().Bindings;
          Record(-1);
        };
        var cancel = MakeButton("取消", 344, 563, 92);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        var ok = MakeButton(preview ? "应用到试用" : "保存设置", 446, 563, 120);
        ((StudioButton)ok).Primary=true;
        ok.Click += (s,e) => {
          draft.Enabled = enabled.Checked;
          try {
            PhaseHotkeys.Validate(draft);
            string error = save(draft);
            if (error == null) DialogResult = DialogResult.OK;
            else Status(error, Warning);
          } catch (Exception ex) { Status(ex.Message, Warning); }
        };
        Record(-1);
      }

      int Px(int value) => (int)Math.Round(value * dpi);

      void Place(Control c,int x,int y,int w,int h,bool inCard=false) {
        if(c is Label label)label.TextAlign=ContentAlignment.MiddleLeft;
        c.SetBounds(Px(x),Px(y),Px(w),Px(h));
        if(inCard){c.BackColor=StudioUi.Card;commandsCard.Controls.Add(c);}
        else Controls.Add(c);
      }
      Button MakeButton(string text,int x,int y,int width,bool inCard=false) {
        var b=new StudioButton(dpi,text,null,null);
        Place(b,x,y,width,35,inCard);
        return b;
      }

      void Status(string text, Color color) { feedback.Text = text; feedback.ForeColor = color; }

      void Record(int index) {
        recording = index;
        for (int i = 0; i < record.Length; i++) {
          string value = draft.Bindings[Commands[i]];
          record[i].Text = i == index ? "请按组合键…" : value == "" ? "已停用" : value;
          ((StudioButton)record[i]).Active=i==index;
          record[i].Invalidate();
          clearKeys[i].Enabled=value!="";
        }
        Status(index < 0 ? "点击组合键即可修改。直接按下已分配的组合键可模拟操作。" :
          "请按 Ctrl 或 Alt 加字母、数字或 F1–F11，可加 Shift。按 Esc 取消。", Muted);
      }

      internal void Input(int id) {
        string key = Format(id);
        int assigned = Array.FindIndex(Commands, command => draft.Bindings[command] == key);
        if (recording < 0) {
          if (assigned >= 0) Status("模拟操作  ·  " + captions[assigned] + "    " + key, Accent);
          else Status(key + " 尚未分配操作。", Muted);
        } else if (assigned >= 0 && assigned != recording) {
          Status(key + " 已用于“" + captions[assigned] + "”，请换一组键或先停用原操作。", Warning);
        } else {
          draft.Bindings[Commands[recording]] = key;
          Record(-1);
        }
      }

      protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
        int id = Chord(keyData);
        if (id != 0) { Input(id); return true; }
        if (recording >= 0 && keyData == Keys.Escape) { Record(-1); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
      }

      protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        if (disposing) { heading.Dispose(); body.Dispose(); }
      }
    }
  }
}
