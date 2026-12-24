using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal sealed class LayoutEditor : Form {
    const string Global = "global";
    static Color Page => StudioUi.Page;
    static Color Ink => StudioUi.Ink;
    static Color Muted => StudioUi.Muted;
    static Color Accent => StudioUi.Mint;
    static Color Surface => StudioUi.Card;
    static readonly Color Dark = StudioUi.Hex(0x1B2638), Light = StudioUi.Hex(0xDCEAF8);
    static readonly string[] Flows = { "row", "wrap", "column" };
    readonly Dictionary<string,OverlayLayout> drafts;
    readonly Func<Dictionary<string,OverlayLayout>,string> save;
    readonly MonitorSample[] samples;
    readonly Dictionary<string,string> presetNames;
    readonly Font body, title, strong, section;
    readonly float dpi;
    readonly PreviewPane pane;
    readonly ModuleList fields;
    readonly StudioButton undo,redo,paste;
    readonly StudioButton[] templates=new StudioButton[4];
    readonly List<KeyValuePair<string,StudioButton>> swatches=new List<KeyValuePair<string,StudioButton>>();
    readonly List<Revision> past=new List<Revision>(), future=new List<Revision>();
    readonly Timer liveTimer=new Timer { Interval=1000 };
    readonly string defaultNotice;
    OverlayLayout copied;
    bool gesture,recorded;
    int sampleSize;
    internal void UseTextSize(int value) {
      sampleSize=Math.Min(72,Math.Max(24,value));
      RefreshPreview();
    }
    static readonly string[][] Sets={
      new[] { "cpuTemp","cpuPower","gpuTemp","gpuPower","ram" },
      new[] { "cpuTemp","cpuPower","cpuClock","fan","gpuTemp","gpuPower","gpuClock","ram" },
      new[] { "cpuTemp","gpuTemp","ram" }, OverlayLayout.Fields.Keys.ToArray()
    };
    readonly StudioChoice slot, flow, typeface;
    readonly CheckBox custom, dark;
    readonly StudioSlider gap, opacity, outline, warm, hot;
    readonly Button inherit, up, down, tint, reset, apply;
    readonly Label status, count, notice;
    OverlayLayout layout;
    int scene;
    bool loading;
    string Target => (string)slot.SelectedItem;

    internal LayoutEditor(Dictionary<string,OverlayLayout> layouts, Dictionary<string,string> names,
        string currentPreset, MonitorSample sample, bool preview, Func<Dictionary<string,OverlayLayout>,string> save) {
      this.save = save;
      StudioUi.CaptionTheme(this);
      sampleSize=44;
      drafts = new Dictionary<string,OverlayLayout>(layouts);
      presetNames = names;
      if (!drafts.ContainsKey(Global)) drafts[Global] = new OverlayLayout();
      samples = new[] {
        sample ?? new MonitorSample { CpuTemp=64, GpuTemp=51, CpuPower=45, GpuPower=30, Ram=66,
          CpuClock=3650, GpuClock=1530, FanRpm=2400, Preset="日常" },
        new MonitorSample { CpuTemp=97, GpuTemp=81, CpuPower=115, GpuPower=140, Ram=92,
          CpuClock=5100, GpuClock=2520, FanRpm=5200, Preset="游戏" },
        new MonitorSample { CpuTemp=49, CpuPower=8, CpuClock=1800, Ram=42, Preset="办公" }
      };
      dpi = StudioUi.Dpi();
      pane = new PreviewPane(dpi);
      AutoScaleMode = AutoScaleMode.None;
      StartPosition = FormStartPosition.CenterScreen;
      FormBorderStyle = FormBorderStyle.FixedDialog;
      MaximizeBox = MinimizeBox = false;
      Icon = Properties.Resources.fan;
      Text = preview ? "浮窗排版 · 仅试用" : "浮窗排版";
      Font = body = StudioUi.MakeUiFont(StudioUi.FontBody, dpi);
      strong = StudioUi.MakeUiFont(StudioUi.FontBody, dpi, true);
      section = StudioUi.MakeUiFont(StudioUi.FontCardTitle, dpi, true);
      title = StudioUi.MakeUiFont(StudioUi.FontTitle, dpi, true);
      BackColor = Page;
      ForeColor = Ink;
      DoubleBuffered = true;
      ClientSize = new Size(Px(942),Px(690));
      AutoScroll = true;
      AutoScrollMinSize = ClientSize;
      HandleCreated += (s,e) => StudioUi.ApplyScrollTheme(this);
      var area = Screen.FromPoint(Cursor.Position).WorkingArea;
      Size = new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
      Caption("浮窗编辑",22,11,128,40,title);
      slot=Choices("应用到",151,16,178,names.Keys.ToArray());
      slot.Display=key=>names[key]+(key==currentPreset?"   ·   当前":"");
      inherit=ActionButton("沿用通用",339,14,96,UseGlobal);
      custom=Toggle("自定义排版",454,14,144);
      undo=ActionButton("撤销",619,14,74,()=>Navigate(past,future));undo.Glyph="undo";
      redo=ActionButton("重做",697,14,74,()=>Navigate(future,past));redo.Glyph="redo";
      ActionButton("复制",775,14,70,CopyLayout);
      paste=ActionButton("粘贴",849,14,71,PasteLayout);paste.Enabled=false;
      pane.BackColor=StudioUi.IsLight?Light:Dark;
      pane.AccessibleName="浮窗预览";
      Place(pane,22,63,898,120);
      status=Caption("",22,191,517,33);status.ForeColor=Muted;
      var load=Choices("预览读数",563,191,112,"日常示例","高温示例","缺失示例","实时读数");
      load.SelectedIndex=0;
      load.SelectedIndexChanged+=(s,e)=>{
        scene=load.SelectedIndex;
        liveTimer.Enabled=scene==3;
        RefreshPreview();
      };
      liveTimer.Tick+=(s,e)=>{if(Visible && WindowState!=FormWindowState.Minimized)RefreshPreview();};
      var background=ActionButton(pane.BackColor==Dark?"浅色背景":"深色背景",684,191,112,()=>pane.BackColor=pane.BackColor==Dark?Light:Dark);
      background.Click+=(s,e)=>background.Text=pane.BackColor==Dark?"浅色背景":"深色背景";
      var zoom=ActionButton("原始尺寸",805,191,115,()=>pane.Fit=!pane.Fit);
      zoom.Click+=(s,e)=>zoom.Text=pane.Fit?"原始尺寸":"适应窗口";

      count=Caption("",36,251,134,34,section);
      up=ActionButton("上移",178,252,60,()=>MoveField(-1));
      down=ActionButton("下移",244,252,60,()=>MoveField(1));
      fields=new ModuleList(dpi){AccessibleName="显示字段及顺序",MoveSelected=MoveField};
      Place(fields,32,291,275,303);
      Caption("拖动排序  ·  单击开关显示",39,590,270,27).ForeColor=Muted;

      Caption("快速布局",354,250,97,34,section);
      string[] titles={"日常横排","游戏双行","精简竖排","全部双行"};
      for(int i=0;i<4;i++){
        int index=i;
        templates[i]=ActionButton(titles[i],451+i*114,251,108,()=>UseTemplate(index));
      }
      Caption("排列",354,299,64,31);
      flow=Choices("排列",422,300,143,"横排","双行","竖排");
      Caption("字体",630,299,62,31);
      typeface=Choices("字体",697,300,203,"Segoe UI","Consolas","Microsoft YaHei UI");
      Caption("间距",354,347,65,30);gap=Number("间距",419,347,147,3,20);
      Caption("不透明度",630,347,76,30);opacity=Number("不透明度",709,347,191,35,100,"%");
      Caption("描边",354,390,65,30);outline=Number("描边",419,390,147,0,3);
      dark=Toggle("深色文字",635,389,152);
      Caption("标签色",354,436,66,32);
      tint=ActionButton("",420,436,116,PickColor);tint.AccessibleName="选择标签颜色";
      var colors=new[]{"#83F7D7","#87C8FF","#C2AEFF","#F2A3CF","#FFC670","#FFFFFF"};
      int ix=0;
      foreach(var code in colors){
        var swatch=ActionButton("",562+ix++*55,436,41,()=>SetAccent(code));
        swatch.Swatch=ColorTranslator.FromHtml(code);swatch.AccessibleName="标签色 "+code;
        swatches.Add(new KeyValuePair<string,StudioButton>(code,swatch));
      }
      Caption("温度变色",354,492,96,34,section);
      Caption("仅影响温度文字，不改变风扇控制。",460,492,392,34).ForeColor=Muted;
      Caption("预警",354,541,54,32).ForeColor=StudioUi.Warn;
      warm=Number("预警温度",410,541,189,40,95,"°C",()=>StudioUi.Warn);
      Caption("高温",630,541,49,32).ForeColor=StudioUi.Danger;
      hot=Number("高温温度",688,541,212,45,105,"°C",()=>StudioUi.Danger);
      Caption("滑动设置数值，方向键可微调。",354,583,510,31).ForeColor=Muted;
      Group(22,238,297,388);
      Group(333,238,587,388);
      reset=ActionButton("恢复默认排版",22,641,131,RestoreDefault);
      defaultNotice=preview?"仅本次试用生效，关闭控制中心后清除。":"应用所有更改的预设布局。";
      notice=Caption(defaultNotice,173,632,503,50);
      notice.ForeColor=Muted;
      var cancel=ActionButton("取消",686,641,99,Close);
      cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
      var primary=ActionButton(preview?"应用到试用":"保存排版",795,641,125,Save);
      primary.Primary=true;apply=primary;AcceptButton=apply;

      slot.SelectedIndexChanged += (s,e) => LoadTarget();
      fields.SelectedIndexChanged += (s,e) => UpdateMoves();
      fields.ItemCheck += CheckField;
      custom.CheckedChanged += (s,e) => { if (!loading) Commit(custom.Checked); };
      dark.CheckedChanged += Edit;
      flow.SelectedIndexChanged += Edit;
      typeface.SelectedIndexChanged += Edit;
      foreach (var number in new[] { gap, opacity, outline, warm, hot }) number.ValueChanged += Edit;
      slot.SelectedItem = currentPreset != null && names.ContainsKey(currentPreset) ? currentPreset : Global;
    }

    int Px(int n) => (int)Math.Round(n*dpi);
    T Place<T>(T c,int x,int y,int w,int h) where T : Control {
      c.SetBounds(Px(x),Px(y),Px(w),Px(h));
      Controls.Add(c);
      return c;
    }
    Label Caption(string text,int x,int y,int w,int h,Font font=null) =>
      Place(new Label { Text=text, Font=font ?? body, UseMnemonic=false, AutoEllipsis=true,
        TextAlign=ContentAlignment.MiddleLeft },x,y,w,h);
    void Group(int x,int y,int width,int height){
      var panel=new Panel{Bounds=new Rectangle(Px(x),Px(y),Px(width),Px(height)),BackColor=Page};
      panel.Paint+=(s,e)=>{
        StudioUi.Begin(e.Graphics,dpi);
        StudioUi.FluentCard(e.Graphics,1,1,width-2,height-2,8);
      };
      var children=Controls.Cast<Control>().Where(c=>panel.Bounds.Contains(c.Bounds)).ToArray();
      Controls.Add(panel);
      foreach(var child in children){
        child.Location=new Point(child.Left-panel.Left,child.Top-panel.Top);
        child.BackColor=Surface;panel.Controls.Add(child);
      }
    }
    StudioButton ActionButton(string text,int x,int y,int w,Action action) =>
      Place(new StudioButton(dpi,text,null,action),x,y,w,32);
    CheckBox Toggle(string text,int x,int y,int w) =>
      Place(new StudioToggle(dpi){Text=text},x,y,w,32);
    StudioSlider Number(string name,int x,int y,int width,int min,int max,string suffix="",Func<Color> color=null){
      var slider=Place(new StudioSlider(dpi,min,max,suffix,color??(()=>StudioUi.Mint)){AccessibleName=name},x,y,width,30);
      slider.BeginGesture+=()=>{gesture=true;recorded=false;};
      slider.EndGesture+=()=>gesture=false;
      slider.Cancelled+=CancelSliderEdit;
      return slider;
    }
    StudioChoice Choices(string name,int x,int y,int width,params string[] values) =>
      Place(new StudioChoice(dpi,values){AccessibleName=name},x,y,width,31);

    sealed class Revision {
      internal string Key;
      internal OverlayLayout Value;
    }
    Revision Snapshot(string key) => new Revision {Key=key,Value=drafts.TryGetValue(key,out var v)?v.Clone():null};
    void Remember(){
      if(gesture && recorded)return;
      recorded=true;
      if(past.Count==60)past.RemoveAt(0);
      past.Add(Snapshot(Target));future.Clear();
    }
    void CancelSliderEdit(){
      if(!recorded || past.Count==0)return;
      var prev=past[past.Count-1];
      past.RemoveAt(past.Count-1);
      recorded=false;
      if(prev.Value==null)drafts.Remove(prev.Key);else drafts[prev.Key]=prev.Value;
      if(Target==prev.Key)LoadTarget();else slot.SelectedItem=prev.Key;
    }
    bool AnySliderDragging() =>
      (gap!=null && gap.IsDragging) || (opacity!=null && opacity.IsDragging) ||
      (outline!=null && outline.IsDragging) || (warm!=null && warm.IsDragging) ||
      (hot!=null && hot.IsDragging);
    void CancelActiveSliders(){
      gap?.CancelActiveGesture();
      opacity?.CancelActiveGesture();
      outline?.CancelActiveGesture();
      warm?.CancelActiveGesture();
      hot?.CancelActiveGesture();
      gesture=false;
      recorded=false;
    }
    void Navigate(List<Revision> source,List<Revision> destination){
      if(source.Count==0)return;
      recorded=false;
      var edit=source.Last();source.RemoveAt(source.Count-1);
      destination.Add(Snapshot(edit.Key));
      if(edit.Value==null)drafts.Remove(edit.Key);else drafts[edit.Key]=edit.Value;
      if(Target==edit.Key)LoadTarget();else slot.SelectedItem=edit.Key;
    }
    void CopyLayout(){
      copied=layout.Clone();paste.Enabled=true;
      notice.Text="已复制布局。选择其他预设后点粘贴，或按 Ctrl + V。";
    }
    void PasteLayout(){
      if(copied==null)return;
      Remember();drafts[Target]=copied.Clone();LoadTarget();
      notice.Text="已粘贴到"+presetNames[Target]+"，可撤销。";
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keys) {
      if(keys==(Keys.Control|Keys.Z)) {
        if(AnySliderDragging()){CancelActiveSliders();return true;}
        Navigate(past,future);
      } else if(keys==(Keys.Control|Keys.Y)) {
        if(AnySliderDragging())CancelActiveSliders();
        Navigate(future,past);
      } else if(keys==(Keys.Control|Keys.C)) {
        CopyLayout();
      } else if(keys==(Keys.Control|Keys.V)) {
        if(AnySliderDragging())CancelActiveSliders();
        PasteLayout();
      } else return base.ProcessCmdKey(ref msg,keys);
      return true;
    }

    // Merely looking at a preset must not pin a copy of the global layout to it.
    void LoadTarget() {
      if (Target == null) return;
      notice.Text=defaultNotice;notice.ForeColor=Muted;
      layout = (drafts.TryGetValue(Target,out var own) ? own : drafts[Global]).Clone();
      loading = true;
      fields.BeginUpdate();
      try {
        custom.Checked = layout.Enabled;
        fields.ClearRows();
        foreach (string key in layout.Items) fields.AddRow(key,true);
        foreach (string key in OverlayLayout.Fields.Keys.Except(layout.Items)) fields.AddRow(key,false);
        fields.SelectedIndex = 0;
        flow.SelectedIndex = Array.IndexOf(Flows,layout.Flow);
        typeface.SelectedItem = layout.Font;
        gap.Value = layout.Gap;
        opacity.Value = layout.Opacity;
        outline.Value = layout.Outline;
        warm.Value = layout.Warm;
        hot.Value = layout.Hot;
        dark.Checked = layout.Dark;
      } finally {
        fields.EndUpdate();
        loading = false;
      }
      RefreshPreview();
    }

    void UseGlobal() {
      if (Target == Global) return;
      Remember();drafts.Remove(Target);
      LoadTarget();
    }
    void RestoreDefault() {
      Remember();drafts[Target] = new OverlayLayout();
      LoadTarget();
    }
    void UseTemplate(int index) {
      Remember();
      layout.Items.Clear();
      layout.Items.AddRange(Sets[index]);
      layout.Flow = index == 0 ? "row" : index == 2 ? "column" : "wrap";
      layout.Enabled = true;
      drafts[Target] = layout.Clone();
      LoadTarget();
    }

    void UpdateMoves() {
      up.Enabled = fields.SelectedIndex > 0;
      down.Enabled = fields.SelectedIndex >= 0 && fields.SelectedIndex < fields.Items.Count-1;
    }
    void MoveField(int delta) {
      int from = fields.SelectedIndex, to = from + delta;
      if (from < 0 || to < 0 || to >= fields.Items.Count) return;
      loading = true;
      fields.BeginUpdate();
      try {
        var key = fields.Items[from];
        bool visible = fields.GetItemChecked(from);
        fields.Items.RemoveAt(from);
        fields.Items.Insert(to,key);
        fields.SetItemChecked(to,visible);
        fields.SelectedIndex = to;
      } finally {
        fields.EndUpdate();
        loading = false;
      }
      Commit(true);
    }
    void CheckField(object sender,ItemCheckEventArgs e) {
      if (loading) return;
      if (e.NewValue == CheckState.Unchecked && fields.CheckedCount == 1) {
        e.NewValue = e.CurrentValue;
        status.Text = "请至少保留一个显示字段。";
        return;
      }
      Commit(true,e);
    }
    void Edit(object sender,EventArgs e) {
      if (loading) return;
      if (warm.Value >= hot.Value) {
        if (sender == warm) hot.Value = warm.Value+1;
        else warm.Value = hot.Value-1;
        return;
      }
      Commit(true);
    }
    void PickColor() {
      using (var dialog = new ColorDialog { FullOpen=true, Color=ColorTranslator.FromHtml(layout.Accent) }) {
        if (dialog.ShowDialog(this) == DialogResult.OK)
          SetAccent("#" + (dialog.Color.ToArgb() & 0xFFFFFF).ToString("X6"));
      }
    }
    void SetAccent(string code) {
      layout.Accent = code;
      Commit(true);
    }

    void Commit(bool enabled,ItemCheckEventArgs change=null) {
      Remember();
      loading = true;
      try {
        custom.Checked = layout.Enabled = enabled;
        layout.Items.Clear();
        // ItemCheck runs before CheckedItems reflects the click.
        for (int i=0; i<fields.Items.Count; i++) {
          bool visible = change != null && change.Index == i
            ? change.NewValue == CheckState.Checked : fields.GetItemChecked(i);
          if (visible) layout.Items.Add((string)fields.Items[i]);
        }
        layout.Flow = Flows[flow.SelectedIndex];
        layout.Font = (string)typeface.SelectedItem;
        layout.Gap = (int)gap.Value;
        layout.Opacity = (int)opacity.Value;
        layout.Outline = (int)outline.Value;
        layout.Warm = (int)warm.Value;
        layout.Hot = (int)hot.Value;
        layout.Dark = dark.Checked;
        drafts[Target] = layout.Clone();
      } finally {
        loading = false;
      }
      RefreshPreview();
    }

    void RefreshPreview() {
      inherit.Enabled = Target != Global && drafts.ContainsKey(Target);
      count.Text = "显示字段  " + layout.Items.Count + " / " + fields.Items.Count;
      tint.Text = layout.Accent;
      var colorButton=(StudioButton)tint;
      colorButton.Swatch=ColorTranslator.FromHtml(layout.Accent);colorButton.Invalidate();
      foreach(var pair in swatches){
        bool match=string.Equals(pair.Key,layout.Accent,StringComparison.OrdinalIgnoreCase);
        if(pair.Value.Active!=match){pair.Value.Active=match;pair.Value.Invalidate();}
      }
      undo.Enabled=past.Count>0;redo.Enabled=future.Count>0;
      for(int i=0;i<templates.Length;i++){
        var selected=layout.Enabled && layout.Items.SequenceEqual(Sets[i]) && layout.Flow==(i==0?"row":i==2?"column":"wrap");
        if(templates[i].Active!=selected){templates[i].Active=selected;templates[i].Invalidate();}
      }
      string scope = Target == Global ? "通用设置" : inherit.Enabled ? "预设独立设置" : "沿用通用设置";
      status.Text = scope + (layout.Enabled ? "  ·  自定义排版" : "  ·  使用原浮窗外观");
      var example = scene==3?CenterFeed.Current(IntegratedEntry.ExistingData):samples[scene];
      if(example==null){example=new MonitorSample();status.Text+="  ·  等待数据";}
      else if(scene==3)status.Text+="  ·  来自当前监控";
      if (Target != null && Target != Global)
        example = MonitorOverlay.NamedSample(example,presetNames[Target]);
      pane.ShowFrame(OverlayLayout.RenderPreview(layout,example,dpi*sampleSize/40f));
      UpdateMoves();
    }

    void Save() {
      try {
        if (!ValidateChildren()) return;
        foreach (var draft in drafts.Values) draft.Validate();
        string error = save(drafts);
        if (error != null) { ShowError(error); return; }
        DialogResult = DialogResult.OK;
      } catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException) {
        ShowError(e.Message);
      }
    }
    void ShowError(string error) {
      notice.ForeColor = StudioUi.Danger;
      notice.Text = "保存失败　" + error;
      ScrollControlIntoView(notice);
    }

    sealed class PreviewPane : Panel {
      readonly float dpi;
      Bitmap frame;
      bool fit = true;
      internal PreviewPane(float scale) { dpi = scale; DoubleBuffered = true; AutoScroll = true; }
      internal bool Fit {
        get => fit;
        set { fit = value; UpdateExtent(); }
      }
      internal void ShowFrame(Bitmap image) {
        frame?.Dispose();
        frame = image;
        UpdateExtent();
      }
      void UpdateExtent() {
        AutoScrollMinSize = fit || frame == null ? Size.Empty : frame.Size;
        Invalidate();
      }
      protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        var g = e.Graphics;
        if(ClientSize.Width>0 && ClientSize.Height>0){
          g.SmoothingMode=SmoothingMode.AntiAlias;
          StudioUi.Aurora(g,ClientSize.Width,ClientSize.Height,BackColor==Light);
        }
        if (frame != null && ClientSize.Width >= 1 && ClientSize.Height >= 1) {
          float scale = fit ? Math.Min(1f,Math.Min(ClientSize.Width/(float)frame.Width,
            ClientSize.Height/(float)frame.Height)) : 1f;
          int w = Math.Max(1,(int)(frame.Width*scale)), h = Math.Max(1,(int)(frame.Height*scale));
          int x = Math.Max(0,(ClientSize.Width-w)/2), y = Math.Max(0,(ClientSize.Height-h)/2);
          if (!fit) { x += AutoScrollPosition.X; y += AutoScrollPosition.Y; }
          if (scale == 1f) g.DrawImageUnscaled(frame,x,y);
          else {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(frame,x,y,w,h);
          }
        }
        if(ClientSize.Width>2 && ClientSize.Height>2){
          g.SmoothingMode=SmoothingMode.AntiAlias;
          float r=8f*dpi;
          using(var o=new GraphicsPath{FillMode=FillMode.Alternate}){
            o.AddRectangle(new RectangleF(-1,-1,ClientSize.Width+2,ClientSize.Height+2));
            o.AddPath(StudioUi.Round(0,0,ClientSize.Width,ClientSize.Height,r),false);
            using(var b=new SolidBrush(StudioUi.Page)) g.FillPath(b,o);
          }
          using(var ring=StudioUi.Round(0.5f,0.5f,ClientSize.Width-1,ClientSize.Height-1,Math.Max(0,r-0.5f)))
          using(var p=new Pen(StudioUi.CardStroke,1f)) g.DrawPath(p,ring);
        }
      }
      protected override void Dispose(bool disposing) {
        if (disposing) { frame?.Dispose(); frame = null; }
        base.Dispose(disposing);
      }
    }
    protected override void Dispose(bool disposing) {
      base.Dispose(disposing);
      if (disposing) {
        liveTimer.Dispose();
        body?.Dispose();
        title?.Dispose();
        strong?.Dispose();
        section?.Dispose();
      }
    }
  }
}
