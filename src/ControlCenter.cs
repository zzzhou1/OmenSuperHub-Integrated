using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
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
    readonly bool preview;
    readonly float dpi=Dpi();
    readonly Timer refresh=new Timer{Interval=1000};
    readonly List<StudioButton> slots=new List<StudioButton>();
    readonly List<StudioButton> railButtons=new List<StudioButton>();
    readonly Dictionary<string,StudioButton> navByTab=new Dictionary<string,StudioButton>();
    readonly Dictionary<StudioButton,float> navLogicalY=new Dictionary<StudioButton,float>();
    readonly Dictionary<string,float> navYByTab=new Dictionary<string,float>();
    float pillTop=106f, pillBottom=122f;
    readonly List<StudioButton> cardButtons=new List<StudioButton>();
    readonly List<Control> homeControls=new List<Control>();
    readonly StudioButton mode,pause,background,notify,themeBtn,quick,fanManageBtn;
    readonly CenterTrend graph;
    readonly Canvas page=new Canvas();
    readonly CenterFanPage fanPage;
    readonly CenterPerfPage perfPage;
    readonly CenterOverlayPage overlayPage;
    readonly CenterKeysPage keysPage;
    readonly CenterSettingsPage settingsPage;
    readonly StudioToast toast;
    readonly ToolTip help=new ToolTip {InitialDelay=380,ReshowDelay=120};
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
    string activeTab="home", lastPresetKey, contextSlot, lastPreviewKey, lastSummaryTip;
    Bitmap sky,frame,brandIcon;
    bool light, hoverSummary, presetSwitchInProgress;
    internal string ActivePreset => state?.Preset;
    internal string ActiveTab => activeTab;
    sealed class Canvas:Panel{internal Canvas(){DoubleBuffered=true;}}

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
      page.MouseLeave+=(s,e)=>{if(hoverSummary){hoverSummary=false;if(!string.IsNullOrEmpty(lastSummaryTip)){lastSummaryTip="";help.SetToolTip(page,"");}}};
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

      themeBtn=ButtonAt(IsLight?"浅色主题":"深色主题",IsLight?"sun":"moon",12,512,156,36,()=>Run("theme"),Rail);
      themeBtn.FlatRail=true;
      help.SetToolTip(themeBtn,"切换 Win11 深色 / 浅色界面主题");
      railButtons.Add(themeBtn);
      notify=ButtonAt("切换提示","check",12,554,156,36,()=>Run("notice"),Rail);
      notify.FlatRail=true;notify.Switch=true;help.SetToolTip(notify,"开启或关闭切换预设时的短提示");
      railButtons.Add(notify);
      curves.DropDown.HandleCreated+=(s,e)=>ApplySmallCorners(curves.DropDown.Handle);

      // Right-click menu on custom preset cards (Rename / Curves)
      slotMenu.Renderer=new StudioMenuRenderer();
      slotMenu.HandleCreated+=(s,e)=>ApplySmallCorners(slotMenu.Handle);
      slotMenu.Items.Add("重命名此预设…",null,(s,e)=>PromptRenameSlot(contextSlot));
      slotMenu.Items.Add("打开风扇曲线库…",null,(s,e)=>Run("curve"));

      // Home page controls (kept directly on ControlCenter to preserve existing regression tests)
      var profiles=new[]{"office","daily","game","eco","fast"};
      for(int i=0;i<5;i++) {
        string slot=CurveLibrary.Slots[i];
        var b=ButtonAt("",profiles[i],204+162*i,100,154,52,()=>RequestSwitchPreset(slot,false),Page);
        b.Profile=true;
        b.MouseUp+=(s,e)=> {
          if(e.Button==MouseButtons.Right && actions!=null) {
            contextSlot=slot;
            slotMenu.BackColor=Card;
            foreach(ToolStripItem mi in slotMenu.Items) { mi.ForeColor=Ink; mi.Padding=new Padding(12,7,12,7); }
            slotMenu.Show(b,e.Location);
          }
        };
        slots.Add(b);
        homeControls.Add(b);
      }
      graph=new CenterTrend(dpi);
      graph.SetBounds(Px(204),Px(170),Px(552),Px(272));page.Controls.Add(graph);
      homeControls.Add(graph);
      mode=ButtonAt("看功耗",null,0,0,82,30,()=>Mode(!graph.Power),Card,graph);
      mode.Location=new Point(Px(406),Px(14));
      cardButtons.Add(mode);
      pause=ButtonAt("","pause",500,14,34,30,()=>Pause(!graph.Frozen),Card,graph);
      pause.AccessibleName="暂停或继续趋势图";
      help.SetToolTip(pause,"仅暂停曲线，监控和风扇控制照常运行");
      cardButtons.Add(pause);
      quick=ButtonAt("快速切换曲线","curve",843,26,158,36,OpenCurves,Page);
      homeControls.Add(quick);
      fanManageBtn=ButtonAt("调速","fan",908,184,82,26,()=>SelectTab("fan"),Card);
      help.SetToolTip(fanManageBtn,"前往风扇与散热页面切换自动、狂暴或手动定速");
      cardButtons.Add(fanManageBtn);
      homeControls.Add(fanManageBtn);
      background=ButtonAt(light?"深色背景":"浅色背景",null,628,470,94,32,ChangeBackground,Card);
      cardButtons.Add(background);
      homeControls.Add(background);
      var toggleOverlay=ButtonAt(preview?"桌面试放":"显示 / 隐藏","eye",730,470,121,32,()=>Run("toggle"),Card);
      cardButtons.Add(toggleOverlay);
      homeControls.Add(toggleOverlay);
      var editOverlay=ButtonAt("编辑浮窗","layout",859,470,123,32,()=>Run("layout"),Card);
      editOverlay.Primary=true;
      cardButtons.Add(editOverlay);
      homeControls.Add(editOverlay);

      // Sub-pages hosted cleanly on the right side (x=188..1032, aligned to x=204 content edge)
      var subBounds=new Rectangle(Px(188),0,Px(844),Px(674));
      fanPage=new CenterFanPage(dpi){Bounds=subBounds,Visible=false};
      fanPage.OpenCurveMenu=OpenCurvesAtFanPage;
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
      settingsPage.NotifyToast=ShowToast;
      page.Controls.Add(settingsPage);

      toast=new StudioToast(dpi);
      page.Controls.Add(toast);
      toast.BringToFront();

      sky=Backdrop();
      ThemeChanged+=OnThemeChanged;
      refresh.Tick+=(s,e)=>{
        toast.CheckExpire();
        if(Visible && WindowState!=FormWindowState.Minimized && Enabled)Tick();
      };
      Shown+=(s,e)=>{
        graph.Seed(CenterFeed.Recent(IntegratedEntry.ExistingData,MonitorSample.Now));
        Tick();refresh.Start();
      };
      Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized)refresh.Stop();else if(Visible)refresh.Start();};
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
        toast.BringToFront();
        Tick();
      } finally {
        if(batch)SetRedraw(page,true);
      }
      AnimateRailPill(activeTab);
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
        if(MessageBox.Show(this,
            $"「性能调校」中还有未应用的修改（{items}）。\n\n关闭控制中心将放弃这些草稿，确定关闭吗？",
            "关闭控制中心",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes) {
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
        if(MessageBox.Show(this,
            $"当前预设在「性能调校」中有未应用的修改（{items}）。\n\n切换预设将放弃这些未应用的草稿，确定要继续切换吗？",
            "放弃未应用修改",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes) {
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
      if(activeTab!="home" || liveSnap==null) {
        if(hoverSummary){hoverSummary=false;if(!string.IsNullOrEmpty(lastSummaryTip)){lastSummaryTip="";help.SetToolTip(page,"");}}
        return;
      }
      float lx=e.X/dpi, ly=e.Y/dpi;
      bool over=lx>=204 && lx<=835 && ly>=56 && ly<=84;
      if(over!=hoverSummary) {
        hoverSummary=over;
        string wanted=over?liveSnap.BuildFullSummaryTooltip(actions?.Capabilities):"";
        if(lastSummaryTip!=wanted){lastSummaryTip=wanted;help.SetToolTip(page,wanted);}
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
        StartPosition=FormStartPosition.CenterParent,
        BackColor=Page, ForeColor=Ink,
        ClientSize=new Size(Px(360),Px(148))
      }) {
        CaptionTheme(dlg);
        dlg.Icon=Properties.Resources.fan;
        var lbl=new Label {
          Text="输入新的预设名称（右键预设卡片可随时修改）：",
          ForeColor=Muted, BackColor=Page,
          Font=new Font("Microsoft YaHei UI",9.5f),
          Location=new Point(Px(18),Px(16)), Size=new Size(Px(324),Px(24))
        };
        var box=new TextBox {
          Text=current,
          BackColor=Card, ForeColor=Ink,
          Font=new Font("Microsoft YaHei UI",10.5f),
          Location=new Point(Px(18),Px(48)), Size=new Size(Px(324),Px(28))
        };
        var ok=new StudioButton(dpi,"保存","check",()=>{dlg.DialogResult=DialogResult.OK;dlg.Close();}){Primary=true,BackColor=Page};
        ok.SetBounds(Px(168),Px(96),Px(84),Px(34));
        var cancel=new StudioButton(dpi,"取消",null,()=>{dlg.DialogResult=DialogResult.Cancel;dlg.Close();}){BackColor=Page};
        cancel.SetBounds(Px(260),Px(96),Px(82),Px(34));
        dlg.Controls.AddRange(new Control[]{lbl,box,ok,cancel});
        dlg.AcceptButton=ok;dlg.CancelButton=cancel;
        if(dlg.ShowDialog(this)!=DialogResult.OK)return;
        var res=actions.RenamePreset(slot,box.Text);
        if(!res.Ok)MessageBox.Show(this,res.Message??"重命名失败","重命名预设",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        else Tick();
      }
    }

    void OnThemeChanged() {
      if(IsDisposed || Disposing)return;
      ApplyWindowChrome(this);
      BackColor=Page;page.BackColor=Page;graph.BackColor=Page;
      foreach(var b in railButtons){b.BackColor=Rail;b.Invalidate();}
      foreach(var b in slots){b.BackColor=Page;b.Invalidate();}
      foreach(var b in cardButtons){b.BackColor=Card;b.Invalidate();}
      quick.BackColor=Page;quick.Invalidate();
      themeBtn.Text=IsLight?"浅色主题":"深色主题";
      themeBtn.Glyph=IsLight?"sun":"moon";
      themeBtn.Invalidate();
      light=IsLight;
      background.Text=light?"深色背景":"浅色背景";
      background.Invalidate();
      sky?.Dispose();sky=Backdrop();
      lastPreviewKey=null;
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
    void OpenCurvesAtFanPage()=>OpenCurvesAt(fanPage);
    void OpenCurvesAt(Control anchor){
      if(state==null || PopulateCurves==null || !CurveLibrary.Slots.Contains(state.Preset))return;
      PopulateCurves(curves,state.Preset);
      curves.DropDown.BackColor=Card;
      curves.DropDown.Renderer=new StudioMenuRenderer();
      foreach(ToolStripMenuItem item in curves.DropDownItems){
        item.ForeColor=item.Checked?AccentText:Ink;
        item.Padding=new Padding(12,7,12,7);
      }
      if(anchor==quick)
        curves.DropDown.Show(quick,new Point(quick.Width,quick.Height),ToolStripDropDownDirection.BelowLeft);
      else
        curves.DropDown.Show(Cursor.Position);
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
      var image=new Bitmap(Px(759),Px(98));
      using(var g=Graphics.FromImage(image)){Begin(g,dpi);Aurora(g,759,98,light);}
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
      for(int i=0;i<5;i++){
        var key=CurveLibrary.Slots[i];var b=slots[i];string name=state.Names[key];
        if(!changed && b.Text==name)continue;
        b.Text=name;b.Active=key==next.Preset;b.AccessibleName=name+(b.Active?"，已选":"");
        help.SetToolTip(b,(preview?"模拟切换至":"切换至")+name+(actions!=null?"（右键可重命名）":""));b.Invalidate();
      }
      if(changed){
        notify.Active=state.Notices;notify.Glyph=state.Notices?"check":"more";
        notify.Text="切换提示";notify.Invalidate();
        quick.Enabled=CurveLibrary.Slots.Contains(state.Preset);
      }

      if(actions!=null) {
        liveSnap=actions.GetSnapshot();
        if(liveSnap!=null)liveSnap.Reading=next.Reading;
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
        if(frame==null || lastPreviewKey!=previewKey) {
          var data=MonitorOverlay.NamedSample(r??new MonitorSample(),preset);
          var image=OverlayLayout.RenderPreview(state.Layout,data,dpi*Math.Max(24,Math.Min(72,state.Size))/40f);
          frame?.Dispose();frame=image;
          lastPreviewKey=previewKey;
        }
        page.Invalidate();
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
      Label(g,"OMEN Hub",63,41,98,16,11,Muted,false,StringAlignment.Near,"Segoe UI");
      Label(g,"工作区",24,72,129,20,12,Soft,true);
      Label(g,"工具",24,274,129,20,12,Soft,true);
      Badge(g,preview?"只读试用":"已连接控制器",18,626,preview?Blue:Success,preview?AccentText:Success);

      if(activeTab!="home")return;

      Label(g,"监控总览",204,16,160,42,24,Ink,true);
      var s=state?.Reading;
      Dot(g,s==null?Soft:Success,358,38,4);
      if(s==null) {
        Label(g,"等待数据",368,22,120,32,13,Soft);
      } else {
        Label(g,"实时更新",368,22,58,32,13,Muted);
        Label(g,DateTimeOffset.FromUnixTimeSeconds((long)s.Ts).LocalDateTime.ToString("HH:mm:ss"),
          428,22,100,32,13,Muted,false,StringAlignment.Near,"Segoe UI");
      }
      string subLine=liveSnap!=null
        ? liveSnap.BuildSummary(actions?.Capabilities)
        : (preview?"模拟切换预设只改变预览，读数来自现用版。":"选择预设会同步应用对应的性能和风扇设置。");
      Label(g,subLine,205,58,630,24,13,Muted);

      FluentCard(g,772,170,233,272,8);
      Label(g,"运行状态",790,184,126,30,15,Ink,true);
      Icon(g,"fan",Mint,792,233,16);Label(g,"风扇转速",815,225,84,32,13,Muted);
      if(liveSnap!=null) {
        string fm=liveSnap.FanMode==FanControlMode.Max?"狂暴":liveSnap.FanMode==FanControlMode.Manual?"手动":"自动";
        float fw=BadgeWidth(g,fm,80);
        Badge(g,fm,986-fw,230,liveSnap.FanMode==FanControlMode.Max?Warn:Mint,liveSnap.FanMode==FanControlMode.Max?Warn:AccentText,80);
      }
      Metric(g,s?.FanRpm?.ToString("0")??"—","RPM",792,288,28,14,Ink);
      using(var p=new Pen(Divider,Hair(g)))g.DrawLine(p,792,312,984,312);
      Icon(g,"memory",Violet,792,333,16);Label(g,"内存占用",815,325,148,32,13,Muted);
      Metric(g,s?.Ram?.ToString()??"—","%",792,387,28,14,Ink);
      Box(g,792,405,192,6,3,TrackBg);
      float ramFill=Math.Max(0,Math.Min(192,192f*(s?.Ram??0)/100f));
      if(ramFill>0)Box(g,792,405,Math.Max(6,ramFill),6,3,Violet);

      FluentCard(g,204,458,801,192,8);
      Label(g,"浮窗预览",224,468,100,34,15,Ink,true);
      Label(g,state?.Layout?.Enabled==true?"自定义布局":MonitorOverlay.StyleName(MonitorOverlay.StyleKey),
        312,469,287,32,13,Muted);
      if(sky!=null){
        using(var ring=Round(224,513,759,98,8))
        using(var tb=new TextureBrush(sky)){
          tb.TranslateTransform(224,513);
          tb.ScaleTransform(1f/dpi,1f/dpi);
          g.FillPath(tb,ring);
        }
        if(frame!=null){
          int maxW=Px(732), maxH=Px(82);
          int cx=(int)Math.Round(603.5f*dpi), cy=Px(562);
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
        Box(g,224,513,759,98,8,Color.Transparent,CardStroke);
      }
      // Clean key-value footer without space padding.
      Label(g,"风扇曲线",224,615,64,30,12,Soft);
      Label(g,state?.Curve??"默认",286,615,340,30,12,Ink);
      string sizeText=(state?.Size??40).ToString();
      float rightNoteW=MeasureText(g,"按区域缩放预览",12)+14;
      float sizeValW=MeasureText(g,sizeText,12,false,"Segoe UI")+12;
      float sizeKeyW=MeasureText(g,"浮窗大小",12)+14;
      float rx=984-rightNoteW;
      Label(g,"按区域缩放预览",rx,615,rightNoteW,30,12,Soft,false,StringAlignment.Far);
      rx-=14;
      Label(g,"·",rx,615,14,30,12,Soft,false,StringAlignment.Center);
      rx-=sizeValW;
      Label(g,sizeText,rx,615,sizeValW,30,12,Ink,false,StringAlignment.Center,"Segoe UI");
      rx-=sizeKeyW+2;
      Label(g,"浮窗大小",rx,615,sizeKeyW,30,12,Soft,false,StringAlignment.Far);
    }
    protected override void Dispose(bool disposing){
      if(disposing){
        StudioAnimator.CancelAll(this);
        if(actions!=null)actions.StateChanged-=OnActionsStateChanged;
        ThemeChanged-=OnThemeChanged;refresh.Dispose();frame?.Dispose();sky?.Dispose();brandIcon?.Dispose();help.Dispose();curves.Dispose();slotMenu.Dispose();
      }
      base.Dispose(disposing);
    }
  }
}
