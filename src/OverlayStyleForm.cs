using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace OmenSuperHub {
  // Render real overlay bitmaps inside the chooser. Until OK, changes affect
  // only this form, including its simulated loads and backgrounds.
  internal sealed class OverlayStyleForm : Form {
    static Color Page => StudioUi.Page;
    static Color Ink => StudioUi.Ink;
    static Color Muted => StudioUi.Muted;
    static Color Accent => StudioUi.Mint;
    static Color Surface => StudioUi.Card;
    static readonly Color Dark = Color.FromArgb(26, 38, 56), Light = Color.FromArgb(176, 203, 236);
    readonly Font body, title, strong;
    readonly float dpi, zoom;
    readonly int width, rowHeight, top, previewLeft;
    readonly Button background, load;
    readonly Option[] rows;
    readonly Button[] tabs = new Button[3];
    readonly int[] remembered = new int[3];
    readonly Label tip;
    int scene, mode, group, selected;
    internal MonitorSample Example { get; private set; }
    internal string Selection => MonitorOverlay.Styles[selected];

    internal OverlayStyleForm(string key, int textSize, bool trial) {
      StudioUi.CaptionTheme(this);
      dpi = StudioUi.Dpi();
      zoom = dpi * Math.Max(24,Math.Min(72,textSize)) / 40f;
      AutoScaleMode = AutoScaleMode.None;
      StartPosition = FormStartPosition.CenterScreen;
      FormBorderStyle = FormBorderStyle.FixedDialog;
      MinimizeBox = MaximizeBox = false;
      BackColor = Page; ForeColor = Ink; DoubleBuffered = true;
      Text = trial ? "浮窗外观 · 仅试用" : "浮窗外观";
      Icon = Properties.Resources.fan;
      Font = body = StudioUi.MakeUiFont(StudioUi.FontBody, dpi);
      strong = StudioUi.MakeUiFont(StudioUi.FontBody, dpi, true);
      title = StudioUi.MakeUiFont(StudioUi.FontTitle, dpi, true);
      selected = Array.IndexOf(MonitorOverlay.Styles,MonitorOverlay.NormalizeStyle(key));
      int previewWidth = Math.Max(Px(388), (int)Math.Ceiling(270 * zoom) + Px(32));
      previewLeft = Px(164);
      width = previewLeft + previewWidth + Px(20);
      var area = StudioUi.ResolveWorkingArea(null);
      top = Px(130);
      int count = MonitorOverlay.StyleGroups[0].Length;
      int available = (area.Height - top - Px(94) - (Height-ClientSize.Height))/count - Px(7);
      rowHeight = Math.Max(Math.Min(Px(62),available), (int)Math.Ceiling(30 * zoom) + Px(18));
      rows = new Option[MonitorOverlay.Styles.Length];
      int bottom = top + count * (rowHeight + Px(7));
      ClientSize = new Size(width, bottom + Px(94));
      AutoScroll = true;
      AutoScrollMinSize = ClientSize;
      HandleCreated += (s, e) => StudioUi.ApplyScrollTheme(this);
      Shown += (s, e) => {
        var work = StudioUi.ResolveWorkingArea(Owner);
        if (Width > work.Width || Height > work.Height)
          Size = new Size(Math.Min(Width, work.Width), Math.Min(Height, work.Height));
        int lx = Math.Max(work.Left, Math.Min(Left, work.Right - Width));
        int ly = Math.Max(work.Top, Math.Min(Top, work.Bottom - Height));
        if (lx != Left || ly != Top) Location = new Point(lx, ly);
      };
      if(Height>area.Height)Width+=SystemInformation.VerticalScrollBarWidth;
      Size = new Size(Math.Min(Width,area.Width),Math.Min(Height,area.Height));
      LabelAt("外观图库",title,18,10,155,36,Ink);
      LabelAt("切换背景和模拟负载，对比浮窗效果。",body,20,45,284,22,Muted);
      background = ButtonAt("深色背景",width-Px(252),Px(22),Px(112),false,"style");
      load = ButtonAt("日常负载",width-Px(132),Px(22),Px(112),false,"history");
      background.Click += (s,e) => SetScene((scene+1)%3);
      var categories=new[]{"透明亮字","透明深字","带底色"};
      int step=(width-Px(40)+Px(8))/3;
      for(int i=0;i<tabs.Length;i++){
        int index=i;
        var tab=ButtonAt(categories[i]+"  ·  "+MonitorOverlay.StyleGroups[i].Length,
          Px(20)+i*step,Px(77),step-Px(8),false,new[]{"daily","style","layout"}[i]);
        tab.Profile=true;
        tab.Height=Px(40);
        tabs[i]=tab;
        tabs[i].Click+=(s,e)=>SwitchGroup(index);
        if(Array.IndexOf(MonitorOverlay.StyleGroups[i],Selection)>=0)group=i;
      }
      load.Click += (s,e) => { mode=(mode+1)%3; load.Text=new[]{"日常负载","高负载","缺少读数"}[mode]; RefreshRows(); };
      for(int i=0;i<rows.Length;i++) {
        var row = new Option(this,i);
        row.Visible=false;
        Controls.Add(row);
        rows[i]=row;
      }
      tip=new Label{ForeColor=Muted,TextAlign=ContentAlignment.MiddleLeft};
      tip.SetBounds(Px(20),bottom+Px(6),width-Px(40),Px(23)); Controls.Add(tip);
      var info = new Label { Text=trial?"仅在本次试用中生效":"保留当前大小和位置", ForeColor=Muted,
        TextAlign=ContentAlignment.MiddleLeft };
      info.SetBounds(Px(20),bottom+Px(36),width-Px(252),Px(36)); Controls.Add(info);
      var cancel=ButtonAt("取消",width-Px(226),bottom+Px(36),Px(82),false);
      var ok=ButtonAt(trial?"试放 5 秒":"应用样式",width-Px(134),bottom+Px(36),Px(114),true,trial?"eye":"check");
      ok.DialogResult=DialogResult.OK; cancel.DialogResult=DialogResult.Cancel;
      AcceptButton=ok; CancelButton=cancel;
      remembered[group]=Array.IndexOf(MonitorOverlay.StyleGroups[group],Selection);
      SwitchGroup(group);
      ActiveControl=rows[selected];
    }

    int Px(float n) => (int)Math.Round(n*dpi);
    void LabelAt(string text,Font font,int x,int y,int w,int h,Color color) {
      var label=new Label { Text=text, Font=font, ForeColor=color, TextAlign=ContentAlignment.MiddleLeft };
      label.SetBounds(Px(x),Px(y),Px(w),Px(h)); Controls.Add(label);
    }
    StudioButton ButtonAt(string text,int x,int y,int w,bool primary,string glyph=null) {
      var button=new StudioButton(dpi,text,glyph,null) { Primary=primary };
      button.SetBounds(x,y,w,Px(35)); Controls.Add(button); return button;
    }
    void SetScene(int next) {
      scene=next;
      background.Text=new[]{"深色背景","浅色背景","混合背景"}[scene];
      foreach(var row in rows) if(row.Visible) row.Invalidate();
    }

    void SwitchGroup(int next) {
      SuspendLayout();
      try {
        AutoScrollPosition=Point.Empty;
        int slot=Array.IndexOf(MonitorOverlay.StyleGroups[group],Selection);
        if(slot>=0)remembered[group]=slot;
        // A bright/dark switch keeps the layout when it has a matching variant.
        if(next!=group && next<2 && group<2 && slot>=0 && slot<MonitorOverlay.StyleGroups[1].Length)
          remembered[next]=slot;
        group=next;
        var choices=MonitorOverlay.StyleGroups[group];
        selected=Array.IndexOf(MonitorOverlay.Styles,choices[remembered[group]]);
        for(int i=0;i<tabs.Length;i++){
          ((StudioButton)tabs[i]).Active=i==group;
          tabs[i].Invalidate();
        }
        int height=MonitorOverlay.StyleGroups[0].Length*(rowHeight+Px(7));
        for(int i=0;i<rows.Length;i++){
          int n=Array.IndexOf(choices,MonitorOverlay.Styles[i]);
          if(n>=0) {
            int y=n*height/choices.Length;
            rows[i].SetBounds(Px(20),top+y,width-Px(40),(n+1)*height/choices.Length-y-Px(7));
          }
          rows[i].Visible=n>=0;
        }
        SetScene(group==1?1:0);
        UpdateTip();
        RefreshRows();
      } finally { ResumeLayout(true); }
    }

    void UpdateTip(){
      tip.Text=group==2?"预览背景仅用于对比，不会更改桌面。":
        Selection.StartsWith("dial",StringComparison.Ordinal)?"圆环以 100°C 或 100% 为满格，环内保持透明。":
        Selection.StartsWith("wire",StringComparison.Ordinal)?"图标从左到右依次是 CPU、GPU 和内存。":
        "透明样式只显示文字和标记。按 ↑ 或 ↓ 切换样式。";
    }

    void RefreshRows() {
      Example = mode==0 ? new MonitorSample { CpuTemp=64,GpuTemp=51,CpuPower=45,GpuPower=30,Ram=66 }
                 : mode==1 ? new MonitorSample { CpuTemp=100,GpuTemp=83,CpuPower=115,GpuPower=140,Ram=92 }
                 : new MonitorSample { CpuTemp=49,CpuPower=8,Ram=42 };
      foreach(string name in MonitorOverlay.StyleGroups[group])
        rows[Array.IndexOf(MonitorOverlay.Styles,name)].UpdateImage(Example, mode);
    }
    void Pick(int index) {
      int old=selected;
      if(index<0 || index>=rows.Length || Array.IndexOf(MonitorOverlay.StyleGroups[group],MonitorOverlay.Styles[index])<0)return;
      selected=index;
      UpdateTip();
      rows[old].Invalidate();
      rows[selected].Focus();
      rows[selected].Invalidate();
      ScrollControlIntoView(rows[selected]);
    }

    sealed class Option : Control {
      readonly OverlayStyleForm host;
      readonly int index;
      Bitmap image;
      int renderedMode = -1;
      bool hover;
      internal Option(OverlayStyleForm host,int index) {
        this.host=host; this.index=index;
        DoubleBuffered=true;
        AccessibleName=MonitorOverlay.StyleName(MonitorOverlay.Styles[index]);
        Text=AccessibleName.Replace(" · 深字","");
        AccessibleRole=AccessibleRole.RadioButton;
        TabStop=true; Cursor=Cursors.Hand;
      }
      internal void UpdateImage(MonitorSample sample, int sampleMode) {
        if (image != null && renderedMode == sampleMode) return;
        var old=image;
        image=MonitorOverlay.RenderStyle(sample,host.zoom,MonitorOverlay.Styles[index]);
        renderedMode=sampleMode;
        old?.Dispose(); Invalidate();
      }
      protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        bool chosen=host.selected==index;
        int left=host.previewLeft-host.Px(20);
        g.Clear(Page);
        var state=g.Save();
        StudioUi.Begin(g,host.dpi);
        float w=Width/host.dpi,h=Height/host.dpi;
        var edge=chosen?StudioUi.SelectedBorder:hover?StudioUi.ControlStrokeEdge:StudioUi.CardStroke;
        StudioUi.Box(g,1,1,w-2,h-2,8,chosen?StudioUi.Selected:hover?StudioUi.HoverFill:Surface,edge);
        if(Focused && ShowFocusCues) StudioUi.FocusRing(g,1,1,w-2,h-2,8);
        if(chosen) {
          StudioUi.Dot(g,Accent,22,h/2,10);
          StudioUi.Dot(g,StudioUi.AccentInk,22,h/2,4);
        } else {
          using(var pen=new Pen(hover?Ink:StudioUi.StrongStroke,StudioUi.Hair(g)))g.DrawEllipse(pen,12,h/2-10,20,20);
        }
        g.Restore(state);
        TextRenderer.DrawText(g,Text,chosen?host.strong:host.body,new Rectangle(host.Px(42),0,left-host.Px(42),Height),
          chosen?StudioUi.AccentText:Ink,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
        int inset=host.Px(6);
        var area=new Rectangle(left,inset,Width-left-inset,Height-2*inset);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var shape=StudioUi.Round(area.X,area.Y,area.Width,area.Height,host.Px(7)))
        if(host.scene==2) {
          using(var gradient=new LinearGradientBrush(area,Color.FromArgb(28,49,80),Color.FromArgb(246,212,177),7f)){
            gradient.InterpolationColors=new ColorBlend {
              Colors=new[]{Color.FromArgb(13,32,59),Color.FromArgb(68,121,144),Color.FromArgb(226,209,183),Color.FromArgb(72,80,112)},
              Positions=new[]{0f,.36f,.74f,1f}
            };
            g.FillPath(gradient,shape);
          }
        } else using(var fill=new SolidBrush(host.scene==1?Light:Dark))g.FillPath(fill,shape);
        if(image!=null)g.DrawImageUnscaled(image,left+(area.Width-image.Width)/2,(Height-image.Height)/2);
      }
      protected override void OnClick(EventArgs e) { host.Pick(index); base.OnClick(e); }
      protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
      protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
      protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
      protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
      protected override bool ProcessCmdKey(ref Message msg,Keys key) {
        if(key==Keys.Space||key==Keys.Down||key==Keys.Up) {
          var choices=MonitorOverlay.StyleGroups[host.group];
          int slot=Array.IndexOf(choices,MonitorOverlay.Styles[index]);
          int move=key==Keys.Down?1:key==Keys.Up?-1:0;
          host.Pick(Array.IndexOf(MonitorOverlay.Styles,choices[(slot+move+choices.Length)%choices.Length]));
          return true;
        }
        return base.ProcessCmdKey(ref msg,key);
      }
      protected override void Dispose(bool disposing) {
        if(disposing) { image?.Dispose(); image=null; }
        base.Dispose(disposing);
      }
    }
    protected override void Dispose(bool disposing) {
      base.Dispose(disposing);
      if(disposing){body?.Dispose();title?.Dispose();strong?.Dispose();}
    }
  }
}
