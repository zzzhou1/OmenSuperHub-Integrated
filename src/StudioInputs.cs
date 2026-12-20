using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class StudioChoice : Button {
    readonly float dpi;
    string[] items;
    internal int OptionCount => items.Length;
    readonly ContextMenuStrip popup=new ContextMenuStrip {ShowImageMargin=false};
    int index=-1;
    bool hover;
    internal Func<string,string> Display=s=>s;
    internal event EventHandler SelectedIndexChanged;
    internal string SelectedItem {
      get=>index<0 || index>=items.Length?null:items[index];
      set=>SelectedIndex=Array.IndexOf(items,value);
    }
    internal int SelectedIndex {
      get=>index;
      set {
        if(value==index || value<0 || value>=items.Length)return;
        index=value;Text=Display(items[value]);
        AccessibleDescription=Text;Invalidate();SelectedIndexChanged?.Invoke(this,EventArgs.Empty);
      }
    }
    internal void SetIndexSilent(int value) {
      if(value<0 || value>=items.Length)return;
      index=value;Text=Display(items[value]);
      AccessibleDescription=Text;Invalidate();
    }
    internal void SetItemSilent(string value) {
      int i=Array.IndexOf(items,value);
      if(i>=0)SetIndexSilent(i);
    }
    internal void SetOptions(string[] values,Func<string,string> display,string selected) {
      items=values ?? new string[0];
      if(display!=null)Display=display;
      popup.Items.Clear();
      for(int i=0;i<items.Length;i++) {
        int option=i;popup.Items.Add("",null,(s,e)=>SelectedIndex=option);
      }
      int idx=Array.IndexOf(items,selected);
      if(idx<0 && items.Length>0)idx=0;
      index=idx;
      Text=idx>=0?Display(items[idx]):"";
      AccessibleDescription=Text;
      Invalidate();
    }
    internal StudioChoice(float scale,string[] values) {
      items=values;dpi=scale;Cursor=Cursors.Hand;DoubleBuffered=true;
      FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;BackColor=Page;
      AccessibleRole=AccessibleRole.ComboBox;
      popup.Renderer=new StudioMenuRenderer();
      popup.HandleCreated+=(s,e)=>ApplySmallCorners(popup.Handle);
      for(int i=0;i<items.Length;i++){
        int option=i;popup.Items.Add("",null,(s,e)=>SelectedIndex=option);
      }
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){HideFocusCues(this);base.OnMouseDown(e);}
    protected override void OnClick(EventArgs e) {
      base.OnClick(e);
      popup.BackColor=Card;
      popup.MinimumSize=new Size(Width,0);popup.Font=Font;
      for(int i=0;i<items.Length;i++){
        var item=(ToolStripMenuItem)popup.Items[i];
        item.Text=Display(items[i]).Replace("&","&&");
        item.Checked=i==index;
        item.ForeColor=i==index?AccentText:Ink;
        item.Padding=new Padding(12,7,12,7);
      }
      popup.Show(this,new Point(0,Height));
    }
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);float w=Width/dpi,h=Height/dpi;
      Box(g,1,1,w-2,h-2,6,!Enabled?ControlFillDisabled:hover?ControlFillHover:ControlFill);
      if(Enabled)ControlEdge(g,1,1,w-2,h-2,6);
      else Box(g,1,1,w-2,h-2,6,Color.Transparent,ControlStroke);
      if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,6);
      Label(g,Text,11,0,w-36,h,13,Enabled?Ink:TextDisabled);
      using(var p=new Pen(Enabled?Soft:TextDisabled,1.2f){StartCap=LineCap.Round,EndCap=LineCap.Round})
        g.DrawLines(p,new[]{new PointF(w-21,h/2-2),new PointF(w-16.5f,h/2+2.5f),new PointF(w-12,h/2-2)});
    }
    protected override void Dispose(bool disposing){if(disposing)popup.Dispose();base.Dispose(disposing);}
  }

  internal sealed class StudioMenuRenderer : ToolStripProfessionalRenderer {
    sealed class Colors : ProfessionalColorTable {
      public override Color ToolStripDropDownBackground=>Card;
      public override Color MenuBorder=>Card;
      public override Color MenuItemSelected=>HoverFill;
      public override Color MenuItemBorder=>HoverFill;
      public override Color ImageMarginGradientBegin=>Card;
      public override Color ImageMarginGradientMiddle=>Card;
      public override Color ImageMarginGradientEnd=>Card;
      public override Color CheckBackground=>Color.Transparent;
      public override Color CheckSelectedBackground=>Color.Transparent;
    }
    internal StudioMenuRenderer():base(new Colors()){RoundedEdges=false;}
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
      var g=e.Graphics;
      g.SmoothingMode=SmoothingMode.AntiAlias;
      var rect=new RectangleF(4,1,e.Item.Width-8,e.Item.Height-2);
      if(e.Item.Selected && e.Item.Enabled) {
        using(var path=Round(rect.X,rect.Y,rect.Width,rect.Height,4))
        using(var b=new SolidBrush(HoverFill)) g.FillPath(b,path);
      }
      if(e.Item is ToolStripMenuItem mi && mi.Checked) {
        float cy=e.Item.Height/2f;
        using(var pill=Round(6,cy-8,3,16,1.5f))
        using(var b=new SolidBrush(Mint)) g.FillPath(b,pill);
      }
    }
  }

  internal sealed class ModuleList : ListBox {
    readonly HashSet<string> enabled=new HashSet<string>();
    readonly float dpi;
    int anchor=-1,destination=-1;
    internal Action<int> MoveSelected;
    internal event ItemCheckEventHandler ItemCheck;
    internal int CheckedCount => enabled.Count;
    internal ModuleList(float scale) {
      dpi=scale;DrawMode=DrawMode.OwnerDrawFixed;IntegralHeight=false;
      ItemHeight=(int)Math.Round(33*dpi);BorderStyle=BorderStyle.None;
      BackColor=Card;ForeColor=Ink;Cursor=Cursors.Hand;
    }
    internal void ClearRows(){Items.Clear();enabled.Clear();anchor=destination=-1;}
    internal void AddRow(string id,bool visible){Items.Add(id);if(visible)enabled.Add(id);}
    internal bool GetItemChecked(int i)=>enabled.Contains((string)Items[i]);
    internal void SetItemChecked(int i,bool value){
      var key=(string)Items[i];
      if(enabled.Contains(key)==value)return;
      var e=new ItemCheckEventArgs(i,value?CheckState.Checked:CheckState.Unchecked,value?CheckState.Unchecked:CheckState.Checked);
      ItemCheck?.Invoke(this,e);
      if(e.NewValue==CheckState.Checked)enabled.Add(key);else enabled.Remove(key);
      Invalidate();
    }
    protected override void OnKeyDown(KeyEventArgs e){
      if(e.KeyCode==Keys.Space && SelectedIndex>=0){
        SetItemChecked(SelectedIndex,!GetItemChecked(SelectedIndex));e.SuppressKeyPress=true;
      }else if(e.Control && (e.KeyCode==Keys.Up || e.KeyCode==Keys.Down)){
        MoveSelected?.Invoke(e.KeyCode==Keys.Up?-1:1);e.SuppressKeyPress=true;
      }else base.OnKeyDown(e);
    }
    protected override void OnMouseDown(MouseEventArgs e){
      base.OnMouseDown(e);
      if(e.Button!=MouseButtons.Left)return;
      anchor=IndexFromPoint(e.Location);destination=anchor;
      if(anchor>=0){SelectedIndex=anchor;Capture=true;}
    }
    protected override void OnMouseMove(MouseEventArgs e){
      base.OnMouseMove(e);
      if(anchor<0 || e.Button!=MouseButtons.Left)return;
      int row=IndexFromPoint(e.Location);
      if(row>=0 && row!=destination){destination=row;Invalidate();}
    }
    protected override void OnMouseUp(MouseEventArgs e) {
      base.OnMouseUp(e);
      int from=anchor,to=IndexFromPoint(e.Location);
      anchor=destination=-1;Capture=false;
      if(from<0 || to<0 || e.Button!=MouseButtons.Left)return;
      SelectedIndex=from;
      if(to!=from)MoveSelected?.Invoke(to-from);
      else SetItemChecked(from,!GetItemChecked(from));
      Invalidate();
    }
    protected override void OnDrawItem(DrawItemEventArgs e) {
      if(e.Index<0 || e.Index>=Items.Count)return;
      var g=e.Graphics;var saved=g.Save();
      g.TranslateTransform(e.Bounds.X,e.Bounds.Y);Begin(g,dpi);
      float w=e.Bounds.Width/dpi,h=e.Bounds.Height/dpi;
      bool on=GetItemChecked(e.Index);
      string key=(string)Items[e.Index];
      using(var brush=new SolidBrush(Card))g.FillRectangle(brush,0,0,w,h);
      if(e.Index==SelectedIndex)Box(g,1,1,w-2,h-2,6,HoverFill);
      for(int i=0;i<6;i++)Dot(g,Soft,12+i%2*4,h/2-5+5*(i/2),1);
      Label(g,OverlayLayout.Fields[key],32,0,w-98,h,13,on?Ink:Muted);
      if(on) {
        Box(g,w-52,h/2-10,40,20,10,Mint);
        Dot(g,AccentInk,w-22,h/2,6f);
      } else {
        Box(g,w-52,h/2-10,40,20,10,Color.Transparent,StrongStroke);
        Dot(g,Muted,w-42,h/2,6f);
      }
      if(anchor>=0 && destination==e.Index && anchor!=destination)
        Box(g,2,anchor>destination?0:h-2,w-4,2,1,Mint);
      g.Restore(saved);
    }
  }

  // Fluent 2 Slider: crisp 4px rail + r8 outer thumb with elevation border + animated r5/r6/r4 accent dot.
  internal sealed class StudioSlider : Control {
    int low,high;
    readonly float dpi;
    readonly string suffix;
    readonly Func<Color> accent;
    internal int Step = 1;
    internal int LabelWidth = 45;
    internal Func<int,string> Formatter;
    int current, gestureStart;
    bool hover,dragging,cleanRelease;
    internal bool IsDragging => dragging;
    internal event EventHandler ValueChanged;
    internal event Action BeginGesture,EndGesture;
    internal event Action<int> Committed;
    internal event Action Cancelled;
    internal void SetRange(int min,int max) {
      low=min;high=Math.Max(min+1,max);
      current=SnapStep(current);
      Invalidate();
    }
    int SnapStep(int raw) {
      int clamped=Math.Min(high,Math.Max(low,raw));
      if(Step<=1)return clamped;
      int snapped=low+(int)Math.Round((double)(clamped-low)/Step)*Step;
      return Math.Min(high,Math.Max(low,snapped));
    }
    public int Value {
      get=>current;
      set{
        int next=SnapStep(value);
        if(next==current)return;
        current=next;AccessibleDescription=FormatText(current);Invalidate();ValueChanged?.Invoke(this,EventArgs.Empty);
      }
    }
    internal void SetValueSilent(int value) {
      int next=SnapStep(value);
      if(next==current)return;
      current=next;AccessibleDescription=FormatText(current);Invalidate();
    }
    string FormatText(int v)=>Formatter!=null?Formatter(v):v+suffix;
    internal StudioSlider(float scale,int min,int max,string suffix,Color color)
      : this(scale,min,max,suffix,()=>color) { }
    internal StudioSlider(float scale,int min,int max,string suffix,Func<Color> color) {
      dpi=scale;low=current=min;high=Math.Max(min+1,max);this.suffix=suffix;accent=color;
      DoubleBuffered=true;TabStop=true;BackColor=Card;Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.Slider;
    }
    float Track=>Math.Max(40,Width/dpi-(LabelWidth+16));
    void Seek(int x){Value=low+(int)Math.Round((x/dpi-7)*(high-low)/Track);}
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){
      HideFocusCues(this);
      base.OnMouseDown(e);
      if(!Enabled || e.Button!=MouseButtons.Left || e.X/dpi>Track+16)return;
      Focus();gestureStart=current;cleanRelease=false;Capture=true;dragging=true;BeginGesture?.Invoke();Seek(e.X);Invalidate();
    }
    protected override void OnMouseWheel(MouseEventArgs e) {
      // Never modify hardware values via wheel; block page scroll while actively dragging a slider.
      if(dragging && e is HandledMouseEventArgs h) { h.Handled=true; return; }
      base.OnMouseWheel(e);
    }
    protected override void OnMouseMove(MouseEventArgs e){
      base.OnMouseMove(e);if(Capture && e.Button==MouseButtons.Left)Seek(e.X);
    }
    protected override void OnMouseUp(MouseEventArgs e){
      base.OnMouseUp(e);
      if(dragging && e.Button==MouseButtons.Left) {
        cleanRelease=true;
        dragging=false;
        Capture=false;
        EndGesture?.Invoke();
        Committed?.Invoke(current);
        Invalidate();
      }
    }
    internal void CancelActiveGesture() {
      CancelDrag();
    }
    void CancelDrag() {
      if(!dragging)return;
      dragging=false;
      cleanRelease=false;
      if(Capture)Capture=false;
      EndGesture?.Invoke();
      SetValueSilent(gestureStart);
      Cancelled?.Invoke();
      Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e){
      base.OnMouseCaptureChanged(e);
      if(!Capture && dragging && !cleanRelease) CancelDrag();
    }
    protected override bool IsInputKey(Keys keyData) {
      var k=keyData&Keys.KeyCode;
      return k==Keys.Left || k==Keys.Right || k==Keys.Up || k==Keys.Down || k==Keys.Escape || k==Keys.Enter || base.IsInputKey(keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e){
      if(!Enabled){base.OnKeyDown(e);return;}
      int d=Math.Max(1,Step);
      if(e.KeyCode==Keys.Escape && dragging) {
        CancelDrag();e.Handled=true;return;
      }
      if(e.KeyCode==Keys.Left || e.KeyCode==Keys.Down){Value-=d;e.Handled=true;}
      else if(e.KeyCode==Keys.Right || e.KeyCode==Keys.Up){Value+=d;e.Handled=true;}
      else if(e.KeyCode==Keys.Home){Value=low;e.Handled=true;}
      else if(e.KeyCode==Keys.End){Value=high;e.Handled=true;}
      else if(e.KeyCode==Keys.Enter){Committed?.Invoke(current);e.Handled=true;}
      else base.OnKeyDown(e);
    }
    protected override void OnKeyUp(KeyEventArgs e) {
      base.OnKeyUp(e);
      if(!Enabled)return;
      if(e.KeyCode==Keys.Left || e.KeyCode==Keys.Right || e.KeyCode==Keys.Up || e.KeyCode==Keys.Down || e.KeyCode==Keys.Home || e.KeyCode==Keys.End)
        Committed?.Invoke(current);
    }
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
    protected override void OnPaint(PaintEventArgs e){
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);
      Color c=Enabled?accent():TextDisabled;
      float y=Height/dpi/2,x=8+Track*(current-low)/(high-low);
      Box(g,8,y-2,Track,4,2,SliderRail);
      if(x>8)Box(g,8,y-2,x-8,4,2,c);
      if(Focused && ShowFocusCues) FocusRing(g,2,2,Track+12,Height/dpi-4,6);
      Box(g,x-8,y-8,16,16,8,Enabled?ThumbFill:DisabledFill);
      ControlEdge(g,x-8,y-8,16,16,8);
      Dot(g,c,x,y,dragging?4f:hover && Enabled?6f:5f);
      Label(g,FormatText(current),Track+15,0,LabelWidth,y*2,13,Enabled?Ink:TextDisabled,false,StringAlignment.Far,"Segoe UI");
    }
  }

  // Fluent 2 Segmented Control for mutually exclusive choices (e.g. Auto | Max | Manual) with smooth pill glide.
  internal sealed class StudioSegmented : Control {
    readonly float dpi;
    string[] labels;
    int selected, hoverIdx = -1;
    float animPos;
    internal event Action<int> SelectionChanged;
    internal int SelectedIndex {
      get=>selected;
      set{
        if(value<0 || value>=labels.Length || value==selected)return;
        int prev=selected;
        selected=value;
        AccessibleDescription=labels[selected];
        if(prev>=0 && IsHandleCreated && Visible && StudioAnimator.AnimationsEnabled) {
          float start=animPos, target=selected, elapsed=0f;
          const float dur=0.145f;
          StudioAnimator.Start(this,"seg",dt=>{
            elapsed+=dt;
            float p=StudioAnimator.EaseOutCubic(elapsed/dur);
            animPos=start+(target-start)*p;
            Invalidate();
            if(elapsed>=dur){animPos=target;return false;}
            return true;
          });
        } else {
          StudioAnimator.Cancel(this,"seg");
          animPos=selected;
          Invalidate();
        }
        SelectionChanged?.Invoke(selected);
      }
    }
    internal StudioSegmented(float scale,string[] options) {
      dpi=scale;labels=options ?? new string[0];
      DoubleBuffered=true;TabStop=true;BackColor=Card;Cursor=Cursors.Hand;
      if(labels.Length>0)AccessibleDescription=labels[0];
    }
    internal void SetIndexSilent(int value) {
      if(value<0 || value>=labels.Length || value==selected)return;
      StudioAnimator.Cancel(this,"seg");
      animPos=value;
      selected=value;AccessibleDescription=labels[selected];Invalidate();
    }
    internal void ClearSelectionSilent(string description=null) {
      string desc=description ?? "未选择";
      StudioAnimator.Cancel(this,"seg");
      if(selected==-1 && AccessibleDescription==desc)return;
      selected=-1;AccessibleDescription=desc;Invalidate();
    }
    int Hit(int px) {
      if(labels.Length==0)return -1;
      float w=Width/dpi-4, seg=w/labels.Length;
      int idx=(int)((px/dpi-2)/seg);
      return idx>=0 && idx<labels.Length?idx:-1;
    }
    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      int h=Hit(e.X);
      if(h!=hoverIdx){hoverIdx=h;Invalidate();}
    }
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(hoverIdx!=-1){hoverIdx=-1;Invalidate();}}
    protected override void OnMouseDown(MouseEventArgs e){HideFocusCues(this);base.OnMouseDown(e);}
    protected override void OnMouseClick(MouseEventArgs e) {
      base.OnMouseClick(e);
      if(!Enabled || e.Button!=MouseButtons.Left)return;
      Focus();
      int h=Hit(e.X);
      if(h>=0)SelectedIndex=h;
    }
    protected override bool IsInputKey(Keys keyData) {
      var k=keyData&Keys.KeyCode;
      return k==Keys.Left || k==Keys.Right || base.IsInputKey(keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
      if(!Enabled || labels.Length==0){base.OnKeyDown(e);return;}
      if(e.KeyCode==Keys.Left) {
        if(selected<0)SelectedIndex=labels.Length-1;
        else if(selected>0)SelectedIndex=selected-1;
        e.Handled=true;
      } else if(e.KeyCode==Keys.Right) {
        if(selected<0)SelectedIndex=0;
        else if(selected<labels.Length-1)SelectedIndex=selected+1;
        e.Handled=true;
      } else base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);
      float w=Width/dpi,h=Height/dpi;
      Box(g,1,1,w-2,h-2,6,SurfaceAlt,ControlStroke);
      if(labels.Length==0)return;
      float innerW=w-6, seg=innerW/labels.Length;
      if(hoverIdx>=0 && hoverIdx<labels.Length && hoverIdx!=selected && Enabled) {
        Box(g,3+hoverIdx*seg,3,seg,h-6,4,HoverFill);
      }
      if(selected>=0 && selected<labels.Length) {
        float pillX=3+Math.Max(0,Math.Min(labels.Length-1,animPos))*seg;
        Box(g,pillX,3,seg,h-6,4,Selected,SelectedBorder);
      }
      for(int i=0;i<labels.Length;i++) {
        float x=3+i*seg;
        bool isSel=i==selected;
        Label(g,labels[i],x,3,seg,h-6,13,!Enabled?TextDisabled:isSel?AccentText:Ink,isSel,StringAlignment.Center);
      }
      if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,6);
    }
    protected override void Dispose(bool disposing){if(disposing)StudioAnimator.CancelAll(this);base.Dispose(disposing);}
  }

  // Compact Fluent 2 header preset switcher button with reusable ContextMenuStrip dropdown.
  internal sealed class StudioPresetPicker : Button {
    readonly float dpi;
    readonly ContextMenuStrip popup = new ContextMenuStrip { ShowImageMargin = false };
    readonly ToolStripMenuItem[] menuItems;
    readonly string[] slotKeys;
    readonly string[] slotNames;
    string currentKey, currentName = "—";
    bool hover, down;
    internal bool IsMenuOpen => popup.Visible;
    internal event Action<string> PresetSelected;

    internal StudioPresetPicker(float scale) {
      dpi = scale;
      Cursor = Cursors.Hand;
      DoubleBuffered = true;
      FlatStyle = FlatStyle.Flat;
      FlatAppearance.BorderSize = 0;
      BackColor = Page;
      AccessibleRole = AccessibleRole.ComboBox;
      popup.Renderer = new StudioMenuRenderer();
      popup.HandleCreated += (s, e) => ApplySmallCorners(popup.Handle);

      slotKeys = CurveLibrary.Slots;
      slotNames = new string[slotKeys.Length];
      menuItems = new ToolStripMenuItem[slotKeys.Length];
      for (int i = 0; i < slotKeys.Length; i++) {
        string key = slotKeys[i];
        slotNames[i] = key;
        var mi = new ToolStripMenuItem(key) { Padding = new Padding(14, 7, 16, 7) };
        mi.Click += (s, ev) => PresetSelected?.Invoke(key);
        menuItems[i] = mi;
        popup.Items.Add(mi);
      }
    }

    internal void UpdateState(string activeKey, string activeName, Dictionary<string, string> names, bool enabled) {
      bool changed = currentKey != activeKey || currentName != (activeName ?? "—") || Enabled != enabled;
      currentKey = activeKey;
      currentName = string.IsNullOrWhiteSpace(activeName) ? "—" : activeName;
      Enabled = enabled;
      for (int i = 0; i < slotKeys.Length; i++) {
        string slot = slotKeys[i];
        slotNames[i] = names != null && names.TryGetValue(slot, out string n) && !string.IsNullOrWhiteSpace(n) ? n : slot;
      }
      string acc = "当前预设：" + currentName + "（点击切换预设）";
      if (AccessibleName != acc) AccessibleName = acc;
      if (changed) Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { HideFocusCues(this); base.OnMouseDown(e); down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }

    protected override void OnClick(EventArgs e) {
      base.OnClick(e);
      if (!Enabled || menuItems.Length == 0) return;
      popup.BackColor = Card;
      popup.MinimumSize = new Size(Width, 0);
      for (int i = 0; i < menuItems.Length; i++) {
        bool isCur = slotKeys[i] == currentKey;
        var mi = menuItems[i];
        mi.Text = slotNames[i].Replace("&", "&&");
        mi.Checked = isCur;
        mi.ForeColor = isCur ? AccentText : Ink;
      }
      popup.Show(this, new Point(Width, Height + 2), ToolStripDropDownDirection.BelowLeft);
    }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      using (var bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
      Begin(g, dpi);
      float w = Width / dpi, h = Height / dpi;
      Color fill = !Enabled ? ControlFillDisabled : down ? ControlFillPressed : hover ? ControlFillHover : Selected;
      Color stroke = !Enabled ? ControlStroke : SelectedBorder;
      Box(g, 1, 1, w - 2, h - 2, 16, fill, stroke);
      if (Focused && ShowFocusCues) FocusRing(g, 1, 1, w - 2, h - 2, 16);

      string prefix = "当前预设 · ";
      float prefixW = (float)Math.Ceiling(MeasureLabel(g, prefix, 12, false)) + 2;
      float x = 14;
      Label(g, prefix, x, 0, prefixW, h, 12, !Enabled ? TextDisabled : Muted);
      float nameX = x + prefixW - 4;
      float nameW = Math.Max(20, w - nameX - 24);
      Label(g, currentName, nameX, 0, nameW, h, 12.5f, !Enabled ? TextDisabled : AccentText, true);

      using (var p = new Pen(!Enabled ? TextDisabled : AccentText, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        g.DrawLines(p, new[] { new PointF(w - 19, h / 2 - 2), new PointF(w - 14.5f, h / 2 + 2.5f), new PointF(w - 10, h / 2 - 2) });
    }

    protected override void Dispose(bool disposing) {
      if (disposing) popup.Dispose();
      base.Dispose(disposing);
    }
  }

  // Whole-row focusable Fluent 2 expander header for collapsible cards.
  internal sealed class StudioExpanderHeader : Control {
    readonly float dpi;
    bool hover, down;
    internal string Title = "";
    internal string CollapsedHint = "";
    internal string BadgeText = "";
    internal Color? BadgeTint, BadgeInk;
    internal string MetaText = "";
    internal bool Expanded;
    internal float RightReserve = 178; // Space reserved on right for sibling action buttons when expanded
    internal float CollapsedReserve = 108;
    internal event Action Toggled;

    internal StudioExpanderHeader(float scale) {
      dpi = scale;
      DoubleBuffered = true;
      TabStop = true;
      Cursor = Cursors.Hand;
      BackColor = Card;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) {
      HideFocusCues(this);
      base.OnMouseDown(e);
      if (e.Button == MouseButtons.Left) { down = true; Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e) {
      base.OnMouseUp(e);
      bool fire = down && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location);
      down = false;
      Invalidate();
      if (fire) { Focus(); Toggled?.Invoke(); }
    }
    protected override bool IsInputKey(Keys keyData) {
      var k = keyData & Keys.KeyCode;
      return k == Keys.Space || k == Keys.Enter || base.IsInputKey(keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
      if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) {
        Toggled?.Invoke();
        e.Handled = true;
        return;
      }
      base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e) {
      var g = e.Graphics;
      using (var bg = new SolidBrush(Card)) g.FillRectangle(bg, ClientRectangle);
      Begin(g, dpi);
      float w = Width / dpi, h = Height / dpi;
      if (hover || down) Box(g, 2, 2, w - 4, h - 4, 6, down ? ControlFillPressed : HoverFill);
      if (Focused && ShowFocusCues) FocusRing(g, 2, 2, w - 4, h - 4, 6);

      // Draw crisp vector chevron (right when collapsed, down when expanded)
      using (var p = new Pen(Muted, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) {
        float cx = 20, cy = h / 2f;
        if (Expanded)
          g.DrawLines(p, new[] { new PointF(cx - 4, cy - 2), new PointF(cx, cy + 2.5f), new PointF(cx + 4, cy - 2) });
        else
          g.DrawLines(p, new[] { new PointF(cx - 2, cy - 4), new PointF(cx + 2.5f, cy), new PointF(cx - 2, cy + 4) });
      }

      float titleW = (float)Math.Ceiling(MeasureLabel(g, Title, 14.5f, true)) + 6;
      Label(g, Title, 34, 0, titleW, h, 14.5f, Ink, true);

      float rightEdge = w - (Expanded ? RightReserve : CollapsedReserve);
      float afterTitle = 34 + titleW + 4;

      if (!Expanded) {
        if (!string.IsNullOrEmpty(CollapsedHint) && rightEdge > afterTitle + 20)
          Label(g, CollapsedHint, afterTitle, 1, rightEdge - afterTitle - 8, h, 12, Soft);
      } else {
        float badgeEnd = afterTitle;
        if (!string.IsNullOrEmpty(BadgeText) && rightEdge > afterTitle + 40) {
          float bw = Badge(g, BadgeText, afterTitle, (h - 22) / 2f, BadgeTint ?? Blue, BadgeInk ?? AccentText, Math.Min(180, rightEdge - afterTitle - 8));
          badgeEnd = afterTitle + bw + 8;
        }
        if (!string.IsNullOrEmpty(MetaText) && rightEdge > badgeEnd + 40) {
          Label(g, MetaText, badgeEnd, 1, rightEdge - badgeEnd - 8, h, 12, Soft, false, StringAlignment.Far);
        }
      }
    }
  }

  // ListBox with Win11 dark/light Explorer scrollbar theme and boundary mouse-wheel pass-through to parent page.
  internal sealed class StudioScrollListBox : ListBox {
    const int WmMouseWheel = 0x020A;
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    protected override void OnHandleCreated(EventArgs e) {
      base.OnHandleCreated(e);
      ApplyScrollTheme(this);
    }

    internal void RefreshScrollTheme() => ApplyScrollTheme(this);

    protected override void WndProc(ref Message m) {
      if (m.Msg == WmMouseWheel) {
        int delta = (short)((long)m.WParam >> 16);
        int visibleRows = ItemHeight > 0 ? Math.Max(1, ClientSize.Height / ItemHeight) : 1;
        bool fitsAll = Items.Count <= visibleRows;
        bool atTop = delta > 0 && TopIndex <= 0;
        bool atBottom = delta < 0 && TopIndex + visibleRows >= Items.Count;
        if (fitsAll || atTop || atBottom) {
          Control p = Parent;
          while (p != null) {
            if (p is ScrollableControl sc && sc.AutoScroll && sc.IsHandleCreated) {
              SendMessage(sc.Handle, m.Msg, m.WParam, m.LParam);
              return;
            }
            p = p.Parent;
          }
        }
      }
      base.WndProc(ref m);
    }
  }

  // Lightweight viewport-pinned Fluent 2 floating toast pill (success / info / error).
  internal sealed class StudioToast : Control {
    readonly float dpi;
    string message;
    bool isError;
    bool isWarn;
    DateTime expiresAt;

    internal StudioToast(float scale) {
      dpi = scale;
      DoubleBuffered = true;
      TabStop = false;
      Visible = false;
      SetStyle(ControlStyles.Selectable, false);
    }

    int restPxY;

    internal void ShowMessage(string text, bool error = false, bool warn = false, int durationMs = 3500) {
      if (string.IsNullOrWhiteSpace(text)) { HideToast(); return; }
      bool wasVisible = Visible;
      message = text.Trim();
      isError = error;
      isWarn = warn;
      expiresAt = DateTime.UtcNow.AddMilliseconds(Math.Max(1200, durationMs));
      ResizeToFit();
      Visible = true;
      BringToFront();
      if (!wasVisible && StudioAnimator.AnimationsEnabled && Parent != null && Parent.Visible) {
        int slide = Math.Max(6, (int)Math.Round(10 * dpi));
        int startY = restPxY + slide;
        Top = startY;
        float elapsed = 0f;
        const float dur = 0.14f;
        StudioAnimator.Start(this, "toast-in", dt => {
          if (!Visible || IsDisposed) return false;
          elapsed += dt;
          float p = StudioAnimator.EaseOutCubic(elapsed / dur);
          Top = (int)Math.Round(startY + (restPxY - startY) * p);
          if (elapsed >= dur) { Top = restPxY; return false; }
          return true;
        });
      } else {
        StudioAnimator.Cancel(this, "toast-in");
        Top = restPxY;
      }
      Invalidate();
    }

    internal void HideToast() {
      StudioAnimator.Cancel(this, "toast-in");
      message = null;
      if (Visible) Visible = false;
    }

    internal void CheckExpire() {
      if (Visible && DateTime.UtcNow >= expiresAt) HideToast();
    }

    internal void RefreshTheme() {
      if (Visible) Invalidate();
    }

    void ResizeToFit() {
      if (Parent == null) return;
      float textW;
      using (var g = CreateGraphics()) {
        Begin(g, dpi);
        textW = MeasureLabel(g, message ?? "", 12.5f, false);
      }
      int maxW = Math.Max(240, (int)(Parent.ClientSize.Width / dpi) - 220);
      int logicalW = (int)Math.Min(maxW, Math.Max(140, Math.Ceiling(textW) + 48));
      int logicalH = 34;
      int pxW = (int)Math.Round(logicalW * dpi);
      int pxH = (int)Math.Round(logicalH * dpi);
      int areaLeft = (int)Math.Round(188 * dpi);
      int areaW = Math.Max(pxW, Parent.ClientSize.Width - areaLeft);
      int pxX = areaLeft + (areaW - pxW) / 2;
      restPxY = Parent.ClientSize.Height - pxH - (int)Math.Round(18 * dpi);
      SetBounds(pxX, restPxY, pxW, pxH);
      using (var path = Round(0, 0, pxW, pxH, 16 * dpi)) {
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) StudioAnimator.CancelAll(this);
      base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e) {
      if (string.IsNullOrEmpty(message)) return;
      var g = e.Graphics;
      using (var bg = new SolidBrush(Parent?.BackColor ?? Page)) g.FillRectangle(bg, ClientRectangle);
      Begin(g, dpi);
      float w = Width / dpi, h = Height / dpi;
      Color accent = isError ? Danger : isWarn ? Warn : Success;
      Color fill = IsLight ? Hex(0xFFFFFF) : Hex(0x323232);
      Color stroke = isError ? Danger : isWarn ? Warn : SelectedBorder;
      Box(g, 1, 1, w - 2, h - 2, 16, fill, stroke);
      Dot(g, accent, 16, h / 2f, 4f);
      Label(g, message, 26, 0, w - 34, h, 12.5f, isError ? Danger : Ink, false);
    }
  }
}
