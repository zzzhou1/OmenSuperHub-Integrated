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
    readonly Timer tabCapIdle=new Timer{Interval=5000};
    Bitmap tabCapFull, tabCapCrop;
    readonly List<StudioButton> slots=new List<StudioButton>();
    readonly List<StudioButton> railButtons=new List<StudioButton>();
    readonly Dictionary<string,StudioButton> navByTab=new Dictionary<string,StudioButton>();
    readonly Dictionary<StudioButton,float> navLogicalY=new Dictionary<StudioButton,float>();
    readonly Dictionary<string,float> navYByTab=new Dictionary<string,float>();
    float pillTop=106f, pillBottom=122f;
    readonly List<StudioButton> cardButtons=new List<StudioButton>();
    readonly List<Control> homeControls=new List<Control>();
    readonly StudioSegmented spanBtn,mode;
    readonly StudioButton pause,background,quick,fanManageBtn;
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
    internal Func<int,List<MonitorSample>> SeedRecentSamples;
    internal Action<string> Command;
    internal Action<ToolStripMenuItem,string> PopulateCurves;
    internal bool HasUnsavedDrafts => (perfPage != null && perfPage.HasPendingDrafts) || (fanPage != null && fanPage.HasPendingDraft) || IsAnySliderDragging;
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
    string lastSummaryRenderKey, lastStatusRenderKey, lastFooterRenderKey, lastLiveStatusKey, lastRailTelemetryKey;
    float dispFanFrac, dispRamFrac, breathVal;
    int railCpuSev, railGpuSev;
    bool metricsAnimInit, breathActive;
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
      bool ownsSnap;
      float progress;
      internal Action Dismissed;
      internal TabCurtain(float scale) {
        dpi=scale; DoubleBuffered=true; Visible=false; TabStop=false;
        SetStyle(ControlStyles.Selectable,false);
      }
      internal void BeginTransition(Bitmap targetBmp, bool owns=true) {
        if(ownsSnap)snap?.Dispose();
        snap=targetBmp;
        ownsSnap=owns;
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
        if(ownsSnap)snap?.Dispose();
        snap=null;
        ownsSnap=false;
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
        if(disposing){if(ownsSnap)snap?.Dispose();snap=null;ownsSnap=false;}
        base.Dispose(disposing);
      }
    }

    internal ControlCenter(bool trial) {
      RegisterMicaHost();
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
        b.MicaBackdrop=true;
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
        b.MicaBackdrop=true;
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
      graph=new CenterTrend(dpi){MicaBackdrop=true};
      graph.SetBounds(Px(204),Px(166),Px(537),Px(314));page.Controls.Add(graph);
      homeControls.Add(graph);
      spanBtn=new StudioSegmented(dpi,new[]{"60s","5m"}){BackColor=Card,FontSize=FontCaption,AccessibleName="趋势时间跨度"};
      spanBtn.SetBounds(Px(296),Px(14),Px(82),Px(CompactBtnH));
      spanBtn.SelectionChanged+=i=>SetTrendSpan(i==1?300:60);
      graph.Controls.Add(spanBtn);
      help.SetToolTip(spanBtn,"在近 60 秒与近 5 分钟趋势间切换");
      mode=new StudioSegmented(dpi,new[]{"温度","功耗"}){BackColor=Card,FontSize=FontCaption,AccessibleName="趋势指标切换"};
      mode.SetBounds(Px(384),Px(14),Px(94),Px(CompactBtnH));
      mode.SelectionChanged+=i=>Mode(i==1);
      graph.Controls.Add(mode);
      help.SetToolTip(mode,"在实时温度曲线与实时功耗曲线间切换");
      pause=ButtonAt("","pause",484,14,32,CompactBtnH,()=>Pause(!graph.Frozen),Card,graph);
      pause.AccessibleName="暂停或继续趋势图";
      help.SetToolTip(pause,"仅暂停曲线，监控和风扇控制照常运行");
      cardButtons.Add(pause);
      quick=ButtonAt("快速切换曲线","curve",832,20,158,BtnHeight,OpenCurves,Page);
      quick.MicaBackdrop=true;
      homeControls.Add(quick);
      fanManageBtn=ButtonAt("调速","fan",892,180,78,CompactBtnH,()=>SelectTab("fan"),Card);
      help.SetToolTip(fanManageBtn,"前往风扇与散热页面切换自动、狂暴或手动定速");
      cardButtons.Add(fanManageBtn);
      homeControls.Add(fanManageBtn);
      background=ButtonAt(light?"深色背景":"浅色背景",null,616,508,94,BtnHeight,ChangeBackground,Card);
      cardButtons.Add(background);
      homeControls.Add(background);
      var toggleOverlay=ButtonAt(preview?"桌面试放":"显示 / 隐藏","eye",718,508,121,BtnHeight,()=>Run("toggle"),Card);
      cardButtons.Add(toggleOverlay);
      homeControls.Add(toggleOverlay);
      var editOverlay=ButtonAt("编辑浮窗","layout",847,508,123,BtnHeight,()=>Run("layout"),Card);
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
      tabCapIdle.Tick+=(s,e)=>{tabCapIdle.Stop();if(curtain==null || !curtain.Visible)ReleaseTabCaptureBuffers();};
      Activated+=(s,e)=>SyncBreathTimer();
      Deactivate+=(s,e)=>SyncBreathTimer();
      VisibleChanged+=(s,e)=>{SyncRefreshTimer();SyncBreathTimer();};
      Shown+=(s,e)=>{
        SeedGraphFromSource();
        Tick();SyncRefreshTimer();SyncBreathTimer();
      };
      Resize+=(s,e)=>{SyncRefreshTimer();SyncBreathTimer();};
    }

    void SyncRefreshTimer() {
      bool want=!IsDisposed && !Disposing && Visible && WindowState!=FormWindowState.Minimized;
      if(want) { if(!refresh.Enabled)refresh.Start(); }
      else { if(refresh.Enabled)refresh.Stop(); }
    }

    void InvalidateHomeRect(int x,int y,int w,int h) {
      if(page.IsDisposed || !page.IsHandleCreated)return;
      page.Invalidate(new Rectangle(Px(x)-1,Px(y)-1,Px(w)+2,Px(h)+2));
    }

    void ComputeLiveStatus(out Color dotColor, out string text, out bool allowBreath) {
      var s=state?.Reading;
      if(liveSnap!=null && !liveSnap.MonitorCpu && !liveSnap.MonitorGpu) {
        dotColor=Soft; text="监控已关闭"; allowBreath=false; return;
      }
      if(s==null || (!preview && !s.HasHardwareFrame && !s.CpuTemp.HasValue && !s.GpuTemp.HasValue)) {
        dotColor=Warn; text="等待读数"; allowBreath=false; return;
      }
      if(s.GpuState==GpuTelemetryState.Sleeping) {
        if(liveSnap!=null && !liveSnap.MonitorCpu) {
          dotColor=Soft; text="独显休眠"; allowBreath=false; return;
        }
        if(!preview && liveSnap!=null && liveSnap.MonitorCpu && !s.CpuTemp.HasValue) {
          dotColor=Warn; text="等待 CPU 读数"; allowBreath=false; return;
        }
        dotColor=Success; text="实时 · 独显休眠"; allowBreath=true; return;
      }
      if(!preview && !s.CpuTemp.HasValue && !s.GpuTemp.HasValue) {
        dotColor=Warn; text="等待读数"; allowBreath=false; return;
      }
      dotColor=Success; text="实时"; allowBreath=true;
    }

    void SyncBreathTimer() {
      ComputeLiveStatus(out _, out _, out bool allowBreath);
      bool want=!IsDisposed && !Disposing && activeTab=="home" && Visible
        && WindowState!=FormWindowState.Minimized && Form.ActiveForm==this
        && allowBreath && StudioAnimator.AnimationsEnabled;
      if(want) {
        if(!breathActive) {
          breathActive=true;
          float elapsed=0f;
          StudioAnimator.Start(this,"breath",dt=>{
            ComputeLiveStatus(out _, out _, out bool ok);
            if(IsDisposed || Disposing || activeTab!="home" || !Visible
                || WindowState==FormWindowState.Minimized || Form.ActiveForm!=this
                || !ok || !StudioAnimator.AnimationsEnabled) {
              breathActive=false;
              if(breathVal>0f) { breathVal=0f; InvalidateHomeRect(344,22,26,26); }
              return false;
            }
            elapsed+=dt;
            breathVal=(float)(0.5-0.5*Math.Cos(elapsed*Math.PI));
            InvalidateHomeRect(344,22,26,26);
            return true;
          });
        }
      } else if(breathActive || breathVal>0f) {
        breathActive=false;
        StudioAnimator.Cancel(this,"breath");
        if(breathVal>0f) {
          breathVal=0f;
          InvalidateHomeRect(344,22,26,26);
        }
      }
    }

    void ReleaseTabCaptureBuffers() {
      tabCapFull?.Dispose(); tabCapFull=null;
      tabCapCrop?.Dispose(); tabCapCrop=null;
    }

    void FinishTabTransition() {
      StudioAnimator.Cancel(this,"tab-trans");
      curtain?.Finish();
      if(!IsDisposed && !Disposing && (tabCapFull!=null || tabCapCrop!=null)) {
        tabCapIdle.Stop();
        tabCapIdle.Start();
      }
    }

    Bitmap CaptureRightPaneSnapshot() {
      if(!page.IsHandleCreated || page.Width<=Px(188) || page.Height<=0)return null;
      tabCapIdle.Stop();
      int rx=Px(188), rw=Math.Max(1,page.Width-rx), rh=page.Height;
      if(tabCapFull==null || tabCapFull.Width!=page.Width || tabCapFull.Height!=page.Height) {
        tabCapFull?.Dispose();
        tabCapFull=new Bitmap(page.Width,page.Height,PixelFormat.Format32bppPArgb);
      }
      using(var g=Graphics.FromImage(tabCapFull)) {
        IntPtr hdc=g.GetHdc();
        bool captured=false;
        try { captured=PrintWindow(page.Handle,hdc,2); }
        finally { g.ReleaseHdc(hdc); }
        if(!captured) {
          if(!IsDisposed && !Disposing) { tabCapIdle.Stop(); tabCapIdle.Start(); }
          return null;
        }
      }
      if(tabCapCrop==null || tabCapCrop.Width!=rw || tabCapCrop.Height!=rh) {
        tabCapCrop?.Dispose();
        tabCapCrop=new Bitmap(rw,rh,PixelFormat.Format32bppPArgb);
      }
      using(var g=Graphics.FromImage(tabCapCrop)) {
        g.DrawImage(tabCapFull,new Rectangle(0,0,rw,rh),new Rectangle(rx,0,rw,rh),GraphicsUnit.Pixel);
      }
      return tabCapCrop;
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
        lastFooterRenderKey=null;
        lastLiveStatusKey=null;
        lastRailTelemetryKey=null;
        Tick();
      } finally {
        if(batch)SetRedraw(page,true);
      }
      InvalidateHomeRect(12,446,162,154);
      AnimateRailPill(activeTab);
      SyncBreathTimer();
      if(batch && StudioAnimator.AnimationsEnabled) {
        var snapBmp=CaptureRightPaneSnapshot();
        if(snapBmp!=null) {
          curtain.BeginTransition(snapBmp,owns:false);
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
      if(lx>=348 && lx<=488 && ly>=18 && ly<=50) {
        nextZone=2;
        var s=state?.Reading;
        ComputeLiveStatus(out _, out string stText, out _);
        wanted=s!=null && (preview || s.HasHardwareFrame)
          ? stText+" · 最新采样 "+DateTimeOffset.FromUnixTimeSeconds((long)s.Ts).LocalDateTime.ToString("HH:mm:ss")
          : stText+" · 请确认 PawnIO 与硬件监控开关状态";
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
      spanBtn.BackColor=Card;spanBtn.Invalidate();
      mode.BackColor=Card;mode.Invalidate();
      quick.BackColor=Page;quick.Invalidate();
      light=IsLight;
      background.Text=light?"深色背景":"浅色背景";
      background.Invalidate();
      sky?.Dispose();sky=Backdrop();
      lastPreviewKey=null;
      lastSummaryRenderKey=null;
      lastStatusRenderKey=null;
      lastFooterRenderKey=null;
      lastLiveStatusKey=null;
      lastRailTelemetryKey=null;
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
    void SeedGraphFromSource() {
      var rows=SeedRecentSamples!=null
        ? SeedRecentSamples(300)
        : CenterFeed.Recent(IntegratedEntry.ExistingData,MonitorSample.Now,300);
      graph.Seed(rows);
    }
    void SetTrendSpan(int seconds) {
      int next=seconds>=300?300:60;
      graph.SetWindowSeconds(next);
      spanBtn.SetIndexSilent(next>=300?1:0);
    }
    void Mode(bool power){graph.ChangeMode(power);mode.SetIndexSilent(power?1:0);}
    void Pause(bool frozen) {
      graph.Freeze(frozen);
      pause.Glyph=frozen?"play":"pause";pause.Active=frozen;pause.Invalidate();
      if(!frozen){SeedGraphFromSource();Tick();}
    }
    void ChangeBackground(){
      light=!light;background.Text=light?"深色背景":"浅色背景";
      sky.Dispose();sky=Backdrop();page.Invalidate();
    }
    Bitmap Backdrop(){
      var image=new Bitmap(Px(746),Px(60));
      using(var g=Graphics.FromImage(image)){Begin(g,dpi);Aurora(g,746,60,light);}
      return image;
    }
    bool tickedInRun;
    void Run(string action) {
      if(action=="home"){SelectTab("home");Mode(false);Pause(false);return;}
      tickedInRun=false;
      Command?.Invoke(action);
      if(!tickedInRun && !IsDisposed && !Disposing)Tick();
    }
    internal void Tick() {
      tickedInRun=true;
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
        else {
          fanPage.UpdateTelemetryOnly(liveSnap?.ControlCpuTemp ?? next.Reading?.CpuTemp, liveSnap?.ControlGpuTemp ?? next.Reading?.GpuTemp);
          if(activeTab=="perf")perfPage.UpdateState(liveSnap,presetChanged,presetSwitchInProgress);
          else if(activeTab=="overlay")overlayPage.UpdateState(liveSnap);
          else if(activeTab=="keys")keysPage.UpdateState(liveSnap);
          else if(activeTab=="settings")settingsPage.UpdateState(liveSnap);
        }

        // Keep left-rail draft indicator dots synced across tabs
        if(navByTab.TryGetValue("perf",out var perfNav)) {
          bool pd=perfPage.HasPendingDrafts;
          if(perfNav.DraftDot!=pd){perfNav.DraftDot=pd;perfNav.Invalidate();}
        }
        if(navByTab.TryGetValue("fan",out var fanNav)) {
          bool fd=fanPage.HasPendingDraft;
          if(fanNav.DraftDot!=fd){fanNav.DraftDot=fd;fanNav.Invalidate();}
        }
      }

      // Permanent left-rail mini telemetry (compact on Home, full 3-row card on subpages)
      {
        var rt=state.Reading;
        railCpuSev=AdvanceThermalLevel(rt?.CpuTemp,85.0,95.0,railCpuSev);
        railGpuSev=AdvanceThermalLevel(rt?.GpuTemp,78.0,88.0,railGpuSev);
        string railKey=string.Concat(
          activeTab=="home"?"H":"S","|",
          rt?.CpuTemp?.ToString("0"),"|",rt?.GpuTemp?.ToString("0"),"|",
          railCpuSev,"|",railGpuSev,"|",
          (int)(rt?.GpuState??GpuTelemetryState.Unknown),"|",
          rt?.FanRpm?.ToString("0"),"|",
          liveSnap?.MonitorCpu,"|",liveSnap?.MonitorGpu);
        if(lastRailTelemetryKey!=railKey) {
          lastRailTelemetryKey=railKey;
          InvalidateHomeRect(12,446,162,154);
        }
      }

      if(activeTab=="home") {
        string preset=state.Names.TryGetValue(state.Preset??"",out var n)?n:(liveSnap?.CurrentPresetName??state.Preset);
        var r=state.Reading;
        string styleKey=state.Layout?.Enabled==true
          ? "custom:" + state.Layout.Flow + ":" + state.Layout.Opacity + ":" + state.Layout.Accent + ":" + state.Layout.Dark + ":" + state.Layout.Outline + ":" + state.Layout.Gap + ":" + state.Layout.Font + ":" + state.Layout.Warm + ":" + state.Layout.Hot + ":" + string.Join(",",state.Layout.Items)
          : MonitorOverlay.StyleKey;
        string previewKey=state.Layout?.Enabled==true
          ? string.Concat(
              preset,"|",state.Size,"|",styleKey,"|",
              r?.CpuTemp?.ToString("0"),"|",r?.CpuPower?.ToString("0"),"|",
              r?.GpuTemp?.ToString("0"),"|",r?.GpuPower?.ToString("0"),"|",
              r?.FanRpm?.ToString("0"),"|",r?.Ram?.ToString(),"|",
              r?.CpuClock?.ToString("0"),"|",r?.GpuClock?.ToString("0"))
          : string.Concat(
              state.Size,"|",styleKey,"|",
              r?.CpuTemp?.ToString("0"),"|",r?.CpuPower?.ToString("0"),"|",
              r?.GpuTemp?.ToString("0"),"|",r?.GpuPower?.ToString("0"),"|",
              r?.Ram?.ToString());
        bool previewDirty=frame==null || lastPreviewKey!=previewKey;
        if(previewDirty) {
          var data=MonitorOverlay.NamedSample(r??new MonitorSample(),preset);
          var image=OverlayLayout.RenderPreview(state.Layout,data,dpi*Math.Max(24,Math.Min(72,state.Size))/40f);
          frame?.Dispose();frame=image;
          lastPreviewKey=previewKey;
        }

        // Smooth 300ms EaseOutCubic interpolation for Fan arc gauge & RAM progress bar (foreground-only; snap immediately when null/background)
        int maxRpm=Math.Max(2000,actions?.Capabilities?.MaxFanRpm ?? 5800);
        float targetFan=r?.FanRpm!=null?Math.Max(0f,Math.Min(1f,(float)(r.FanRpm.Value/maxRpm))):0f;
        float targetRam=r?.Ram!=null?Math.Max(0f,Math.Min(1f,r.Ram.Value/100f)):0f;
        if(r?.FanRpm==null) dispFanFrac=0f;
        if(r?.Ram==null) dispRamFrac=0f;
        bool allowMetricsAnim=metricsAnimInit && Visible && WindowState!=FormWindowState.Minimized
          && Form.ActiveForm==this && StudioAnimator.AnimationsEnabled && (r?.FanRpm!=null || r?.Ram!=null);
        if(!allowMetricsAnim) {
          bool snapped=Math.Abs(dispFanFrac-targetFan)>0.001f || Math.Abs(dispRamFrac-targetRam)>0.001f;
          StudioAnimator.Cancel(this,"home-metrics");
          dispFanFrac=targetFan;
          dispRamFrac=targetRam;
          metricsAnimInit=true;
          if(snapped && Visible && WindowState!=FormWindowState.Minimized)
            InvalidateHomeRect(757,166,234,315);
        } else if(Math.Abs(targetFan-dispFanFrac)>0.004f || Math.Abs(targetRam-dispRamFrac)>0.004f) {
          float sFan=dispFanFrac, sRam=dispRamFrac, elapsed=0f;
          const float dur=0.30f;
          StudioAnimator.Start(this,"home-metrics",dt=>{
            if(IsDisposed || Disposing || activeTab!="home" || !Visible || WindowState==FormWindowState.Minimized || Form.ActiveForm!=this) {
              dispFanFrac=targetFan;dispRamFrac=targetRam;
              if(!IsDisposed && !Disposing && activeTab=="home" && Visible && WindowState!=FormWindowState.Minimized)
                InvalidateHomeRect(757,166,234,315);
              return false;
            }
            elapsed+=dt;
            float p=StudioAnimator.EaseOutCubic(elapsed/dur);
            dispFanFrac=sFan+(targetFan-sFan)*p;
            dispRamFrac=sRam+(targetRam-sRam)*p;
            InvalidateHomeRect(757,166,234,315);
            if(elapsed>=dur){dispFanFrac=targetFan;dispRamFrac=targetRam;return false;}
            return true;
          });
        }

        // P2-7 Partial-rect invalidation on Home 1Hz ticks (avoids full-window repaint every second)
        ComputeLiveStatus(out Color liveDot, out string liveLabel, out _);
        string liveStatusKey=liveDot.ToArgb()+"|"+liveLabel;
        if(lastLiveStatusKey!=liveStatusKey) {
          lastLiveStatusKey=liveStatusKey;
          InvalidateHomeRect(344,18,154,34);
          SyncBreathTimer();
        }
        string summaryKey=liveSnap!=null
          ? string.Concat(liveSnap.FanMode,"|",liveSnap.ManualRpm,"|",liveSnap.FanCleaning,"|",liveSnap.CurveDisplayName(),"|",liveSnap.CpuPowerWatts,"|",liveSnap.TppWatts,"|",liveSnap.TgpOn,liveSnap.PpabOn,liveSnap.DState,"|",liveSnap.MaxFrameRate,"|",liveSnap.GfxModeCode,"|",liveSnap.PendingGfxModeCode)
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
          InvalidateHomeRect(757,166,234,315);
        }
        string footerKey=string.Concat(liveSnap!=null?liveSnap.CurveDisplayName():(state?.Curve??""),"|",state.Size);
        bool footerDirty=lastFooterRenderKey!=footerKey;
        if(footerDirty) lastFooterRenderKey=footerKey;
        if(previewDirty || footerDirty || changed) {
          InvalidateHomeRect(204,496,786,154);
        }
      } else if(changed) {
        page.Invalidate();
      }
      toast.CheckExpire();
    }

    void PaintPage(object sender,PaintEventArgs e) {
      var g=e.Graphics;Begin(g,dpi);
      PaintMicaCanvas(g,1032,674);
      var clipPx=e.ClipRectangle;
      var clip=clipPx.Width>0 && clipPx.Height>0
        ? new RectangleF(clipPx.X/dpi-1f,clipPx.Y/dpi-1f,clipPx.Width/dpi+2f,clipPx.Height/dpi+2f)
        : new RectangleF(0,0,1032,674);

      if(clip.IntersectsWith(new RectangleF(0,0,186,674))) {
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

        // Permanent left-rail mini telemetry (compact 1-line on Home; full 3-row card on subpages)
        var rs=state?.Reading;
        if(activeTab=="home") {
          string compact;
          if(rs!=null && (rs.CpuTemp.HasValue || rs.GpuTemp.HasValue || rs.GpuState==GpuTelemetryState.Sleeping)) {
            string cPart=rs.CpuTemp.HasValue?$"CPU {rs.CpuTemp.Value:0}°":"CPU --";
            string gPart=rs.GpuTemp.HasValue?$"GPU {rs.GpuTemp.Value:0}°":(rs.GpuState==GpuTelemetryState.Sleeping?"独显休眠":"GPU --");
            compact=cPart+" · "+gPart;
          } else {
            compact="等待实时读数";
          }
          Label(g,compact,18,574,150,22,FontSmall,Soft,false,StringAlignment.Near,"Segoe UI");
        } else {
          Color miniFill=IsLight?Color.FromArgb(148,255,255,255):Color.FromArgb(14,255,255,255);
          Box(g,14,450,156,140,8,miniFill,Divider);
          ComputeLiveStatus(out Color dotC, out _, out _);
          Dot(g,dotC,27,468,3f);
          Label(g,"实时遥测",35,459,122,18,FontSmall,Soft);

          // Row 1: CPU
          Color rCpuCol=rs?.CpuTemp!=null?ThermalColorForLevel(rs.CpuTemp,85.0,95.0,railCpuSev,Ink):Soft;
          Label(g,"CPU",24,484,42,20,FontSmall,Muted,false,StringAlignment.Near,"Segoe UI");
          Label(g,rs?.CpuTemp!=null?rs.CpuTemp.Value.ToString("0")+"°C":"--",66,484,94,20,FontCaption,rCpuCol,true,StringAlignment.Far,"Segoe UI");
          Box(g,24,507,136,2.5f,1.2f,TrackBg);
          if(rs?.CpuTemp!=null) {
            float fw=Math.Max(4f,Math.Min(136f,(float)(rs.CpuTemp.Value/100.0)*136f));
            Box(g,24,507,fw,2.5f,1.2f,railCpuSev>0?rCpuCol:DataCpu);
          }

          // Row 2: GPU
          Color rGpuCol=rs?.GpuTemp!=null?ThermalColorForLevel(rs.GpuTemp,78.0,88.0,railGpuSev,Ink):Soft;
          string rGpuTxt=rs?.GpuTemp!=null?rs.GpuTemp.Value.ToString("0")+"°C":(rs?.GpuState==GpuTelemetryState.Sleeping?"休眠":"--");
          Label(g,"GPU",24,518,42,20,FontSmall,Muted,false,StringAlignment.Near,"Segoe UI");
          Label(g,rGpuTxt,66,518,94,20,FontCaption,rGpuCol,rs?.GpuTemp!=null,StringAlignment.Far,rs?.GpuTemp!=null?"Segoe UI":"Microsoft YaHei UI");
          Box(g,24,541,136,2.5f,1.2f,TrackBg);
          if(rs?.GpuTemp!=null) {
            float fw=Math.Max(4f,Math.Min(136f,(float)(rs.GpuTemp.Value/100.0)*136f));
            Box(g,24,541,fw,2.5f,1.2f,railGpuSev>0?rGpuCol:DataGpu);
          }

          // Row 3: Fan RPM
          int railMaxRpm=Math.Max(2000,actions?.Capabilities?.MaxFanRpm ?? 5800);
          Label(g,"风扇",24,552,42,20,FontSmall,Muted);
          Label(g,rs?.FanRpm!=null?rs.FanRpm.Value.ToString("0")+" RPM":"--",64,552,96,20,FontCaption,rs?.FanRpm!=null?Ink:Soft,rs?.FanRpm!=null,StringAlignment.Far,"Segoe UI");
          Box(g,24,575,136,2.5f,1.2f,TrackBg);
          if(rs?.FanRpm!=null) {
            float fw=Math.Max(4f,Math.Min(136f,(float)(rs.FanRpm.Value/railMaxRpm)*136f));
            Box(g,24,575,fw,2.5f,1.2f,DataFan);
          }
        }

        Badge(g,preview?"只读试用":"已连接控制器",18,626,preview?(Color?)null:Success,preview?(Color?)null:Success);
      }

      if(activeTab!="home")return;

      var s=state?.Reading;
      if(clip.IntersectsWith(new RectangleF(200,10,158,48)))
        Label(g,"监控总览",204,14,152,42,FontTitle,Ink,true);

      if(clip.IntersectsWith(new RectangleF(340,16,162,38))) {
        ComputeLiveStatus(out Color liveDot, out string liveLabel, out bool allowBreath);
        if(allowBreath && breathVal>0.02f) {
          int haloA=Math.Max(0,Math.Min(255,(int)Math.Round(76f*(1f-breathVal*0.5f)*breathVal)));
          Dot(g,Color.FromArgb(haloA,liveDot),356,36,4f+3.8f*breathVal);
        }
        Dot(g,liveDot,356,36,4);
        Label(g,liveLabel,366,20,130,32,FontCaption,liveDot==Soft?Soft:(liveDot==Warn?Warn:Muted));
      }

      // Two-tone key-value summary line (no redundant preset repetition; full details in hover tooltip)
      if(clip.IntersectsWith(new RectangleF(200,52,636,32))) {
        if(liveSnap!=null) {
          var pairs=liveSnap.BuildSummaryPairs(actions?.Capabilities);
          float sx=205f, maxSummaryX=822f;
          for(int i=0;i<pairs.Count;i++) {
            var pair=pairs[i];
            float kw=(float)Math.Ceiling(MeasureText(g,pair.Key,FontCaption,false));
            float vw=(float)Math.Ceiling(MeasureText(g,pair.Val,FontCaption,false));
            if(i>0 && sx+kw+5f+vw>maxSummaryX-18f) {
              Label(g,"…",sx,56,18f,24,FontCaption,Soft,false);
              break;
            }
            Label(g,pair.Key,sx,56,kw+4f,24,FontCaption,Soft,false);
            sx+=kw+5f;
            Label(g,pair.Val,sx,56,Math.Min(vw+6f,maxSummaryX-sx),24,FontCaption,pair.IsWarn?Warn:Ink,false);
            sx+=vw+18f;
          }
        } else {
          string subLine=preview?"模拟切换预设只改变预览，读数来自现用版。":"选择预设会同步应用对应的性能和风扇设置。";
          Label(g,subLine,205,56,618,24,FontCaption,Muted);
        }
      }

      // Status Card (757, 166, 233, 314): Fan RPM + 270° arc gauge, Memory bar + GB readout, CPU/GPU Live Power 2-col strip
      if(clip.IntersectsWith(new RectangleF(755,164,237,318))) {
        FluentCard(g,757,166,233,314,CardRadius);
        Label(g,"运行状态",777,180,110,28,FontCardTitle,Ink,true);

        // Section 1: Fan RPM + 270-deg arc gauge
        Icon(g,"fan",Muted,777,228,15);
        Label(g,"风扇转速",797,224,98,22,FontCaption,Muted);
        MetricOrEmpty(g,s?.FanRpm?.ToString("0"),"RPM",777,276,24,12,Ink);
        bool isMaxFan=liveSnap?.FanMode==FanControlMode.Max || liveSnap?.FanCleaning==true;
        if(liveSnap!=null) {
          string fm=liveSnap.FanCleaning?"除尘中":liveSnap.FanMode==FanControlMode.Max?"狂暴":liveSnap.FanMode==FanControlMode.Manual?"手动":"自动";
          Badge(g,fm,777,290,isMaxFan?Warn:(Color?)null,isMaxFan?Warn:(Color?)null,88);
        }
        int maxRpm=Math.Max(2000,actions?.Capabilities?.MaxFanRpm ?? 5800);
        float rawFanFrac=s?.FanRpm!=null?Math.Max(0f,Math.Min(1f,(float)(s.FanRpm.Value/maxRpm))):0f;
        float fanFrac=s?.FanRpm!=null?(metricsAnimInit?dispFanFrac:rawFanFrac):0f;
        string fanPct=s?.FanRpm!=null?Math.Min(100,(int)Math.Round(rawFanFrac*100))+"%":"--";
        DrawArcGauge(g,936,268,28,5f,fanFrac,isMaxFan?Warn:DataFan,fanPct,"转速");

        using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,777,330,970,330);

        // Section 2: Memory bar + GB capacity readout
        Icon(g,"memory",Muted,777,344,15);
        Label(g,"内存占用",797,340,94,22,FontCaption,Muted);
        Label(g,s?.Ram!=null?s.Ram.Value+"%":"--",896,339,74,24,15,s?.Ram!=null?Ink:Soft,true,StringAlignment.Far,"Segoe UI");
        Box(g,777,370,193,6,3,TrackBg);
        float ramFrac=s?.Ram!=null?(metricsAnimInit?dispRamFrac:s.Ram.Value/100f):0f;
        float ramFill=Math.Max(0,Math.Min(193,193f*ramFrac));
        if(s?.Ram!=null && ramFill>0.5f)Box(g,777,370,Math.Max(6,ramFill),6,3,DataRam);
        double? totMem=MonitorSample.TotalMemoryGb();
        if(s?.Ram!=null && totMem.HasValue) {
          double usedMem=totMem.Value*s.Ram.Value/100.0;
          string totStr=Math.Abs(totMem.Value-Math.Round(totMem.Value))<0.15?Math.Round(totMem.Value).ToString("0"):totMem.Value.ToString("0.0");
          Label(g,$"{usedMem:0.0} / {totStr} GB",777,381,193,18,FontSmall,Soft,false,StringAlignment.Near,"Segoe UI");
        } else if(totMem.HasValue) {
          string totStr=Math.Abs(totMem.Value-Math.Round(totMem.Value))<0.15?Math.Round(totMem.Value).ToString("0"):totMem.Value.ToString("0.0");
          Label(g,$"共 {totStr} GB 物理内存",777,381,193,18,FontSmall,Soft);
        }

        using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,777,406,970,406);

        // Section 3: CPU & GPU Live Power 2-column strip
        Dot(g,DataCpu,781,428,3.2f);
        Label(g,"CPU 功耗",790,418,78,20,FontSmall,Soft);
        MetricOrEmpty(g,s?.CpuPower!=null?s.CpuPower.Value.ToString("0"):null,"W",777,462,18,11,Ink);

        using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,873,422,873,464);

        Dot(g,DataGpu,888,428,3.2f);
        Label(g,"GPU 功耗",897,418,74,20,FontSmall,Soft);
        MetricOrEmpty(g,s?.GpuPower!=null?s.GpuPower.Value.ToString("0"):null,"W",884,462,18,11,Ink);
      }

      if(clip.IntersectsWith(new RectangleF(202,494,790,158))) {
        FluentCard(g,204,496,786,154,CardRadius);
        Label(g,"浮窗预览",224,510,90,28,FontCardTitle,Ink,true);
        Label(g,state?.Layout?.Enabled==true?"自定义布局":MonitorOverlay.StyleName(MonitorOverlay.StyleKey),
          312,510,287,28,FontBody,Muted);
        if(sky!=null){
          using(var ring=Round(224,548,746,60,CardRadius))
          using(var tb=new TextureBrush(sky)){
            tb.TranslateTransform(224,548);
            tb.ScaleTransform(1f/dpi,1f/dpi);
            g.FillPath(tb,ring);
          }
          if(frame!=null){
            int maxW=Px(720), maxH=Px(48);
            int cx=Px(597), cy=Px(578);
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
          Box(g,224,548,746,60,CardRadius,Color.Transparent,CardStroke);
        }
        // Clean key-value footer aligned to x=224..970.
        Label(g,"风扇曲线",224,614,64,30,FontCaption,Soft);
        Label(g,liveSnap!=null?liveSnap.CurveDisplayName():(state?.Curve??"默认"),286,614,340,30,FontCaption,Ink);
        string sizeText=(state?.Size??40).ToString();
        float rightNoteW=MeasureText(g,"按区域缩放预览",FontCaption)+14;
        float sizeValW=MeasureText(g,sizeText,FontCaption,false,"Segoe UI")+12;
        float sizeKeyW=MeasureText(g,"浮窗大小",FontCaption)+14;
        float rx=970-rightNoteW;
        Label(g,"按区域缩放预览",rx,614,rightNoteW,30,FontCaption,Soft,false,StringAlignment.Far);
        rx-=14;
        Label(g,"·",rx,614,14,30,FontCaption,Soft,false,StringAlignment.Center);
        rx-=sizeValW;
        Label(g,sizeText,rx,614,sizeValW,30,FontCaption,Ink,false,StringAlignment.Center,"Segoe UI");
        rx-=sizeKeyW+2;
        Label(g,"浮窗大小",rx,614,sizeKeyW,30,FontCaption,Soft,false,StringAlignment.Far);
      }
    }
    protected override void Dispose(bool disposing){
      if(disposing){
        FinishTabTransition();
        tabCapIdle.Stop(); tabCapIdle.Dispose();
        ReleaseTabCaptureBuffers();
        StudioAnimator.CancelAll(this);
        if(actions!=null)actions.StateChanged-=OnActionsStateChanged;
        SystemEvents.UserPreferenceChanged-=OnUserPreferenceChanged;
        ThemeModeChanged-=OnThemeModeChanged;
        ThemeChanged-=OnThemeChanged;refresh.Dispose();frame?.Dispose();sky?.Dispose();brandIcon?.Dispose();help.Dispose();curves.Dispose();slotMenu.Dispose();
        UnregisterMicaHost();
      }
      base.Dispose(disposing);
    }
  }
}
