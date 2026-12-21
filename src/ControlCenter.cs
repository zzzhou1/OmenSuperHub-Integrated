using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using static OmenSuperHub.StudioUi;

namespace OmenSuperHub {
  internal sealed class CenterState {
    internal string Preset,Curve;
    internal Dictionary<string,string> Names;
    internal OverlayLayout Layout;
    internal int Size;
    internal bool Notices;
    internal MonitorSample Reading;
  }

  internal sealed class ControlCenter : Form {
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool PrintWindow(IntPtr hwnd,IntPtr hdcBlt,uint nFlags);
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool SetWindowPos(IntPtr hWnd,IntPtr hWndInsertAfter,int x,int y,int cx,int cy,uint uFlags);
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left,Top,Right,Bottom; }
    const int WmDpiChanged = 0x02E0;
    const uint SwpNoZOrder = 0x0004, SwpNoActivate = 0x0010;

    readonly bool preview;
    readonly float dpi=Dpi();
    readonly Timer refresh=new Timer{Interval=1000};
    readonly Timer breathTimer=new Timer{Interval=33};
    readonly List<StudioButton> slots=new List<StudioButton>();
    readonly List<StudioButton> railButtons=new List<StudioButton>();
    readonly Dictionary<string,StudioButton> navByTab=new Dictionary<string,StudioButton>();
    readonly Dictionary<StudioButton,float> navLogicalY=new Dictionary<StudioButton,float>();
    readonly Dictionary<string,float> navYByTab=new Dictionary<string,float>();
    float pillTop=106f, pillBottom=122f;
    readonly List<StudioButton> cardButtons=new List<StudioButton>();
    readonly List<Control> homeControls=new List<Control>();
    readonly StudioButton mode,pause,background,quick,fanManageBtn;
    readonly CenterTrend graph;
    readonly Canvas page=new Canvas();
    readonly CenterFanPage fanPage;
    readonly CenterPerfPage perfPage;
    readonly CenterOverlayPage overlayPage;
    readonly CenterKeysPage keysPage;
    readonly CenterSettingsPage settingsPage;
    readonly StudioToast toast;
    readonly TabCurtain curtain;
    readonly StudioToolTip help=new StudioToolTip(380,120);
    readonly ContextMenuStrip slotMenu=new ContextMenuStrip{ShowImageMargin=false};
    internal Func<CenterState> Snapshot;
    internal Action<string> Command;
    internal Action<ToolStripMenuItem,string> PopulateCurves;
    IControlActions actions;
    internal IControlActions Actions {
      get => actions;
      set {
        if(actions!=null)actions.StateChanged-=OnActionsStateChanged;
        actions=value;
        fanPage.Bind(actions);
        perfPage.Bind(actions);
        overlayPage.Bind(actions);
        keysPage.Bind(actions);
        settingsPage.Bind(actions);
        if(actions!=null)actions.StateChanged+=OnActionsStateChanged;
      }
    }
    readonly ToolStripMenuItem curves=new ToolStripMenuItem();
    CenterState state;
    ControlSnapshot liveSnap;
    string activeTab="home", lastPresetKey, contextSlot, lastPreviewKey, lastHomeTip;
    string lastSummaryRenderKey, lastStatusRenderKey;
    bool? lastLiveFresh;
    float dispFanFrac, dispRamFrac, breathVal;
    bool metricsAnimInit;
    int breathStartTicks;
    Bitmap sky,frame,brandIcon;
    bool light, presetSwitchInProgress;
    int homeHoverZone; // 0=none, 1=summary, 2=liveStatus
    internal string ActivePreset => state?.Preset;
    internal string ActiveTab => activeTab;
    sealed class Canvas:Panel{internal Canvas(){DoubleBuffered=true;}}

