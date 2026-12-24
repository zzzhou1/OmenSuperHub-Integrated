using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
    float hoverT;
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
    internal bool IsPopupOpen => popup.Visible;
    internal void SetIndexSilent(int value) {
      if(value<0 || value>=items.Length)return;
      string nextText=Display(items[value]);
      if(value==index && Text==nextText)return;
      index=value;Text=nextText;
      AccessibleDescription=Text;Invalidate();
    }
    internal void SetItemSilent(string value) {
      int i=Array.IndexOf(items,value);
      if(i>=0)SetIndexSilent(i);
    }
    internal void SetOptions(string[] values,Func<string,string> display,string selected) {
      if(display!=null)Display=display;
      var nextItems=values ?? new string[0];
      bool sameItems=items!=null && items.Length==nextItems.Length;
      if(sameItems) {
        for(int i=0;i<nextItems.Length;i++) {
          if(items[i]!=nextItems[i]){sameItems=false;break;}
        }
      }
      if(!sameItems && !popup.Visible) {
        items=nextItems;
        popup.Items.Clear();
        for(int i=0;i<items.Length;i++) {
          int option=i;popup.Items.Add("",null,(s,e)=>SelectedIndex=option);
        }
      }
      int idx=Array.IndexOf(items,selected);
      if(idx<0 && items.Length>0)idx=0;
      string nextText=idx>=0?Display(items[idx]):"";
      if(index==idx && Text==nextText)return;
      index=idx;
      Text=nextText;
      AccessibleDescription=Text;
      Invalidate();
    }
    internal StudioChoice(float scale,string[] values) {
      items=values;dpi=scale;Cursor=Cursors.Hand;DoubleBuffered=true;
      FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;BackColor=Page;
      AccessibleRole=AccessibleRole.ComboBox;
      popup.Renderer=new StudioMenuRenderer();
      popup.Font=MenuFont;
      popup.Padding=new Padding(0,4,0,4);
      popup.HandleCreated+=(s,e)=>ApplySmallCorners(popup.Handle);
      for(int i=0;i<items.Length;i++){
        int option=i;popup.Items.Add("",null,(s,e)=>SelectedIndex=option);
      }
    }
    void AnimateHover(float target) {
      if(!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this,"hover");
        hoverT=target; Invalidate(); return;
      }
      float start=hoverT, elapsed=0f;
      const float dur=0.083f;
      StudioAnimator.Start(this,"hover",dt=>{
        elapsed+=dt;
        hoverT=start+(target-start)*StudioAnimator.EaseOutCubic(elapsed/dur);
        Invalidate();
        if(elapsed>=dur){hoverT=target;return false;}
        return true;
      });
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);AnimateHover(1f);}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);AnimateHover(0f);}
    protected override void OnMouseDown(MouseEventArgs e){HideFocusCues(this);base.OnMouseDown(e);}
    protected override void OnClick(EventArgs e) {
      base.OnClick(e);
      popup.BackColor=Card;
      popup.Font=MenuFont;
      popup.MinimumSize=new Size(Width,0);
      for(int i=0;i<items.Length;i++){
        var item=(ToolStripMenuItem)popup.Items[i];
        item.Font=MenuFont;
        item.Text=Display(items[i]).Replace("&","&&");
        item.Checked=i==index;
        item.ForeColor=i==index?AccentText:Ink;
        item.Padding=new Padding(12,6,14,6);
      }
      popup.Show(this,new Point(0,Height+2));
    }
    protected override void OnPaint(PaintEventArgs e) {
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);float w=Width/dpi,h=Height/dpi;
      Box(g,1,1,w-2,h-2,ControlRadius,!Enabled?ControlFillDisabled:StudioAnimator.LerpColor(ControlFill,ControlFillHover,hoverT));
      if(Enabled)ControlEdge(g,1,1,w-2,h-2,ControlRadius);
      else Box(g,1,1,w-2,h-2,ControlRadius,Color.Transparent,ControlStroke);
      if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,ControlRadius);
      Label(g,Text,11,0,w-36,h,FontBody,Enabled?Ink:TextDisabled);
      using(var p=new Pen(Enabled?Soft:TextDisabled,1.2f){StartCap=LineCap.Round,EndCap=LineCap.Round})
        g.DrawLines(p,new[]{new PointF(w-21,h/2-2),new PointF(w-16.5f,h/2+2.5f),new PointF(w-12,h/2-2)});
    }
    protected override void Dispose(bool disposing){if(disposing){StudioAnimator.CancelAll(this);popup.Dispose();}base.Dispose(disposing);}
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
      var rect=new RectangleF(5,2,e.Item.Width-10,e.Item.Height-4);
      if(e.Item.Selected && e.Item.Enabled) {
        using(var path=Round(rect.X,rect.Y,rect.Width,rect.Height,4))
        using(var b=new SolidBrush(HoverFill)) g.FillPath(b,path);
      }
      if(e.Item is ToolStripMenuItem mi && mi.Checked) {
        float cy=e.Item.Height/2f;
        using(var pill=Round(7,cy-7.5f,3,15,1.5f))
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
      HandleCreated+=(s,e)=>ApplyScrollTheme(this);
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
    bool hover,dragging,cleanRelease,bubbleShown,keyGestureActive,lastKeyWasAutoRepeat;
    readonly HashSet<Keys> heldAdjustKeys = new HashSet<Keys>();
    readonly HashSet<Keys> suppressedKeys = new HashSet<Keys>();
    Keys gestureKey = Keys.None;
    const int WmKeyDown = 0x0100;
    float dotR = 6f, bubbleAlpha;
    Point bubbleTargetPos;
    LayeredPillWindow dragBubble;
    internal bool IsDragging => dragging || keyGestureActive;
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
    float Track=>Math.Max(40,Width/dpi-(LabelWidth+22));
    void Seek(int x){Value=low+(int)Math.Round((x/dpi-10)*(high-low)/Track);}
    void AnimateDot(float target) {
      if(!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this,"dot");
        dotR=target; Invalidate(); return;
      }
      float start=dotR, elapsed=0f;
      const float dur=0.10f;
      StudioAnimator.Start(this,"dot",dt=>{
        elapsed+=dt;
        dotR=start+(target-start)*StudioAnimator.EaseOutCubic(elapsed/dur);
        Invalidate();
        if(elapsed>=dur){dotR=target;return false;}
        return true;
      });
    }
    void HideDragBubble() {
      StudioAnimator.Cancel(this,"bubble");
      bubbleShown=false;
      bubbleAlpha=0f;
      dragBubble?.HidePopup();
    }
    void UpdateDragBubble() {
      if(!dragging || !IsHandleCreated || !Visible) {
        HideDragBubble();
        return;
      }
      string text=FormatText(current);
      if(string.IsNullOrEmpty(text))return;
      if(dragBubble==null || dragBubble.IsDisposed) dragBubble=new LayeredPillWindow();
      float pad=7f;
      float tw;
      using(var gf=CreateGraphics()){Begin(gf,dpi);tw=MeasureText(gf,text,FontCaption,true,"Segoe UI");}
      float pillW=Math.Max(48f,(float)Math.Ceiling(tw)+20f);
      float pillH=26f;
      int bmpW=Math.Max(16,(int)Math.Ceiling((pillW+pad*2f)*dpi));
      int bmpH=Math.Max(16,(int)Math.Ceiling((pillH+pad*2f+3f)*dpi));
      var bmp=new Bitmap(bmpW,bmpH,PixelFormat.Format32bppPArgb);
      using(var g=Graphics.FromImage(bmp)) {
        g.Clear(Color.Transparent);
        Begin(g,dpi);
        LayeredPillWindow.DrawSoftShadow(g,pad,pad,pillW,pillH,6f,5f,IsLight);
        Color fill=IsLight?Hex(0xFFFFFF):Hex(0x323232);
        Box(g,pad,pad,pillW,pillH,6f,fill,ControlStrokeEdge);
        var st=g.Save();
        g.ResetTransform();
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        using(var f=new Font("Segoe UI",(float)Math.Round(FontCaption*dpi),FontStyle.Bold,GraphicsUnit.Pixel))
        using(var br=new SolidBrush(Ink))
        using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap}) {
          g.DrawString(text,f,br,new RectangleF(pad*dpi,pad*dpi,pillW*dpi,pillH*dpi),fmt);
        }
        g.Restore(st);
      }
      float thumbLogicalX=10f+Track*(current-low)/(high-low);
      Point thumbScreen=PointToScreen(new Point((int)Math.Round(thumbLogicalX*dpi),(int)Math.Round((Height/dpi/2f-10f)*dpi)));
      int sx=thumbScreen.X-bmpW/2;
      int sy=thumbScreen.Y-(int)Math.Round(28f*dpi)-(int)Math.Round(pad*dpi);
      bubbleTargetPos=new Point(sx,sy);
      var owner=FindForm();
      if(!bubbleShown) {
        bubbleShown=true;
        if(StudioAnimator.AnimationsEnabled) {
          bubbleAlpha=0f;
          int startY=sy+(int)Math.Round(4f*dpi);
          dragBubble.Present(owner,bmp,new Point(sx,startY),0);
          float elapsed=0f;
          const float dur=0.09f;
          StudioAnimator.Start(this,"bubble",dt=>{
            if(!dragging || dragBubble==null || dragBubble.IsDisposed || !dragBubble.Visible) return false;
            elapsed+=dt;
            float p=StudioAnimator.EaseOutCubic(elapsed/dur);
            bubbleAlpha=p;
            int curY=bubbleTargetPos.Y+(int)Math.Round((1f-p)*4f*dpi);
            dragBubble.RepositionAndFade(new Point(bubbleTargetPos.X,curY),(byte)Math.Round(255f*p));
            if(elapsed>=dur){bubbleAlpha=1f;dragBubble.RepositionAndFade(bubbleTargetPos,255);return false;}
            return true;
          });
        } else {
          bubbleAlpha=1f;
          dragBubble.Present(owner,bmp,bubbleTargetPos,255);
        }
      } else {
        byte a=(byte)Math.Max(1,Math.Min(255,(int)Math.Round(255f*bubbleAlpha)));
        int curY=sy+(int)Math.Round((1f-bubbleAlpha)*4f*dpi);
        dragBubble.Present(owner,bmp,new Point(sx,curY),a);
      }
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;AnimateDot(dragging?5f:(Enabled?7f:6f));}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;AnimateDot(dragging?5f:6f);}
    protected override void OnMouseDown(MouseEventArgs e){
      HideFocusCues(this);
      base.OnMouseDown(e);
      if(!Enabled || e.Button!=MouseButtons.Left || e.X/dpi>Track+20)return;
      if(keyGestureActive) CancelKeyGesture();
      Focus();gestureStart=current;cleanRelease=false;Capture=true;dragging=true;AnimateDot(5f);BeginGesture?.Invoke();Seek(e.X);UpdateDragBubble();Invalidate();
    }
    protected override void OnMouseWheel(MouseEventArgs e) {
      // Never modify hardware values via wheel; block page scroll while actively dragging a slider.
      if(dragging && e is HandledMouseEventArgs h) { h.Handled=true; return; }
      base.OnMouseWheel(e);
    }
    protected override void OnMouseMove(MouseEventArgs e){
      base.OnMouseMove(e);if(Capture && e.Button==MouseButtons.Left){Seek(e.X);UpdateDragBubble();}
    }
    protected override void OnMouseUp(MouseEventArgs e){
      base.OnMouseUp(e);
      if(dragging && e.Button==MouseButtons.Left) {
        cleanRelease=true;
        dragging=false;
        Capture=false;
        HideDragBubble();
        AnimateDot(hover && Enabled?7f:6f);
        EndGesture?.Invoke();
        Committed?.Invoke(current);
        Invalidate();
      }
    }
    protected override void WndProc(ref Message m) {
      if(m.Msg==WmKeyDown)
        lastKeyWasAutoRepeat=(((long)m.LParam >> 30) & 1L)!=0;
      base.WndProc(ref m);
    }
    internal void CancelActiveGesture() {
      CancelDrag();
      CancelKeyGesture();
    }
    void CancelKeyGesture() {
      foreach(var k in heldAdjustKeys) suppressedKeys.Add(k);
      if(gestureKey!=Keys.None) suppressedKeys.Add(gestureKey);
      gestureKey=Keys.None;
      if(!keyGestureActive)return;
      keyGestureActive=false;
      EndGesture?.Invoke();
      SetValueSilent(gestureStart);
      Cancelled?.Invoke();
      Invalidate();
    }
    void CancelDrag() {
      if(!dragging)return;
      dragging=false;
      cleanRelease=false;
      if(Capture)Capture=false;
      HideDragBubble();
      AnimateDot(hover && Enabled?7f:6f);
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
    static bool IsAdjustKey(Keys k) =>
      k==Keys.Left || k==Keys.Right || k==Keys.Up || k==Keys.Down || k==Keys.Home || k==Keys.End;
    protected override void OnKeyDown(KeyEventArgs e){
      if(!Enabled){base.OnKeyDown(e);return;}
      int d=Math.Max(1,Step);
      if(dragging) {
        if(e.KeyCode==Keys.Escape) { CancelDrag(); e.Handled=true; return; }
        if(IsAdjustKey(e.KeyCode)) {
          heldAdjustKeys.Add(e.KeyCode);
          suppressedKeys.Add(e.KeyCode);
          e.Handled=true; return;
        }
        if(e.KeyCode==Keys.Enter) {
          e.Handled=true; return;
        }
        base.OnKeyDown(e); return;
      }
      if(e.KeyCode==Keys.Escape && keyGestureActive) {
        CancelKeyGesture();e.Handled=true;return;
      }
      if(IsAdjustKey(e.KeyCode)) {
        bool isFreshPress=!lastKeyWasAutoRepeat && !heldAdjustKeys.Contains(e.KeyCode);
        heldAdjustKeys.Add(e.KeyCode);
        // Block held-key auto-repeat after CancelKeyGesture (Esc or preset switch) until physical KeyUp.
        if(suppressedKeys.Contains(e.KeyCode)) { e.Handled=true; return; }
        if(!keyGestureActive) {
          if(lastKeyWasAutoRepeat) { e.Handled=true; return; }
          keyGestureActive=true;
          gestureKey=e.KeyCode;
          gestureStart=current;
          BeginGesture?.Invoke();
        } else if(isFreshPress) {
          gestureKey=e.KeyCode;
        }
        if(e.KeyCode==Keys.Left || e.KeyCode==Keys.Down) Value-=d;
        else if(e.KeyCode==Keys.Right || e.KeyCode==Keys.Up) Value+=d;
        else if(e.KeyCode==Keys.Home) Value=low;
        else if(e.KeyCode==Keys.End) Value=high;
        e.Handled=true;
      } else if(e.KeyCode==Keys.Enter){
        if(!keyGestureActive) {
          if(lastKeyWasAutoRepeat) { e.Handled=true; return; }
          BeginGesture?.Invoke(); EndGesture?.Invoke();
        } else {
          keyGestureActive=false;
          gestureKey=Keys.None;
          foreach(var k in heldAdjustKeys) suppressedKeys.Add(k);
          EndGesture?.Invoke();
        }
        Committed?.Invoke(current);
        e.Handled=true;
      } else base.OnKeyDown(e);
    }
    protected override void OnKeyUp(KeyEventArgs e) {
      base.OnKeyUp(e);
      if(IsAdjustKey(e.KeyCode)) heldAdjustKeys.Remove(e.KeyCode);
      if(suppressedKeys.Remove(e.KeyCode)) return;
      if(!Enabled || dragging)return;
      if(keyGestureActive && IsAdjustKey(e.KeyCode) && e.KeyCode==gestureKey) {
        keyGestureActive=false;
        gestureKey=Keys.None;
        // Suppress any remaining older held adjust keys until physically released.
        foreach(var k in heldAdjustKeys) suppressedKeys.Add(k);
        EndGesture?.Invoke();
        Committed?.Invoke(current);
      }
    }
    protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e){
      base.OnLostFocus(e);
      if(keyGestureActive) CancelKeyGesture();
      heldAdjustKeys.Clear();
      suppressedKeys.Clear();
      gestureKey=Keys.None;
      Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e){
      var g=e.Graphics;
      using(var bg=new SolidBrush(BackColor))g.FillRectangle(bg,ClientRectangle);
      Begin(g,dpi);
      Color c=Enabled?accent():TextDisabled;
      float y=Height/dpi/2,x=10+Track*(current-low)/(high-low);
      Box(g,10,y-2,Track,4,2,Enabled?SliderRail:TrackBg);
      if(x>10)Box(g,10,y-2,x-10,4,2,c);
      if(Focused && ShowFocusCues) FocusRing(g,2,2,Track+16,Height/dpi-4,ControlRadius);
      Box(g,x-10,y-10,20,20,10,Enabled?ThumbFill:DisabledFill);
      ControlEdge(g,x-10,y-10,20,20,10);
      Dot(g,c,x,y,dotR);
      Label(g,FormatText(current),Track+21,0,LabelWidth,y*2,FontBody,Enabled?Ink:TextDisabled,false,StringAlignment.Far,"Segoe UI");
    }
    protected override void OnVisibleChanged(EventArgs e) {
      base.OnVisibleChanged(e);
      if(!Visible) CancelActiveGesture();
    }
    protected override void OnEnabledChanged(EventArgs e) {
      base.OnEnabledChanged(e);
      if(!Enabled) CancelActiveGesture();
      Invalidate();
    }
    protected override void Dispose(bool disposing) {
      if(disposing) {
        StudioAnimator.CancelAll(this);
        dragBubble?.Dispose();
        dragBubble=null;
      }
      base.Dispose(disposing);
    }
  }

  // Fluent 2 Segmented Control for mutually exclusive choices (e.g. Auto | Max | Manual) with smooth pill glide.
  internal sealed class StudioSegmented : Control {
    readonly float dpi;
    string[] labels;
    int selected, hoverIdx = -1, lastHoverIdx = -1;
    float animPos, hoverT;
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
    internal float FontSize = FontBody;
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
    void AnimateHover(float target) {
      if(!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this,"hover");
        hoverT=target; Invalidate(); return;
      }
      float start=hoverT, elapsed=0f;
      const float dur=0.083f;
      StudioAnimator.Start(this,"hover",dt=>{
        elapsed+=dt;
        hoverT=start+(target-start)*StudioAnimator.EaseOutCubic(elapsed/dur);
        Invalidate();
        if(elapsed>=dur){hoverT=target;return false;}
        return true;
      });
    }
    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      int h=Hit(e.X);
      if(h!=hoverIdx){
        hoverIdx=h;
        if(h>=0 && h!=selected){lastHoverIdx=h;AnimateHover(1f);}
        else AnimateHover(0f);
      }
    }
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);if(hoverIdx!=-1){hoverIdx=-1;AnimateHover(0f);}}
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
      Box(g,1,1,w-2,h-2,ControlRadius+2,SegTrackFill,ControlStroke);
      if(labels.Length==0)return;
      float innerW=w-6, seg=innerW/labels.Length;
      int drawHover=hoverIdx>=0 && hoverIdx!=selected ? hoverIdx : (hoverT>0.01f && lastHoverIdx!=selected ? lastHoverIdx : -1);
      if(drawHover>=0 && drawHover<labels.Length && Enabled && hoverT>0.01f) {
        Color hf=StudioAnimator.LerpColor(Color.FromArgb(0,HoverFill),HoverFill,hoverT);
        Box(g,3+drawHover*seg,3,seg,h-6,ControlRadius,hf);
      }
      if(selected>=0 && selected<labels.Length) {
        float pillX=3+Math.Max(0,Math.Min(labels.Length-1,animPos))*seg;
        Box(g,pillX,3,seg,h-6,ControlRadius,Enabled?SegPillFill:ControlFillDisabled);
        if(Enabled) ControlEdge(g,pillX,3,seg,h-6,ControlRadius);
        else Box(g,pillX,3,seg,h-6,ControlRadius,Color.Transparent,ControlStroke);
        float indW=Math.Min(16f,Math.Max(10f,seg-14f));
        Box(g,pillX+(seg-indW)/2f,h-5.8f,indW,2.6f,1.3f,Enabled?Mint:TextDisabled);
      }
      for(int i=0;i<labels.Length;i++) {
        float x=3+i*seg;
        bool isSel=i==selected;
        Label(g,labels[i],x,1,seg,h-6.5f,FontSize,!Enabled?TextDisabled:isSel?Ink:Muted,false,StringAlignment.Center);
      }
      if(Focused && ShowFocusCues) FocusRing(g,1,1,w-2,h-2,ControlRadius+2);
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
    bool down;
    float hoverT;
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
      popup.Font = MenuFont;
      popup.Padding = new Padding(0, 4, 0, 4);
      popup.HandleCreated += (s, e) => ApplySmallCorners(popup.Handle);

      slotKeys = CurveLibrary.Slots;
      slotNames = new string[slotKeys.Length];
      menuItems = new ToolStripMenuItem[slotKeys.Length];
      for (int i = 0; i < slotKeys.Length; i++) {
        string key = slotKeys[i];
        slotNames[i] = key;
        var mi = new ToolStripMenuItem(key) { Font = MenuFont, Padding = new Padding(14, 6, 16, 6) };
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

    void AnimateHover(float target) {
      if (!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this, "hover");
        hoverT = target; Invalidate(); return;
      }
      float start = hoverT, elapsed = 0f;
      const float dur = 0.083f;
      StudioAnimator.Start(this, "hover", dt => {
        elapsed += dt;
        hoverT = start + (target - start) * StudioAnimator.EaseOutCubic(elapsed / dur);
        Invalidate();
        if (elapsed >= dur) { hoverT = target; return false; }
        return true;
      });
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); AnimateHover(1f); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); down = false; AnimateHover(0f); }
    protected override void OnMouseDown(MouseEventArgs e) { HideFocusCues(this); base.OnMouseDown(e); down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }

    protected override void OnClick(EventArgs e) {
      base.OnClick(e);
      if (!Enabled || menuItems.Length == 0) return;
      popup.BackColor = Card;
      popup.Font = MenuFont;
      popup.MinimumSize = new Size(Width, 0);
      for (int i = 0; i < menuItems.Length; i++) {
        bool isCur = slotKeys[i] == currentKey;
        var mi = menuItems[i];
        mi.Font = MenuFont;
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
      Color fill = !Enabled ? ControlFillDisabled : down ? ControlFillPressed : StudioAnimator.LerpColor(ControlFill, ControlFillHover, hoverT);
      Box(g, 1, 1, w - 2, h - 2, ControlRadius, fill);
      if (Enabled) ControlEdge(g, 1, 1, w - 2, h - 2, ControlRadius);
      else Box(g, 1, 1, w - 2, h - 2, ControlRadius, Color.Transparent, ControlStroke);
      if (Focused && ShowFocusCues) FocusRing(g, 1, 1, w - 2, h - 2, ControlRadius);

      string prefix = "当前预设 · ";
      float prefixW = (float)Math.Ceiling(MeasureLabel(g, prefix, FontCaption, false)) + 2;
      float x = 12;
      Label(g, prefix, x, 0, prefixW, h, FontCaption, !Enabled ? TextDisabled : Muted);
      float nameX = x + prefixW - 4;
      float nameW = Math.Max(20, w - nameX - 24);
      Label(g, currentName, nameX, 0, nameW, h, FontBody, !Enabled ? TextDisabled : Ink, false);

      using (var p = new Pen(!Enabled ? TextDisabled : Soft, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        g.DrawLines(p, new[] { new PointF(w - 19, h / 2 - 2), new PointF(w - 14.5f, h / 2 + 2.5f), new PointF(w - 10, h / 2 - 2) });
    }

    protected override void Dispose(bool disposing) {
      if (disposing) { StudioAnimator.CancelAll(this); popup.Dispose(); }
      base.Dispose(disposing);
    }
  }

  // Whole-row focusable Fluent 2 expander header for collapsible cards (120ms rotating chevron + 83ms hover fade).
  internal sealed class StudioExpanderHeader : Control {
    readonly float dpi;
    bool down, expanded;
    float hoverT, chevronAngle;
    internal string Title = "";
    internal string CollapsedHint = "";
    internal string BadgeText = "";
    internal Color? BadgeTint, BadgeInk;
    internal string MetaText = "";
    internal bool Expanded {
      get => expanded;
      set {
        if (expanded == value) return;
        expanded = value;
        float target = expanded ? 90f : 0f;
        if (!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
          StudioAnimator.Cancel(this, "chevron");
          chevronAngle = target;
          Invalidate();
          return;
        }
        float start = chevronAngle, elapsed = 0f;
        const float dur = 0.12f;
        StudioAnimator.Start(this, "chevron", dt => {
          elapsed += dt;
          chevronAngle = start + (target - start) * StudioAnimator.EaseOutCubic(elapsed / dur);
          Invalidate();
          if (elapsed >= dur) { chevronAngle = target; return false; }
          return true;
        });
      }
    }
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

    void AnimateHover(float target) {
      if (!IsHandleCreated || !Visible || !StudioAnimator.AnimationsEnabled) {
        StudioAnimator.Cancel(this, "hover");
        hoverT = target; Invalidate(); return;
      }
      float start = hoverT, elapsed = 0f;
      const float dur = 0.083f;
      StudioAnimator.Start(this, "hover", dt => {
        elapsed += dt;
        hoverT = start + (target - start) * StudioAnimator.EaseOutCubic(elapsed / dur);
        Invalidate();
        if (elapsed >= dur) { hoverT = target; return false; }
        return true;
      });
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); AnimateHover(1f); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); down = false; AnimateHover(0f); }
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
      if (down) Box(g, 2, 2, w - 4, h - 4, 6, ControlFillPressed);
      else if (hoverT > 0.01f) Box(g, 2, 2, w - 4, h - 4, 6, StudioAnimator.LerpColor(Color.FromArgb(0, HoverFill), HoverFill, hoverT));
      if (Focused && ShowFocusCues) FocusRing(g, 2, 2, w - 4, h - 4, 6);

      // Draw crisp rotating vector chevron (0° right -> 90° down over 120ms)
      var st = g.Save();
      float cx = 20f, cy = h / 2f;
      g.TranslateTransform(cx, cy);
      g.RotateTransform(chevronAngle);
      using (var p = new Pen(Muted, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) {
        g.DrawLines(p, new[] { new PointF(-2f, -4f), new PointF(2.5f, 0f), new PointF(-2f, 4f) });
      }
      g.Restore(st);

      float titleW = (float)Math.Ceiling(MeasureLabel(g, Title, FontCardTitle, true)) + 6;
      Label(g, Title, 34, 0, titleW, h, FontCardTitle, Ink, true);

      float rightEdge = w - (Expanded ? RightReserve : CollapsedReserve);
      float afterTitle = 34 + titleW + 4;

      if (!Expanded) {
        if (!string.IsNullOrEmpty(CollapsedHint) && rightEdge > afterTitle + 20)
          Label(g, CollapsedHint, afterTitle, 1, rightEdge - afterTitle - 8, h, FontCaption, Soft);
      } else {
        float badgeEnd = afterTitle;
        if (!string.IsNullOrEmpty(BadgeText) && rightEdge > afterTitle + 40) {
          float bw = Badge(g, BadgeText, afterTitle, (h - 22) / 2f, BadgeTint, BadgeInk, Math.Min(180, rightEdge - afterTitle - 8));
          badgeEnd = afterTitle + bw + 8;
        }
        if (!string.IsNullOrEmpty(MetaText) && rightEdge > badgeEnd + 40) {
          Label(g, MetaText, badgeEnd, 1, rightEdge - badgeEnd - 8, h, FontCaption, Soft, false, StringAlignment.Far);
        }
      }
    }

    protected override void Dispose(bool disposing) {
      if (disposing) StudioAnimator.CancelAll(this);
      base.Dispose(disposing);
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
            if (p is IStudioWheelTarget wt) {
              wt.ForwardMouseWheel(delta);
              return;
            }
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

  // Anti-aliased shadowed Fluent 2 floating toast pill backed by WS_EX_LAYERED + UpdateLayeredWindow.
  // Eliminates jagged Region clipping and floats cleanly with soft 8px elevation shadow and fade/slide transitions.
  internal sealed class StudioToast : Control {
    readonly float dpi;
    LayeredPillWindow popup;
    Form trackedOwner;
    string message;
    bool isError, isWarn, toastVisible, fadingOut;
    DateTime expiresAt;
    int bmpW, bmpH;
    float currentSlideY;
    byte currentAlpha;
    const float ShadowPad = 12f;

    internal bool IsToastVisible => toastVisible;
    internal Form PopupWindow => popup;

    internal StudioToast(float scale) {
      dpi = scale;
      TabStop = false;
      Visible = false;
      Size = Size.Empty;
      SetStyle(ControlStyles.Selectable, false);
    }

    void HookOwner(Form owner) {
      if (ReferenceEquals(trackedOwner, owner)) return;
      UnhookOwner();
      trackedOwner = owner;
      if (trackedOwner != null) {
        trackedOwner.LocationChanged += OnOwnerGeometryChanged;
        trackedOwner.SizeChanged += OnOwnerGeometryChanged;
        trackedOwner.VisibleChanged += OnOwnerVisibilityChanged;
      }
    }

    void UnhookOwner() {
      if (trackedOwner == null) return;
      trackedOwner.LocationChanged -= OnOwnerGeometryChanged;
      trackedOwner.SizeChanged -= OnOwnerGeometryChanged;
      trackedOwner.VisibleChanged -= OnOwnerVisibilityChanged;
      trackedOwner = null;
    }

    void OnOwnerGeometryChanged(object sender, EventArgs e) {
      if (!toastVisible || trackedOwner == null || trackedOwner.IsDisposed) return;
      if (trackedOwner.WindowState == FormWindowState.Minimized || !trackedOwner.Visible) {
        popup?.HidePopup();
        return;
      }
      popup?.RepositionAndFade(ComputeScreenPos(currentSlideY), currentAlpha);
    }

    void OnOwnerVisibilityChanged(object sender, EventArgs e) {
      if (!toastVisible || trackedOwner == null || trackedOwner.IsDisposed) return;
      if (!trackedOwner.Visible || trackedOwner.WindowState == FormWindowState.Minimized) {
        HideToast();
      }
    }

    Point ComputeScreenPos(float extraYLogical) {
      Control host = Parent;
      if (host == null || host.IsDisposed || !host.IsHandleCreated) return Point.Empty;
      int areaLeft = (int)Math.Round(188 * dpi);
      int areaW = Math.Max(bmpW, host.ClientSize.Width - areaLeft);
      int localX = areaLeft + (areaW - bmpW) / 2;
      int localY = host.ClientSize.Height - bmpH - (int)Math.Round((18f - ShadowPad - extraYLogical) * dpi);
      return host.PointToScreen(new Point(localX, localY));
    }

    Bitmap RenderToastBitmap() {
      Control host = Parent;
      float textW;
      using (var g = (host != null && !host.IsDisposed ? host.CreateGraphics() : CreateGraphics()))
      using (var f = new Font("Microsoft YaHei UI", (float)Math.Round(12.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel)) {
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        textW = g.MeasureString(message ?? "", f, PointF.Empty, StringFormat.GenericDefault).Width / dpi;
      }
      int maxW = host != null ? Math.Max(260, (int)(host.ClientSize.Width / dpi) - 216) : 540;
      float pillW = (float)Math.Min(maxW, Math.Max(148, Math.Ceiling(textW) + 46));
      float pillH = 36f;
      bmpW = Math.Max(32, (int)Math.Ceiling((pillW + ShadowPad * 2f) * dpi));
      bmpH = Math.Max(32, (int)Math.Ceiling((pillH + ShadowPad * 2f + 4f) * dpi));

      var bmp = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppPArgb);
      using (var g = Graphics.FromImage(bmp)) {
        g.Clear(Color.Transparent);
        Begin(g, dpi);
        LayeredPillWindow.DrawSoftShadow(g, ShadowPad, ShadowPad, pillW, pillH, 18f, 8f, IsLight);
        Color accent = isError ? Danger : isWarn ? Warn : Success;
        Color fill = IsLight ? Hex(0xFFFFFF) : Hex(0x323232);
        Color stroke = isError ? Color.FromArgb(140, Danger) : isWarn ? Color.FromArgb(140, Warn) : ControlStrokeEdge;
        Box(g, ShadowPad, ShadowPad, pillW, pillH, 18f, fill, stroke);
        Dot(g, accent, ShadowPad + 16f, ShadowPad + pillH / 2f, 4f);

        var st = g.Save();
        g.ResetTransform();
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var f = new Font("Microsoft YaHei UI", (float)Math.Round(12.5f * dpi), FontStyle.Regular, GraphicsUnit.Pixel))
        using (var br = new SolidBrush(isError ? Danger : Ink))
        using (var fmt = new StringFormat {
          Alignment = StringAlignment.Near,
          LineAlignment = StringAlignment.Center,
          Trimming = StringTrimming.EllipsisCharacter,
          FormatFlags = StringFormatFlags.NoWrap
        }) {
          g.DrawString(message ?? "", f, br,
            new RectangleF((ShadowPad + 27f) * dpi, ShadowPad * dpi, Math.Max(10f, (pillW - 36f) * dpi), pillH * dpi), fmt);
        }
        g.Restore(st);
      }
      return bmp;
    }

    internal void ShowMessage(string text, bool error = false, bool warn = false, int durationMs = 3500) {
      if (string.IsNullOrWhiteSpace(text)) { HideToast(); return; }
      var owner = FindForm();
      if (owner == null || owner.IsDisposed || !owner.Visible || owner.WindowState == FormWindowState.Minimized) return;
      HookOwner(owner);

      bool wasVisible = toastVisible && !fadingOut;
      message = text.Trim();
      isError = error;
      isWarn = warn;
      fadingOut = false;
      toastVisible = true;
      expiresAt = DateTime.UtcNow.AddMilliseconds(Math.Max(1200, durationMs));

      if (popup == null || popup.IsDisposed) popup = new LayeredPillWindow();
      var bmp = RenderToastBitmap();
      StudioAnimator.Cancel(this, "toast-anim");

      if (!wasVisible && StudioAnimator.AnimationsEnabled) {
        currentSlideY = 10f;
        currentAlpha = 1;
        popup.Present(owner, bmp, ComputeScreenPos(currentSlideY), currentAlpha);
        float elapsed = 0f;
        const float dur = 0.145f;
        StudioAnimator.Start(this, "toast-anim", dt => {
          if (!toastVisible || fadingOut || IsDisposed || owner.IsDisposed || !owner.Visible) return false;
          elapsed += dt;
          float p = StudioAnimator.EaseOutCubic(elapsed / dur);
          currentSlideY = 10f * (1f - p);
          currentAlpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(255f * p)));
          popup.RepositionAndFade(ComputeScreenPos(currentSlideY), currentAlpha);
          if (elapsed >= dur) {
            currentSlideY = 0f;
            currentAlpha = 255;
            popup.RepositionAndFade(ComputeScreenPos(0f), 255);
            return false;
          }
          return true;
        });
      } else {
        currentSlideY = 0f;
        currentAlpha = 255;
        popup.Present(owner, bmp, ComputeScreenPos(0f), 255);
      }
    }

    internal void HideToast() {
      StudioAnimator.Cancel(this, "toast-anim");
      fadingOut = false;
      toastVisible = false;
      message = null;
      popup?.HidePopup();
    }

    internal void CheckExpire() {
      if (!toastVisible || fadingOut || DateTime.UtcNow < expiresAt) return;
      if (!StudioAnimator.AnimationsEnabled || popup == null || popup.IsDisposed) {
        HideToast();
        return;
      }
      fadingOut = true;
      float elapsed = 0f;
      const float dur = 0.18f;
      byte startA = currentAlpha;
      StudioAnimator.Start(this, "toast-anim", dt => {
        if (!fadingOut || IsDisposed || popup == null || popup.IsDisposed) return false;
        elapsed += dt;
        float p = StudioAnimator.EaseOutCubic(elapsed / dur);
        currentAlpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(startA * (1f - p))));
        currentSlideY = 4f * p;
        if (elapsed >= dur || currentAlpha == 0) {
          HideToast();
          return false;
        }
        popup.RepositionAndFade(ComputeScreenPos(currentSlideY), currentAlpha);
        return true;
      });
    }

    internal void RefreshTheme() {
      if (!toastVisible || fadingOut || string.IsNullOrEmpty(message) || popup == null || popup.IsDisposed) return;
      var owner = FindForm();
      if (owner == null || owner.IsDisposed || !owner.Visible) return;
      popup.Present(owner, RenderToastBitmap(), ComputeScreenPos(currentSlideY), currentAlpha);
    }

    protected override void Dispose(bool disposing) {
      if (disposing) {
        StudioAnimator.CancelAll(this);
        UnhookOwner();
        popup?.Dispose();
        popup = null;
      }
      base.Dispose(disposing);
    }
  }
}