    // Offscreen 1:1 physical snapshot overlay for flicker-free 160ms "+8px slide-up + fade-in" tab transition.
    sealed class TabCurtain : Control {
      readonly float dpi;
      Bitmap snap;
      float progress;
      internal Action Dismissed;
      internal TabCurtain(float scale) {
        dpi=scale; DoubleBuffered=true; Visible=false; TabStop=false;
        SetStyle(ControlStyles.Selectable,false);
      }
      internal void BeginTransition(Bitmap targetBmp) {
        snap?.Dispose();
        snap=targetBmp;
        progress=0.15f;
        Visible=true;
        BringToFront();
        Invalidate();
      }
      internal void SetProgress(float p) {
        progress=Math.Max(0f,Math.Min(1f,p));
        Invalidate();
      }
      internal void Finish() {
        if(Visible)Visible=false;
        snap?.Dispose();
        snap=null;
      }
      protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        Dismissed?.Invoke();
      }
      protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        var st=g.Save();
        Begin(g,dpi);
        g.TranslateTransform(-188,0);
        PaintMicaCanvas(g,1032,674);
        g.Restore(st);
        if(snap==null)return;
        int yOff=(int)Math.Round((1f-progress)*8f*dpi);
        using(var ia=new ImageAttributes()) {
          var cm=new ColorMatrix{Matrix33=progress};
          ia.SetColorMatrix(cm,ColorMatrixFlag.Default,ColorAdjustType.Bitmap);
          var dst=new Rectangle(0,yOff,snap.Width,snap.Height);
          g.DrawImage(snap,dst,0,0,snap.Width,snap.Height,GraphicsUnit.Pixel,ia);
        }
      }
      protected override void Dispose(bool disposing) {
        if(disposing){snap?.Dispose();snap=null;}
        base.Dispose(disposing);
      }
    }

    internal ControlCenter(bool trial) {
      CaptionTheme(this);
      preview=trial;
      light=IsLight;
      Text=preview?"OSH  ·  控制中心    /    只读试用":"OSH  ·  控制中心";
      Icon=Properties.Resources.fan;
      try {
        int iconPx=Math.Max(32,Px(36));
        using(var ico=new Icon(Properties.Resources.fan,new Size(iconPx,iconPx)))
          brandIcon=ico.ToBitmap();
      } catch { }
      BackColor=Page;
      StartPosition=FormStartPosition.CenterScreen;
      AutoScaleMode=AutoScaleMode.None;
      FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
      AutoScroll=true;
      ClientSize=new Size(Px(1032),Px(674));
      page.BackColor=Page;page.Size=ClientSize;page.Paint+=PaintPage;
      page.MouseMove+=OnPageMouseMove;
      page.MouseLeave+=(s,e)=>{if(homeHoverZone!=0){homeHoverZone=0;if(!string.IsNullOrEmpty(lastHomeTip)){lastHomeTip="";help.SetToolTip(page,"");}}};
      Controls.Add(page);
      var work=Screen.FromPoint(Cursor.Position).WorkingArea;
      Size=new Size(Math.Min(Width,work.Width),Math.Min(Height,work.Height));

      // 7-item consensus Fluent 2 navigation rail
      var navItems=new (string id,string label,string glyph,int y,bool isPage,bool external)[] {
        ("home",    "监控总览",   "home",     96,  true,  false),
        ("fan",     "风扇与散热", "fan",      138, true,  false),
        ("perf",    "性能调校",   "perf",     180, true,  false),
        ("overlay", "悬浮窗",     "overlay",  222, true,  false),
        ("history", "硬件历史",   "history",  298, false, true),
        ("keys",    "键位设置",   "keys",     340, true,  false),
        ("settings","系统与设置", "settings", 382, true,  false)
      };
      foreach(var nav in navItems) {
        string id=nav.id;
        bool isPage=nav.isPage;
        var b=ButtonAt(nav.label,nav.glyph,12,nav.y,156,36,()=> {
          if(isPage)SelectTab(id);
          else Run(id);
        },Rail);
        b.FlatRail=true;
        b.ExternalMark=nav.external;
        b.Active=id=="home";
        b.ExternalRailPill=GetRailPillForButton;
        navLogicalY[b]=nav.y;
        if(isPage) {
          navYByTab[id]=nav.y;
        }
        railButtons.Add(b);
        if(isPage)navByTab[id]=b;
        if(id=="home")help.SetToolTip(b,"返回实时温度趋势 (Ctrl+1)");
        else if(id=="fan")help.SetToolTip(b,"风扇曲线、手动转速与除尘维护 (Ctrl+2)");
        else if(id=="perf")help.SetToolTip(b,"CPU/TPP/GPU 功耗、限帧与显卡输出 (Ctrl+3)");
        else if(id=="overlay")help.SetToolTip(b,"桌面硬件监控悬浮窗设置 (Ctrl+4)");
        else if(id=="history")help.SetToolTip(b,"打开 7 天硬件历史与预设对比独立窗口 (Ctrl+H)");
        else if(id=="keys")help.SetToolTip(b,"OMEN 物理键与全局系统快捷键 (Ctrl+5)");
        else if(id=="settings")help.SetToolTip(b,"硬件采集、托盘偏好与按需诊断 (Ctrl+6)");
      }

      if(curves.DropDown is ToolStripDropDownMenu cdd) {
        cdd.ShowImageMargin=false;
        cdd.ShowCheckMargin=false;
      }
      curves.DropDown.Font=MenuFont;
      curves.DropDown.Padding=new Padding(0,4,0,4);
      curves.DropDown.HandleCreated+=(s,e)=>ApplySmallCorners(curves.DropDown.Handle);

      // Right-click menu on custom preset cards (Rename / Curves)
      slotMenu.Renderer=new StudioMenuRenderer();
      slotMenu.Font=MenuFont;
      slotMenu.Padding=new Padding(0,4,0,4);
      slotMenu.HandleCreated+=(s,e)=>ApplySmallCorners(slotMenu.Handle);
      slotMenu.Items.Add("重命名此预设…",null,(s,e)=>PromptRenameSlot(contextSlot));
      slotMenu.Items.Add("打开风扇曲线库…",null,(s,e)=>Run("curve"));

      // Home page controls aligned to x=204..990 (width 786, matching all sub-pages with zero edge jump)
      var profiles=new[]{"office","daily","game","eco","fast"};
      for(int i=0;i<5;i++) {
        string slot=CurveLibrary.Slots[i];
        var b=ButtonAt("",profiles[i],204+159*i,92,150,58,()=>RequestSwitchPreset(slot,false),Page);
        b.Profile=true;
        b.MouseUp+=(s,e)=> {
          if(e.Button==MouseButtons.Right && actions!=null) {
            contextSlot=slot;
            slotMenu.BackColor=Card;
            slotMenu.Font=MenuFont;
            foreach(ToolStripItem mi in slotMenu.Items) { mi.Font=MenuFont; mi.ForeColor=Ink; mi.Padding=new Padding(12,6,14,6); }
            slotMenu.Show(b,e.Location);
          }
        };
        slots.Add(b);
        homeControls.Add(b);
      }
      graph=new CenterTrend(dpi);
      graph.SetBounds(Px(204),Px(166),Px(537),Px(276));page.Controls.Add(graph);
      homeControls.Add(graph);
      mode=ButtonAt("看功耗",null,0,0,78,CompactBtnH,()=>Mode(!graph.Power),Card,graph);
      mode.Location=new Point(Px(398),Px(16));
      cardButtons.Add(mode);
      pause=ButtonAt("","pause",484,16,32,CompactBtnH,()=>Pause(!graph.Frozen),Card,graph);
      pause.AccessibleName="暂停或继续趋势图";
      help.SetToolTip(pause,"仅暂停曲线，监控和风扇控制照常运行");
      cardButtons.Add(pause);
      quick=ButtonAt("快速切换曲线","curve",832,20,158,BtnHeight,OpenCurves,Page);
      homeControls.Add(quick);
      fanManageBtn=ButtonAt("调速","fan",892,182,78,CompactBtnH,()=>SelectTab("fan"),Card);
      help.SetToolTip(fanManageBtn,"前往风扇与散热页面切换自动、狂暴或手动定速");
      cardButtons.Add(fanManageBtn);
      homeControls.Add(fanManageBtn);
      background=ButtonAt(light?"深色背景":"浅色背景",null,616,472,94,BtnHeight,ChangeBackground,Card);
      cardButtons.Add(background);
      homeControls.Add(background);
      var toggleOverlay=ButtonAt(preview?"桌面试放":"显示 / 隐藏","eye",718,472,121,BtnHeight,()=>Run("toggle"),Card);
      cardButtons.Add(toggleOverlay);
      homeControls.Add(toggleOverlay);
      var editOverlay=ButtonAt("编辑浮窗","layout",847,472,123,BtnHeight,()=>Run("layout"),Card);
      editOverlay.Primary=true;
      cardButtons.Add(editOverlay);
      homeControls.Add(editOverlay);

      // Sub-pages hosted cleanly on the right side (x=188..1032, aligned to x=204 content edge)
      var subBounds=new Rectangle(Px(188),0,Px(844),Px(674));
      fanPage=new CenterFanPage(dpi){Bounds=subBounds,Visible=false};
      fanPage.OpenCurveMenu=btn=>OpenCurvesAt(btn ?? (Control)fanPage);
      fanPage.OpenCurveLibrary=()=>Run("curve");
      fanPage.RequestPresetSwitch=key=>RequestSwitchPreset(key,true);
      fanPage.NotifyToast=ShowToast;
      page.Controls.Add(fanPage);

      perfPage=new CenterPerfPage(dpi){Bounds=subBounds,Visible=false};
      perfPage.RequestPresetSwitch=key=>RequestSwitchPreset(key,true);
      perfPage.NotifyToast=ShowToast;
      page.Controls.Add(perfPage);

      overlayPage=new CenterOverlayPage(dpi){Bounds=subBounds,Visible=false};
      overlayPage.OpenStyleGallery=()=>Run("style");
      overlayPage.OpenMoveLocator=()=>Run("move");
      overlayPage.OpenLayoutEditor=()=>Run("layout");
      overlayPage.NotifyToast=ShowToast;
      page.Controls.Add(overlayPage);

      keysPage=new CenterKeysPage(dpi){Bounds=subBounds,Visible=false};
      keysPage.OpenHotkeys=()=>Run("keys");
      keysPage.NotifyToast=ShowToast;
      page.Controls.Add(keysPage);

      settingsPage=new CenterSettingsPage(dpi,preview){Bounds=subBounds,Visible=false};
      settingsPage.OpenBackup=()=>Run("backup");
      settingsPage.RequestSetTheme=m=>{
        Run("theme:"+m);
        string name=m=="light"?"浅色":m=="dark"?"深色":"跟随系统";
        ShowToast($"界面外观已设为「{name}」",false,false,2200);
      };
      settingsPage.RequestSetNotice=on=>{
        if(state==null || state.Notices!=on) Run("notice");
        ShowToast(on?"已开启预设切换提示":"已关闭预设切换提示",false,false,2200);
      };
      settingsPage.NotifyToast=ShowToast;
      page.Controls.Add(settingsPage);

      curtain=new TabCurtain(dpi){Bounds=subBounds};
      curtain.Dismissed=FinishTabTransition;
      page.Controls.Add(curtain);

      toast=new StudioToast(dpi);
      page.Controls.Add(toast);

      sky=Backdrop();
      ThemeChanged+=OnThemeChanged;
      ThemeModeChanged+=OnThemeModeChanged;
      SystemEvents.UserPreferenceChanged+=OnUserPreferenceChanged;
      refresh.Tick+=(s,e)=>{
        toast.CheckExpire();
        if(Visible && WindowState!=FormWindowState.Minimized && Enabled)Tick();
      };
      breathTimer.Tick+=(s,e)=>OnBreathTick();
      Activated+=(s,e)=>SyncBreathTimer();
      Deactivate+=(s,e)=>SyncBreathTimer();
      VisibleChanged+=(s,e)=>SyncBreathTimer();
      Shown+=(s,e)=>{
        graph.Seed(CenterFeed.Recent(IntegratedEntry.ExistingData,MonitorSample.Now));
        Tick();refresh.Start();SyncBreathTimer();
      };
      Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized)refresh.Stop();else if(Visible)refresh.Start();SyncBreathTimer();};
    }

    void InvalidateHomeRect(int x,int y,int w,int h) {
      if(page.IsDisposed || !page.IsHandleCreated)return;
      page.Invalidate(new Rectangle(Px(x)-1,Px(y)-1,Px(w)+2,Px(h)+2));
    }

    void SyncBreathTimer() {
      bool want=!IsDisposed && !Disposing && activeTab=="home" && Visible
        && WindowState!=FormWindowState.Minimized && Form.ActiveForm==this
        && state?.Reading!=null && StudioAnimator.AnimationsEnabled;
      if(want) {
        if(!breathTimer.Enabled) {
          breathStartTicks=Environment.TickCount;
          breathTimer.Start();
        }
      } else if(breathTimer.Enabled || breathVal>0f) {
        breathTimer.Stop();
        if(breathVal>0f) {
          breathVal=0f;
          InvalidateHomeRect(344,22,26,26);
        }
      }
    }

    void OnBreathTick() {
      if(IsDisposed || Disposing || activeTab!="home" || !Visible || WindowState==FormWindowState.Minimized
          || Form.ActiveForm!=this || state?.Reading==null || !StudioAnimator.AnimationsEnabled) {
        SyncBreathTimer();
        return;
      }
      double sec=unchecked((uint)(Environment.TickCount-breathStartTicks))/1000.0;
      breathVal=(float)(0.5-0.5*Math.Cos(sec*Math.PI));
      InvalidateHomeRect(344,22,26,26);
    }

    void FinishTabTransition() {
      StudioAnimator.Cancel(this,"tab-trans");
      curtain?.Finish();
    }

    Bitmap CaptureRightPaneSnapshot() {
      if(!page.IsHandleCreated || page.Width<=Px(188) || page.Height<=0)return null;
      int rx=Px(188), rw=Math.Max(1,page.Width-rx), rh=page.Height;
      using(var full=new Bitmap(page.Width,page.Height,PixelFormat.Format32bppPArgb)) {
        using(var g=Graphics.FromImage(full)) {
          IntPtr hdc=g.GetHdc();
          try { if(!PrintWindow(page.Handle,hdc,2))return null; }
          finally { g.ReleaseHdc(hdc); }
        }
        var crop=new Bitmap(rw,rh,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(crop)) {
          g.DrawImage(full,new Rectangle(0,0,rw,rh),new Rectangle(rx,0,rw,rh),GraphicsUnit.Pixel);
        }
        return crop;
      }
    }

    protected override void WndProc(ref Message m) {
      if(m.Msg==WmDpiChanged && m.LParam!=IntPtr.Zero && IsHandleCreated) {
        try {
          var rect=(NativeRect)Marshal.PtrToStructure(m.LParam,typeof(NativeRect));
          SetWindowPos(Handle,IntPtr.Zero,rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top,SwpNoZOrder|SwpNoActivate);
          ApplyWindowChrome(this);
          page.Invalidate();
          m.Result=IntPtr.Zero;
          return;
        } catch { }
      }
      base.WndProc(ref m);
    }

    RectangleF? GetRailPillForButton(StudioButton btn) {
      if(!navLogicalY.TryGetValue(btn,out float by))return null;
      float top=Math.Max(2f,pillTop-by);
      float bot=Math.Min(34f,pillBottom-by);
      if(bot-top<0.5f)return null;
      return new RectangleF(2f,top,3f,bot-top);
    }

    void InvalidateRailStrip(float minY,float maxY) {
      int topPx=Math.Max(0,Px((int)Math.Floor(minY)-4));
      int botPx=Px((int)Math.Ceiling(maxY)+4);
      page.Invalidate(new Rectangle(Px(12),topPx,Px(10),Math.Max(1,botPx-topPx)));
      int stripW=Math.Max(6,Px(8));
      foreach(var kv in navLogicalY) {
        float by=kv.Value;
        if(by+36>=minY-4 && by<=maxY+4) {
          kv.Key.Invalidate(new Rectangle(0,0,stripW,kv.Key.Height));
        }
      }
    }

    void AnimateRailPill(string targetTab) {
      if(!navYByTab.TryGetValue(targetTab,out float targetBtnY))return;
      float dstTop=targetBtnY+10f, dstBot=targetBtnY+26f;
      if(!Visible || !IsHandleCreated || !StudioAnimator.AnimationsEnabled || (Math.Abs(pillTop-dstTop)<0.5f && Math.Abs(pillBottom-dstBot)<0.5f)) {
        StudioAnimator.Cancel(this,"rail-pill");
        float oldMin=Math.Min(pillTop,dstTop), oldMax=Math.Max(pillBottom,dstBot);
        pillTop=dstTop; pillBottom=dstBot;
        InvalidateRailStrip(oldMin,oldMax);
        return;
      }
      float startTop=pillTop, startBot=pillBottom;
      bool down=dstTop>startTop;
      float elapsed=0f;
      const float dur=0.175f;
      StudioAnimator.Start(this,"rail-pill",dt=>{
        elapsed+=dt;
        float t=Math.Min(1f,elapsed/dur);
        float lead=StudioAnimator.EaseOutExpo(t);
        float trailT=Math.Max(0f,Math.Min(1f,(t-0.13f)/0.87f));
        float trail=StudioAnimator.EaseOutCubic(trailT);
        float prevMin=Math.Min(pillTop,pillBottom), prevMax=Math.Max(pillTop,pillBottom);
        if(down) {
          pillBottom=startBot+(dstBot-startBot)*lead;
          pillTop=startTop+(dstTop-startTop)*trail;
        } else {
          pillTop=startTop+(dstTop-startTop)*lead;
          pillBottom=startBot+(dstBot-startBot)*trail;
        }
        float curMin=Math.Min(prevMin,pillTop), curMax=Math.Max(prevMax,pillBottom);
        InvalidateRailStrip(curMin,curMax);
        if(t>=1f) {
          pillTop=dstTop; pillBottom=dstBot;
          InvalidateRailStrip(dstTop,dstBot);
          return false;
        }
        return true;
      });
    }

    internal void SelectTab(string tab) {
      if(string.IsNullOrEmpty(tab) || !navByTab.ContainsKey(tab))tab="home";
      if(tab==activeTab)return;
      FinishTabTransition();
      string prevTab=activeTab;
      activeTab=tab;
      bool batch=Visible && page.IsHandleCreated;
      if(batch)SetRedraw(page,false);
      try {
        foreach(var pair in navByTab) {
          pair.Value.Active=pair.Key==activeTab;
        }
        if(Visible && navByTab.TryGetValue(activeTab,out var curNav) && railButtons.Any(b=>b.Focused))curNav.Focus();
        if(prevTab=="perf" && activeTab!="perf")perfPage.OnTabDeactivated();
        if(prevTab=="settings" && activeTab!="settings")settingsPage.OnTabDeactivated();

        bool isHome=activeTab=="home";
        foreach(var c in homeControls)c.Visible=isHome;
        fanPage.Visible=activeTab=="fan";
        perfPage.Visible=activeTab=="perf";
        overlayPage.Visible=activeTab=="overlay";
        keysPage.Visible=activeTab=="keys";
        settingsPage.Visible=activeTab=="settings";
        if(activeTab=="perf")perfPage.OnTabActivated();
        if(activeTab=="settings")settingsPage.EnsureDeviceInfo();
        lastSummaryRenderKey=null;
        lastStatusRenderKey=null;
        lastLiveFresh=null;
        Tick();
      } finally {
        if(batch)SetRedraw(page,true);
      }
      AnimateRailPill(activeTab);
      SyncBreathTimer();
      if(batch && StudioAnimator.AnimationsEnabled) {
        var snapBmp=CaptureRightPaneSnapshot();
        if(snapBmp!=null) {
          curtain.BeginTransition(snapBmp);
          float elapsed=0f;
          const float dur=0.16f;
          StudioAnimator.Start(this,"tab-trans",dt=>{
            if(IsDisposed || Disposing || !Visible){FinishTabTransition();return false;}
            elapsed+=dt;
            float p=StudioAnimator.EaseOutCubic(elapsed/dur);
            curtain.SetProgress(p);
            if(elapsed>=dur){FinishTabTransition();return false;}
            return true;
          });
          return;
        }
      }
      if(!batch)page.Invalidate();
    }

    internal void ShowToast(string text,bool error=false,bool warn=false,int durationMs=3500) {
      if(IsDisposed || Disposing)return;
      if(InvokeRequired) {
        try{BeginInvoke(new Action(()=>ShowToast(text,error,warn,durationMs)));}catch{}
        return;
      }
      toast.ShowMessage(text,error,warn,durationMs);
    }

    bool IsAnySliderDragging => fanPage.IsDraggingSlider || perfPage.IsDraggingSlider || overlayPage.IsDraggingSlider;

    bool IsAnyPopupOrModalOpen() {
      if(curves.DropDown.Visible || slotMenu.Visible || fanPage.IsMenuOpen || perfPage.IsMenuOpen || settingsPage.IsMenuOpen)return true;
      foreach(Form f in Application.OpenForms)if(f!=this && f.Modal)return true;
      return false;
    }

    static Control GetLeafFocusedControl(Control root) {
      Control cur=root;
      while(cur is ContainerControl cc && cc.ActiveControl!=null)cur=cc.ActiveControl;
      return cur;
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
      if(e.CloseReason==CloseReason.UserClosing && perfPage.HasPendingDrafts) {
        string items=perfPage.DescribePendingDrafts();
        if(StudioDialog.Show(this,
            $"「性能调校」中还有未应用的修改（{items}）。\n\n关闭控制中心将放弃这些草稿，确定关闭吗？",
            "关闭控制中心",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) {
          e.Cancel=true;
          return;
        }
        perfPage.DiscardAllDrafts();
      }
      base.OnFormClosing(e);
    }

    internal bool RequestSwitchPreset(string presetKey,bool showSuccessToast=true) {
      if(string.IsNullOrEmpty(presetKey) || presetKey==state?.Preset)return false;
      if(liveSnap?.FanCleaning==true) {
        ShowToast("正在执行风扇反转除尘，暂不可切换预设",false,true,3000);
        return false;
      }
      if(IsAnySliderDragging) {
        ShowToast("请先松开或取消当前滑块拖动后再切换预设",false,true,2500);
        return false;
      }
      bool confirmedDiscard=false;
      if(perfPage.HasPendingDrafts) {
        string items=perfPage.DescribePendingDrafts();
        if(StudioDialog.Show(this,
            $"当前预设在「性能调校」中有未应用的修改（{items}）。\n\n切换预设将放弃这些未应用的草稿，确定要继续切换吗？",
            "放弃未应用修改",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) {
          return false;
        }
        confirmedDiscard=true;
      }
      if(actions!=null) {
        presetSwitchInProgress=true;
        CommandResult res;
        try {
          res=actions.SwitchPreset(presetKey);
        } finally {
          presetSwitchInProgress=false;
        }
        if(res!=null && !res.Ok) {
          ShowToast(res.Message??"切换预设失败",true,false,6000);
          return false;
        }
        if(confirmedDiscard)perfPage.DiscardAllDrafts();
        Tick();
        if(showSuccessToast) {
          string name=liveSnap?.CurrentPresetName ?? (state?.Names!=null && state.Names.TryGetValue(presetKey,out var n)?n:presetKey);
          ShowToast($"已切换至预设「{name}」",false,false,2500);
        }
        return true;
      }
      if(confirmedDiscard)perfPage.DiscardAllDrafts();
      Run(presetKey);
      return true;
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys keyData) {
      if(IsAnyPopupOrModalOpen())return base.ProcessCmdKey(ref msg,keyData);
      if(IsAnySliderDragging)return base.ProcessCmdKey(ref msg,keyData);
      bool inTextInput=GetLeafFocusedControl(this) is TextBoxBase;
      if(keyData==(Keys.Control|Keys.D1)){SelectTab("home");return true;}
      if(keyData==(Keys.Control|Keys.D2)){SelectTab("fan");return true;}
      if(keyData==(Keys.Control|Keys.D3)){SelectTab("perf");return true;}
      if(keyData==(Keys.Control|Keys.D4)){SelectTab("overlay");return true;}
      if(keyData==(Keys.Control|Keys.D5)){SelectTab("keys");return true;}
      if(keyData==(Keys.Control|Keys.D6)){SelectTab("settings");return true;}
      if(!inTextInput && keyData==(Keys.Control|Keys.H)){Run("history");return true;}
      if(keyData==Keys.F5) {
        if(activeTab=="perf"){perfPage.RefreshVisibleDiagnostics();return true;}
        if(activeTab=="settings"){settingsPage.RefreshVisibleDiagnostics();return true;}
        Tick();return true;
      }
      if(keyData==Keys.Escape) {
        if(inTextInput)return base.ProcessCmdKey(ref msg,keyData);
        Close();
        return true;
      }
      return base.ProcessCmdKey(ref msg,keyData);
    }

    void OnPageMouseMove(object sender,MouseEventArgs e) {
      if(activeTab!="home") {
        if(homeHoverZone!=0){homeHoverZone=0;if(!string.IsNullOrEmpty(lastHomeTip)){lastHomeTip="";help.SetToolTip(page,"");}}
        return;
      }
      float lx=e.X/dpi, ly=e.Y/dpi;
      int nextZone=0;
      string wanted="";
      if(lx>=348 && lx<=432 && ly>=18 && ly<=50) {
        nextZone=2;
        var s=state?.Reading;
        wanted=s!=null
          ?"实时监控运行中 · 最新采样 "+DateTimeOffset.FromUnixTimeSeconds((long)s.Ts).LocalDateTime.ToString("HH:mm:ss")
          :"正在等待硬件监控传感器数据";
      } else if(liveSnap!=null && lx>=204 && lx<=835 && ly>=54 && ly<=82) {
        nextZone=1;
        wanted=liveSnap.BuildFullSummaryTooltip(actions?.Capabilities);
      }
      if(nextZone!=homeHoverZone || (nextZone!=0 && lastHomeTip!=wanted)) {
        homeHoverZone=nextZone;
        if(lastHomeTip!=wanted){lastHomeTip=wanted;help.SetToolTip(page,wanted);}
      }
    }

    void OnActionsStateChanged(object sender,EventArgs e) {
      if(IsDisposed || Disposing)return;
      if(InvokeRequired) {
        try{BeginInvoke(new Action(()=>{if(!IsDisposed && !Disposing)Tick();}));}catch{}
      } else {
        Tick();
      }
    }

    void PromptRenameSlot(string slot) {
      if(actions==null || string.IsNullOrEmpty(slot) || state?.Names==null || !state.Names.ContainsKey(slot))return;
      string current=state.Names[slot];
      using(var dlg=new Form {
        Text="重命名预设",
        FormBorderStyle=FormBorderStyle.FixedDialog,
        MaximizeBox=false, MinimizeBox=false,
        ShowInTaskbar=false,
        AutoScaleMode=AutoScaleMode.None,
        StartPosition=FormStartPosition.CenterParent,
        BackColor=Page, ForeColor=Ink,
        ClientSize=new Size(Px(384),Px(168))
      }) {
        CaptionTheme(dlg);
        dlg.Icon=Properties.Resources.fan;
        dlg.Paint+=(s,e)=> {
          var g=e.Graphics;
          Begin(g,dpi);
          Label(g,"输入新的预设名称（右键预设卡片可随时修改）",20,18,344,24,FontCaption,Muted);
          using(var fb=new SolidBrush(SurfaceAlt)) g.FillRectangle(fb,0,108,384,60);
          using(var pen=new Pen(Divider,Hair(g))) g.DrawLine(pen,0,108,384,108);
        };
        var box=new StudioTextBox(dpi,current){MaxLength=24,BackColor=Page};
        box.SetBounds(Px(20),Px(50),Px(344),Px(36));
        var ok=new StudioButton(dpi,"保存","check",()=>{dlg.DialogResult=DialogResult.OK;dlg.Close();}){Primary=true,BackColor=SurfaceAlt,DialogResult=DialogResult.OK};
        ok.SetBounds(Px(190),Px(122),Px(84),Px(BtnHeight));
        var cancel=new StudioButton(dpi,"取消",null,()=>{dlg.DialogResult=DialogResult.Cancel;dlg.Close();}){BackColor=SurfaceAlt,DialogResult=DialogResult.Cancel};
        cancel.SetBounds(Px(282),Px(122),Px(82),Px(BtnHeight));
        dlg.Controls.AddRange(new Control[]{box,ok,cancel});
        dlg.AcceptButton=ok;dlg.CancelButton=cancel;
        dlg.Shown+=(s,e)=>box.SelectAllAndFocus();
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        var res=actions.RenamePreset(slot,box.Text);
        if(!res.Ok)StudioDialog.Show(this,res.Message??"重命名失败","重命名预设",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        else Tick();
      }
    }

    void OnUserPreferenceChanged(object sender,UserPreferenceChangedEventArgs e) {
      if(IsDisposed || Disposing || ThemeMode!="system")return;
      if(e.Category==UserPreferenceCategory.General || e.Category==UserPreferenceCategory.Color) {
        try { BeginInvoke(new Action(()=>{if(!IsDisposed && !Disposing)SyncSystemTheme();})); } catch { }
      }
    }

    void OnThemeModeChanged() {
      if(IsDisposed || Disposing)return;
      settingsPage.SyncThemeMode();
    }

    void OnThemeChanged() {
      if(IsDisposed || Disposing)return;
      FinishTabTransition();
      ApplyWindowChrome(this);
      BackColor=Page;page.BackColor=Page;graph.BackColor=Page;
      foreach(var b in railButtons){b.BackColor=Rail;b.Invalidate();}
      foreach(var b in slots){b.BackColor=Page;b.Invalidate();}
      foreach(var b in cardButtons){b.BackColor=Card;b.Invalidate();}
      quick.BackColor=Page;quick.Invalidate();
      light=IsLight;
      background.Text=light?"深色背景":"浅色背景";
      background.Invalidate();
      sky?.Dispose();sky=Backdrop();
      lastPreviewKey=null;
      lastSummaryRenderKey=null;
      lastStatusRenderKey=null;
      lastLiveFresh=null;
      graph.Invalidate();
      fanPage.RefreshTheme();
      perfPage.RefreshTheme();
      overlayPage.RefreshTheme();
      keysPage.RefreshTheme();
      settingsPage.RefreshTheme();
      toast.RefreshTheme();
      page.Invalidate();
    }

    int Px(int value)=>(int)Math.Round(value*dpi);
    void OpenCurves()=>OpenCurvesAt(quick);
    void OpenCurvesAt(Control anchor){
      if(state==null || PopulateCurves==null || !CurveLibrary.Slots.Contains(state.Preset))return;
      PopulateCurves(curves,state.Preset);
      var dd=curves.DropDown;
      if(dd is ToolStripDropDownMenu ddm) {
        ddm.ShowImageMargin=false;
        ddm.ShowCheckMargin=false;
      }
      dd.BackColor=Card;
      dd.Font=MenuFont;
      dd.Padding=new Padding(0,4,0,4);
      dd.Renderer=new StudioMenuRenderer();
      dd.MinimumSize=new Size(anchor!=null && anchor!=fanPage ? anchor.Width : Px(160),0);
      foreach(ToolStripItem raw in curves.DropDownItems){
        raw.Font=MenuFont;
        if(raw is ToolStripMenuItem item) {
          item.ForeColor=item.Checked?AccentText:Ink;
          item.Padding=new Padding(14,6,16,6);
        }
      }
      // Detach OwnerItem before showing so WinForms anchors to the clicked button instead of orphan (0,0).
      dd.OwnerItem=null;
      if(anchor!=null && anchor!=fanPage)
        dd.Show(anchor,new Point(anchor.Width,anchor.Height+2),ToolStripDropDownDirection.BelowLeft);
      else
        dd.Show(Cursor.Position);
    }
    StudioButton ButtonAt(string text,string glyph,int x,int y,int w,int h,Action click,Color bg,Control parent=null) {
      var b=new StudioButton(dpi,text,glyph,click){BackColor=bg};
      b.SetBounds(Px(x),Px(y),Px(w),Px(h));(parent??page).Controls.Add(b);return b;
    }
    void Mode(bool power){graph.ChangeMode(power);mode.Text=power?"看温度":"看功耗";}
    void Pause(bool frozen) {
      graph.Freeze(frozen);
      pause.Glyph=frozen?"play":"pause";pause.Active=frozen;pause.Invalidate();
      if(!frozen){graph.Seed(CenterFeed.Recent(IntegratedEntry.ExistingData,MonitorSample.Now));Tick();}
    }
    void ChangeBackground(){
      light=!light;background.Text=light?"深色背景":"浅色背景";
      sky.Dispose();sky=Backdrop();page.Invalidate();
    }
    Bitmap Backdrop(){
      var image=new Bitmap(Px(746),Px(98));
      using(var g=Graphics.FromImage(image)){Begin(g,dpi);Aurora(g,746,98,light);}
      return image;
    }
    void Run(string action) {
      if(action=="home"){SelectTab("home");Mode(false);Pause(false);return;}
      Command?.Invoke(action);
      if(!IsDisposed && !Disposing)Tick();
    }
    internal void Tick() {
      if(Snapshot==null)return;
      var next=Snapshot();
      if(next==null)return;
      var now=MonitorSample.Now;
      if(next.Reading!=null && Math.Abs(next.Reading.Ts-now)>5)next.Reading=null;
      graph.UpdateSample(next.Reading,now);
      bool changed=state==null || state.Preset!=next.Preset || state.Notices!=next.Notices;
      bool presetChanged=lastPresetKey!=null && lastPresetKey!=next.Preset;
      lastPresetKey=next.Preset;
      state=next;
      if(actions!=null) {
        liveSnap=actions.GetSnapshot();
        if(liveSnap!=null)liveSnap.Reading=next.Reading;
      }

      for(int i=0;i<5;i++){
        var key=CurveLibrary.Slots[i];var b=slots[i];string name=state.Names[key];
        string sub=null;
        if(liveSnap?.PresetSubtitles!=null)liveSnap.PresetSubtitles.TryGetValue(key,out sub);
        bool active=key==next.Preset;
        if(!changed && b.Text==name && b.Subtitle==sub && b.Active==active)continue;
        b.Text=name;b.Subtitle=sub;b.Active=active;b.AccessibleName=name+(b.Active?"，已选":"");
        help.SetToolTip(b,(preview?"模拟切换至":"切换至")+name+(string.IsNullOrEmpty(sub)?"":" · "+sub)+(actions!=null?"（右键可重命名）":""));
        b.Invalidate();
      }
      if(changed){
        quick.Enabled=CurveLibrary.Slots.Contains(state.Preset);
      }

      if(actions!=null) {
        if(presetChanged) {
          if(activeTab!="fan")fanPage.OnPresetChangedExternal(next.Preset);
          if(activeTab!="perf")perfPage.OnPresetChangedExternal(next.Preset);
        }
        if(activeTab=="fan")fanPage.UpdateState(liveSnap,presetChanged);
        else if(activeTab=="perf")perfPage.UpdateState(liveSnap,presetChanged,presetSwitchInProgress);
        else if(activeTab=="overlay")overlayPage.UpdateState(liveSnap);
        else if(activeTab=="keys")keysPage.UpdateState(liveSnap);
        else if(activeTab=="settings")settingsPage.UpdateState(liveSnap);
      }

      if(activeTab=="home") {
        string preset=state.Names.TryGetValue(state.Preset??"",out var n)?n:(liveSnap?.CurrentPresetName??state.Preset);
        var r=state.Reading;
        string styleKey=state.Layout?.Enabled==true
          ? "custom:" + state.Layout.Flow + ":" + state.Layout.Opacity + ":" + state.Layout.Accent + ":" + state.Layout.Dark + ":" + state.Layout.Outline + ":" + state.Layout.Gap + ":" + state.Layout.Font + ":" + state.Layout.Warm + ":" + state.Layout.Hot + ":" + string.Join(",",state.Layout.Items)
          : MonitorOverlay.StyleKey;
        string previewKey=string.Concat(
          preset,"|",state.Size,"|",styleKey,"|",
          r?.CpuTemp?.ToString("0"),"|",r?.CpuPower?.ToString("0"),"|",
          r?.GpuTemp?.ToString("0"),"|",r?.GpuPower?.ToString("0"),"|",
          r?.FanRpm?.ToString("0"),"|",r?.Ram?.ToString(),"|",
          r?.CpuClock?.ToString("0"),"|",r?.GpuClock?.ToString("0"));
        bool previewDirty=frame==null || lastPreviewKey!=previewKey;
        if(previewDirty) {
          var data=MonitorOverlay.NamedSample(r??new MonitorSample(),preset);
          var image=OverlayLayout.RenderPreview(state.Layout,data,dpi*Math.Max(24,Math.Min(72,state.Size))/40f);
          frame?.Dispose();frame=image;
          lastPreviewKey=previewKey;
        }

        // Smooth 300ms EaseOutCubic interpolation for Fan arc gauge & RAM progress bar
        int maxRpm=Math.Max(2000,actions?.Capabilities?.MaxFanRpm ?? 5800);
        float targetFan=r?.FanRpm!=null?Math.Max(0f,Math.Min(1f,(float)(r.FanRpm.Value/maxRpm))):0f;
        float targetRam=r?.Ram!=null?Math.Max(0f,Math.Min(1f,r.Ram.Value/100f)):0f;
        if(!metricsAnimInit || !Visible || WindowState==FormWindowState.Minimized || !StudioAnimator.AnimationsEnabled) {
          StudioAnimator.Cancel(this,"home-metrics");
          dispFanFrac=targetFan;
          dispRamFrac=targetRam;
          metricsAnimInit=true;
        } else if(Math.Abs(targetFan-dispFanFrac)>0.004f || Math.Abs(targetRam-dispRamFrac)>0.004f) {
          float sFan=dispFanFrac, sRam=dispRamFrac, elapsed=0f;
          const float dur=0.30f;
          StudioAnimator.Start(this,"home-metrics",dt=>{
            if(IsDisposed || Disposing || activeTab!="home" || !Visible){dispFanFrac=targetFan;dispRamFrac=targetRam;return false;}
            elapsed+=dt;
            float p=StudioAnimator.EaseOutCubic(elapsed/dur);
            dispFanFrac=sFan+(targetFan-sFan)*p;
            dispRamFrac=sRam+(targetRam-sRam)*p;
            InvalidateHomeRect(757,166,234,277);
            if(elapsed>=dur){dispFanFrac=targetFan;dispRamFrac=targetRam;return false;}
            return true;
          });
        }

        // P2-7 Partial-rect invalidation on Home 1Hz ticks (avoids full-window repaint every second)
        bool freshNow=r!=null;
        if(lastLiveFresh!=freshNow) {
          lastLiveFresh=freshNow;
          InvalidateHomeRect(344,18,104,34);
          SyncBreathTimer();
        }
        string summaryKey=liveSnap!=null
          ? string.Concat(liveSnap.FanMode,"|",liveSnap.FanCleaning,"|",liveSnap.CurveDisplayName(),"|",liveSnap.CpuPowerWatts,"|",liveSnap.TppWatts,"|",liveSnap.TgpOn,liveSnap.PpabOn,liveSnap.DState,"|",liveSnap.MaxFrameRate,"|",liveSnap.PendingGfxModeCode)
          : "static";
        if(lastSummaryRenderKey!=summaryKey) {
          lastSummaryRenderKey=summaryKey;
          InvalidateHomeRect(200,52,636,32);
        }
        string statusKey=string.Concat(
          r?.FanRpm?.ToString("0"),"|",r?.Ram?.ToString(),"|",
          r?.CpuPower?.ToString("0"),"|",r?.GpuPower?.ToString("0"),"|",
          liveSnap?.FanMode,"|",liveSnap?.FanCleaning);
        if(lastStatusRenderKey!=statusKey) {
          lastStatusRenderKey=statusKey;
          InvalidateHomeRect(757,166,234,277);
        }
        if(previewDirty || changed) {
          InvalidateHomeRect(204,458,786,192);
        }
      } else if(changed) {
        page.Invalidate();
      }
      toast.CheckExpire();
    }

    void PaintPage(object sender,PaintEventArgs e) {
      var g=e.Graphics;Begin(g,dpi);
      PaintMicaCanvas(g,1032,674);
      using(var p=new Pen(Divider,Hair(g))) g.DrawLine(p,16,605,164,605);
      // Unified frameless C4 · 破晓 brand mark painted 1:1 at integer physical pixels (zero resampling blur)
      if(brandIcon!=null) {
        var st=g.Save();
        g.ResetTransform();
        g.DrawImageUnscaled(brandIcon,Px(19),Px(21));
        g.Restore(st);
      } else {
        Box(g,20,23,34,34,8,Selected,SelectedBorder);
      }
      // Seamless bridge segment of the gliding navigation indicator across button gaps
      if(pillBottom>pillTop+0.5f) Box(g,14f,pillTop,3f,pillBottom-pillTop,1.5f,Mint);
      Label(g,"OSH",63,21,98,24,18,Ink,true,StringAlignment.Near,"Segoe UI");
      Label(g,"OMEN Hub",63,41,98,16,FontSmall,Muted,false,StringAlignment.Near,"Segoe UI");
      Label(g,"工作区",24,72,129,20,FontCaption,Soft,false);
      Label(g,"工具",24,274,129,20,FontCaption,Soft,false);
      Badge(g,preview?"只读试用":"已连接控制器",18,626,preview?(Color?)null:Success,preview?(Color?)null:Success);

      if(activeTab!="home")return;

      Label(g,"监控总览",204,14,152,42,FontTitle,Ink,true);
      var s=state?.Reading;
      if(s!=null && breathVal>0.02f) {
        int haloA=Math.Max(0,Math.Min(255,(int)Math.Round(76f*(1f-breathVal*0.5f)*breathVal)));
        Dot(g,Color.FromArgb(haloA,Success),356,36,4f+3.8f*breathVal);
      }
      Dot(g,s==null?Soft:Success,356,36,4);
      Label(g,s==null?"等待数据":"实时",366,20,76,32,FontCaption,s==null?Soft:Muted);

      // Two-tone key-value summary line (no redundant preset repetition; full details in hover tooltip)
      if(liveSnap!=null) {
        var pairs=liveSnap.BuildSummaryPairs(actions?.Capabilities);
        float sx=205f, maxSummaryX=822f;
        for(int i=0;i<pairs.Count;i++) {
          var pair=pairs[i];
          float kw=(float)Math.Ceiling(MeasureText(g,pair.Key,FontCaption,false));
          float vw=(float)Math.Ceiling(MeasureText(g,pair.Val,FontCaption,false));
          if(i>0 && sx+kw+5f+vw>maxSummaryX)break;
          Label(g,pair.Key,sx,56,kw+4f,24,FontCaption,Soft,false);
          sx+=kw+5f;
          Label(g,pair.Val,sx,56,Math.Min(vw+6f,maxSummaryX-sx),24,FontCaption,pair.IsWarn?Warn:Ink,false);
          sx+=vw+18f;
        }
      } else {
        string subLine=preview?"模拟切换预设只改变预览，读数来自现用版。":"选择预设会同步应用对应的性能和风扇设置。";
        Label(g,subLine,205,56,618,24,FontCaption,Muted);
      }

      // Status Card (757, 166, 233, 276): Fan RPM + 270° arc gauge, Memory bar, CPU/GPU Live Power 2-col strip
      FluentCard(g,757,166,233,276,CardRadius);
      Label(g,"运行状态",777,182,110,28,FontCardTitle,Ink,true);

      // Section 1: Fan RPM + 270-deg arc gauge
      Icon(g,"fan",Muted,777,225,15);
      Label(g,"风扇转速",797,221,98,22,FontCaption,Muted);
      Metric(g,s?.FanRpm?.ToString("0")??"—","RPM",777,270,24,12,Ink);
      bool isMaxFan=liveSnap?.FanMode==FanControlMode.Max || liveSnap?.FanCleaning==true;
      if(liveSnap!=null) {
        string fm=liveSnap.FanCleaning?"除尘中":liveSnap.FanMode==FanControlMode.Max?"狂暴":liveSnap.FanMode==FanControlMode.Manual?"手动":"自动";
        Badge(g,fm,777,282,isMaxFan?Warn:(Color?)null,isMaxFan?Warn:(Color?)null,88);
      }
      int maxRpm=Math.Max(2000,actions?.Capabilities?.MaxFanRpm ?? 5800);
      float rawFanFrac=s?.FanRpm!=null?Math.Max(0f,Math.Min(1f,(float)(s.FanRpm.Value/maxRpm))):0f;
      float fanFrac=metricsAnimInit?dispFanFrac:rawFanFrac;
      string fanPct=s?.FanRpm!=null?Math.Min(100,(int)Math.Round(rawFanFrac*100))+"%":"—";
      DrawArcGauge(g,936,264,27,5f,fanFrac,isMaxFan?Warn:DataFan,fanPct,"转速");

      using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,777,315,970,315);

      // Section 2: Memory bar
      Icon(g,"memory",Muted,777,328,15);
      Label(g,"内存占用",797,324,104,22,FontCaption,Muted);
      Label(g,s?.Ram!=null?s.Ram.Value+"%":"—",896,323,74,24,15,Ink,true,StringAlignment.Far,"Segoe UI");
      Box(g,777,354,193,6,3,TrackBg);
      float ramFrac=metricsAnimInit?dispRamFrac:(s?.Ram!=null?s.Ram.Value/100f:0f);
      float ramFill=Math.Max(0,Math.Min(193,193f*ramFrac));
      if(ramFill>0)Box(g,777,354,Math.Max(6,ramFill),6,3,DataRam);

      using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,777,374,970,374);

      // Section 3: CPU & GPU Live Power 2-column strip
      Dot(g,DataCpu,781,392,3.2f);
      Label(g,"CPU 功耗",790,382,78,20,FontSmall,Soft);
      Metric(g,s?.CpuPower!=null?s.CpuPower.Value.ToString("0"):"—","W",777,424,18,11,Ink);

      using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,873,386,873,426);

      Dot(g,DataGpu,888,392,3.2f);
      Label(g,"GPU 功耗",897,382,74,20,FontSmall,Soft);
      Metric(g,s?.GpuPower!=null?s.GpuPower.Value.ToString("0"):"—","W",884,424,18,11,Ink);

      FluentCard(g,204,458,786,192,CardRadius);
      Label(g,"浮窗预览",224,474,90,28,FontCardTitle,Ink,true);
      Label(g,state?.Layout?.Enabled==true?"自定义布局":MonitorOverlay.StyleName(MonitorOverlay.StyleKey),
        312,474,287,28,FontBody,Muted);
      if(sky!=null){
        using(var ring=Round(224,513,746,98,CardRadius))
        using(var tb=new TextureBrush(sky)){
          tb.TranslateTransform(224,513);
          tb.ScaleTransform(1f/dpi,1f/dpi);
          g.FillPath(tb,ring);
        }
        if(frame!=null){
          int maxW=Px(720), maxH=Px(82);
          int cx=Px(597), cy=Px(562);
          var st=g.Save();
          g.ResetTransform();
          if(frame.Width<=maxW && frame.Height<=maxH) {
            g.DrawImageUnscaled(frame,cx-frame.Width/2,cy-frame.Height/2);
          } else {
            float f=Math.Min((float)maxW/frame.Width,(float)maxH/frame.Height);
            int dw=Math.Max(1,(int)Math.Round(frame.Width*f)), dh=Math.Max(1,(int)Math.Round(frame.Height*f));
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(frame,new Rectangle(cx-dw/2,cy-dh/2,dw,dh));
          }
          g.Restore(st);
        }
        Box(g,224,513,746,98,CardRadius,Color.Transparent,CardStroke);
      }
      // Clean key-value footer aligned to x=224..970.
      Label(g,"风扇曲线",224,615,64,30,FontCaption,Soft);
      Label(g,state?.Curve??"默认",286,615,340,30,FontCaption,Ink);
      string sizeText=(state?.Size??40).ToString();
      float rightNoteW=MeasureText(g,"按区域缩放预览",FontCaption)+14;
      float sizeValW=MeasureText(g,sizeText,FontCaption,false,"Segoe UI")+12;
      float sizeKeyW=MeasureText(g,"浮窗大小",FontCaption)+14;
      float rx=970-rightNoteW;
      Label(g,"按区域缩放预览",rx,615,rightNoteW,30,FontCaption,Soft,false,StringAlignment.Far);
      rx-=14;
      Label(g,"·",rx,615,14,30,FontCaption,Soft,false,StringAlignment.Center);
      rx-=sizeValW;
      Label(g,sizeText,rx,615,sizeValW,30,FontCaption,Ink,false,StringAlignment.Center,"Segoe UI");
      rx-=sizeKeyW+2;
      Label(g,"浮窗大小",rx,615,sizeKeyW,30,FontCaption,Soft,false,StringAlignment.Far);
    }
    protected override void Dispose(bool disposing){
      if(disposing){
        FinishTabTransition();
        StudioAnimator.CancelAll(this);
        if(actions!=null)actions.StateChanged-=OnActionsStateChanged;
        SystemEvents.UserPreferenceChanged-=OnUserPreferenceChanged;
        ThemeModeChanged-=OnThemeModeChanged;
        ThemeChanged-=OnThemeChanged;refresh.Dispose();breathTimer.Dispose();frame?.Dispose();sky?.Dispose();brandIcon?.Dispose();help.Dispose();curves.Dispose();slotMenu.Dispose();
      }
      base.Dispose(disposing);
    }
  }
}
