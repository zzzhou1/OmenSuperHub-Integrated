using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OmenSuperHub {
  // Staged builds use memory-only library edits. Never call Program or write the live settings.
  internal sealed class FeaturePreview : IDisposable {
    readonly Form owner;
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly Dictionary<string,string> slots = new Dictionary<string,string> {
      {"PresetCustom1","办公"}, {"PresetCustom2","日常"}, {"PresetCustom3","游戏"},
      {"PresetCustom4","续航"}, {"PresetCustom5","性能"}
    };
    string loc="right",device="",preset="PresetCustom1";
    int size=40;
    bool overlayVisible=true;
    CurveLibrary library;
    MonitorOverlay sampleWindow;
    string liveLocation;
    readonly System.Windows.Forms.Timer timeout=new System.Windows.Forms.Timer { Interval=5000 };
    readonly PhaseSettingsStore phase=new PhaseSettingsStore(Path.GetDirectoryName(IntegratedEntry.InstallPath),true);
    readonly PresetNotice notice=new PresetNotice();
    readonly PreviewActions previewActions;
    MonitorSample sample => PhaseTools.Example(slots.TryGetValue(preset,out var name)?name:preset);
    OverlayLayout layout => phase.Value.For(preset);

    internal FeaturePreview(Form history) {
      owner=history;
      StudioUi.SetTheme(phase.Value.Theme);
      using(var key=Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")){
        if(key!=null){
          foreach(string slot in CurveLibrary.Slots) slots[slot]=key.GetValue(slot+"Name") as string ?? slots[slot];
          preset=key.GetValue("CurrentPreset") as string ?? preset;
          MonitorOverlay.StyleKey=MonitorOverlay.NormalizeStyle(key.GetValue("IntegratedFloatingBarBg") as string);
          loc=key.GetValue("IntegratedFloatingBarLoc") as string ?? loc;
          device=key.GetValue("IntegratedFloatingBarScreen") as string ?? device;
          if(key.GetValue("IntegratedFloatingBarSize") is int value) size=Math.Max(24,Math.Min(72,value));
        }
      }
      previewActions=new PreviewActions(this);
      menu.Items.Add("自定义浮窗布局…",null,(s,e)=>CenterAction("layout"));
      menu.Items.Add("浮窗外观…",null,(s,e)=>OpenStyles());
      var presets=new ToolStripMenuItem("模拟切换预设");
      foreach(var pair in slots) {
        var item=new ToolStripMenuItem(pair.Value.Replace("&","&&"));
        item.Click+=(s,e)=>CenterAction(pair.Key);
        presets.DropDownOpening+=(s,e)=>item.Checked=preset==pair.Key;
        presets.DropDownItems.Add(item);
      }
      menu.Items.Add(presets);
      menu.Items.Add("全局快捷键…",null,(s,e)=>PhaseTools.Keys(owner,phase,slots,null));
      var show=new ToolStripMenuItem("预设切换提示") { Checked=phase.Value.ShowPreset };
      show.Click+=(s,e)=>{CenterAction("notice");show.Checked=phase.Value.ShowPreset;};
      menu.Opening+=(s,e)=>show.Checked=phase.Value.ShowPreset;
      menu.Items.Add(show);
      menu.Items.Add("备份与恢复演练…",null,(s,e)=>SettingsBackup.ShowDialog(owner,true));
      menu.Items.Add(new ToolStripSeparator());
      menu.Items.Add("风扇曲线库…",null,(s,e)=>OpenLibrary());
      var quick = new ToolStripMenuItem("快速切换曲线");
      quick.DropDownItems.Add("正在读取…");
      menu.Opening+=(s,e)=>{
        bool customSlot=slots.ContainsKey(preset);
        quick.Visible=customSlot;
        if(customSlot)quick.Text="快速切换曲线  ·  "+slots[preset].Replace("&","&&");
      };
      quick.DropDownOpening += (s,e) => {
        if(slots.ContainsKey(preset))
          CurveQuickMenu.Populate(quick,preset,ReadLibrary,(lib,id)=>lib.Bind(preset,id));
      };
      menu.Items.Add(quick);
      menu.Items.Add(new ToolStripSeparator());
      menu.Items.Add("拖动浮窗定位…",null,(s,e)=>CenterAction("move"));
      var corners=new ToolStripMenuItem("试放浮窗  ·  5 秒");
      foreach(var pair in new Dictionary<string,string>{{"left","左上角"},{"right","右上角"},{"bottomLeft","左下角"},{"bottomRight","右下角"}})
        corners.DropDownItems.Add(pair.Value,null,(s,e)=>{loc=pair.Key;DisplaySample();});
      menu.Items.Add(corners);
      menu.Items.Add("预览不会改动现用配置",null).Enabled=false;
      if(owner is ControlCenter center){
        center.Snapshot=CenterSnapshot;
        center.Command=CenterAction;
        center.Actions=previewActions;
        liveTempProvider = () => Tuple.Create(lastLiveReading?.CpuTemp, lastLiveReading?.GpuTemp);
        liveHintsProvider = () => Tuple.Create("预览模拟 · 可在设置中开关", "循环切换预设（模拟）");
        FanCurveForm.LiveTempProvider = liveTempProvider;
        HelpForm.LiveHintsProvider = liveHintsProvider;
        center.PopulateCurves=(root,slot)=>CurveQuickMenu.Populate(root,slot,ReadLibrary,(lib,id)=>{
          lib.Bind(slot,id);previewActions.RaiseChanged();center.Tick();
        });
        center.ContextMenuStrip=menu;
      }
      timeout.Tick+=(s,e)=>ClearSample();
    }

    bool libraryUnavailable;
    MonitorSample lastLiveReading;
    int previewSwitchVersion;
    CenterState CenterSnapshot(){
      var reading=CenterFeed.Current(IntegratedEntry.ExistingData);
      lastLiveReading=reading;
      if(liveLocation!=null && sampleWindow!=null)
        sampleWindow.UpdateLayout(reading??new MonitorSample(),liveLocation,ScreenForSample(),size,layout,sample.Preset);
      if(library==null && !libraryUnavailable){
        try{ReadLibrary();}
        catch(Exception e) when(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException){libraryUnavailable=true;}
      }
      return new CenterState{Preset=preset,Names=slots,Size=size,Notices=phase.Value.ShowPreset,
        Layout=layout,Curve=library?.Find(library.Binding(preset))?.Name??(libraryUnavailable?"读取失败":"默认"),
        Reading=reading};
    }
    void CenterAction(string id){
      if(slots.ContainsKey(id)){
        preset=id;
        previewSwitchVersion++;
        if(overlayVisible) DisplaySampleBelow(MonitorOverlay.NamedSample(lastLiveReading??new MonitorSample(),slots[id]));
        if(phase.Value.ShowPreset)notice.Show(slots[id],ScreenForSample(),sampleWindow?.Bounds??Rectangle.Empty,true);
        previewActions.RaiseChanged();
        return;
      }
      switch(id){
        case "history":
          var names=new Dictionary<string,string>(slots){{"PresetLightUse","轻度使用"},{"PresetExtreme","性能"},{"PresetGpuPriority","GPU 优先"}};
          using(var history=new MonitorHistoryForm(Path.Combine(IntegratedEntry.ExistingData,"history"),names)){
            history.ApplyTheme(StudioUi.IsLight);
            StudioUi.CaptionTheme(history);
            history.Icon=Properties.Resources.smallfan;
            history.ShowDialog(owner);
          }
          break;
        case "theme":PhaseTools.ToggleTheme(owner,phase);break;
        case "theme:system":PhaseTools.SetThemeMode(owner,phase,"system");break;
        case "theme:light":PhaseTools.SetThemeMode(owner,phase,"light");break;
        case "theme:dark":PhaseTools.SetThemeMode(owner,phase,"dark");break;
        case "toggle":
          if(sampleWindow!=null) ClearSample();
          else DisplaySampleBelow(MonitorOverlay.NamedSample(lastLiveReading??new MonitorSample(),sample.Preset));
          previewActions.RaiseChanged();
          break;
        case "layout":
          ClearSample();
          if(PhaseTools.Layout(owner,phase,slots,preset,true,size)) {
            if(overlayVisible) DisplaySampleBelow(MonitorOverlay.NamedSample(lastLiveReading??new MonitorSample(),sample.Preset));
            previewActions.RaiseChanged();
          }
          break;
        case "style":OpenStyles();break;
        case "curve":OpenLibrary();break;
        case "keys":PhaseTools.Keys(owner,phase,slots,null);break;
        case "notice":PhaseTools.ToggleNotice(owner,phase,notice);previewActions.RaiseChanged();break;
        case "backup":SettingsBackup.ShowDialog(owner,true);break;
        case "move":
          ClearSample();
          if(OverlayPlacement.TryMoveLayout(sample,loc,ScreenForSample(),size,layout,out string next,out string monitor)){
            loc=next;device=monitor;DisplaySample();previewActions.RaiseChanged();
          }
          break;
      }
    }

    void OpenStyles() {
      ClearSample();
      using(var dialog=new OverlayStyleForm(MonitorOverlay.StyleKey,size,true)){
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return;
        MonitorOverlay.StyleKey=dialog.Selection;
        // Avoid covering the installed overlay when comparing the two.
        DisplaySampleBelow(dialog.Example,true);
        previewActions.RaiseChanged();
      }
    }

    void DisplaySampleBelow(MonitorSample example,bool stock=false) {
      var screen=ScreenForSample();
      var area=screen.WorkingArea;
      var target=OverlayLayout.Target(stock?null:layout,area,loc,size,MonitorOverlay.GetScale(area),out float scale);
      int dy=target.Height+8;
      target.Offset(0,target.Bottom+dy<=area.Bottom ? dy : -dy);
      var position=OverlayPlacement.Encode(area,target);
      ShowSample(position,example,stock);
      if(!stock)liveLocation=position;
    }

    CurveLibrary ReadLibrary() {
      return library ?? (library = new CurveLibrary(Path.GetDirectoryName(IntegratedEntry.InstallPath),true,100,90,5800));
    }

    void OpenLibrary() {
      ClearSample();
      try {
        var lib=ReadLibrary();
        using(var dialog=new CurveLibraryForm(lib,slots,preset,lib.Bind,100,90,5800,true))
          dialog.ShowDialog(owner);
        previewActions.RaiseChanged();
      }catch(Exception e) when(e is IOException || e is InvalidDataException || e is UnauthorizedAccessException){
        StudioDialog.Show(owner,e.Message,"风扇曲线库",MessageBoxButtons.OK,MessageBoxIcon.Warning);
      }
    }

    Screen ScreenForSample()=>Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==device)??Screen.PrimaryScreen;
    void DisplaySample() => ShowSample(loc,MonitorOverlay.NamedSample(lastLiveReading??new MonitorSample(),sample.Preset));
    void ShowSample(string location,MonitorSample example,bool stock=false) {
      ClearSample();
      sampleWindow=new MonitorOverlay();
      sampleWindow.UpdateLayout(example,location,ScreenForSample(),size,stock?null:layout,example.Preset);
      timeout.Start();
    }
    void ClearSample(){
      timeout.Stop();
      liveLocation=null;
      sampleWindow?.Dispose();
      sampleWindow=null;
    }
    Func<Tuple<double?, double?>> liveTempProvider;
    Func<Tuple<string, string>> liveHintsProvider;

    public void Dispose(){
      if (liveTempProvider != null && ReferenceEquals(FanCurveForm.LiveTempProvider, liveTempProvider))
        FanCurveForm.LiveTempProvider = null;
      if (liveHintsProvider != null && ReferenceEquals(HelpForm.LiveHintsProvider, liveHintsProvider))
        HelpForm.LiveHintsProvider = null;
      ClearSample();notice.Dispose();timeout.Dispose();menu.Dispose();
    }

    // Pure in-memory IControlActions + IControlDiagnostics for Preview builds: ZERO Program / WMI / registry writes.
    sealed class PreviewActions : IControlActions, IControlDiagnostics {
      readonly FeaturePreview host;
      readonly ControlCapabilities caps;
      FanControlMode fanMode = FanControlMode.Auto;
      int manualRpm = 3000;
      string fanTable = "cool";
      string fanResponse = "medium";
      bool autoFanProtect = true;
      bool fanCleaning;
      int? cpuWatts = 65;
      int? tppWatts = 75;
      int maxFrameRate = 0; // -1=NotSet, 0=Unlimited, >0=FPS
      bool tgp = true, ppab = true;
      string dState = "normal";
      int gfxMode = 2; // Advanced Optimus
      int pendingGfxMode = -1;
      string omenAction = OmenKeyActions.Preset;
      readonly HashSet<string> omenCandidates = new HashSet<string> { "PresetCustom1", "PresetCustom2", "PresetCustom3", "PresetCustom4", "PresetCustom5" };
      string omenAppName = "";
      string omenShortcut = "";
      internal string SimulatedHotkeyError { get; set; }
      bool monCpu = true, monGpu = true, monFan = true;
      bool showCpuT = true, showCpuP = true, showCpuF = false;
      bool showGpuT = true, showGpuP = true, showGpuF = false;
      bool refreshHigh = false, tempRaw = false, pubPaused = false;
      bool autoStart = true, trayScrollSwitch = true;
      bool powerAutoSwitch = false;
      string powerAcPreset = "PresetCustom3", powerBatteryPreset = "PresetCustom4";
      int powerSwitchDelaySec = 3;
      string customIcon = "original";

      static int[] BuildPreviewFrameRates() => ControlCapabilities.BuildUniqueFrameRateMap();

      internal PreviewActions(FeaturePreview owner) {
        host = owner;
        caps = new ControlCapabilities {
          HasCpuPower = true,
          CpuPowerMin = 10,
          CpuPowerMax = 254,
          CpuPowerDefault = 65,
          HasTpp = true,
          TppMin = 20,
          TppMax = 254,
          TppDefault = 130,
          HasNvidiaGpu = true,
          HasHotSwitch = true,
          MaxFanRpm = 6000,
          HasFanClean = true,
          FanCleanLegacy = false,
          FanCleanDurationMs = 5000,
          FrameRates = BuildPreviewFrameRates(),
          GfxModes = new[] {
            new GfxModeOption { Code = 1, RawName = "Discrete", Label = "独显直连", Desc = "屏幕直连独显，游戏延迟更低、帧率更高（预览模拟，不修改硬件）", ConfirmUma = false },
            new GfxModeOption { Code = 0, RawName = "Hybrid", Label = "混合模式", Desc = "集显输出并按需调用独显，日常兼顾性能与续航（预览模拟）", ConfirmUma = false },
            new GfxModeOption { Code = 2, RawName = "NVIDIA Advanced Optimus", Label = "Advanced Optimus", Desc = "支持免重启智能切换独显直连与混合输出（预览模拟）", ConfirmUma = false },
            new GfxModeOption { Code = 3, RawName = "UMA", Label = "仅集显 (UMA)", Desc = "屏蔽独立显卡以获取最长续航（预览模拟）", ConfirmUma = true }
          }
        };
      }

      public ControlCapabilities Capabilities => caps;
      public event EventHandler StateChanged;
      internal void RaiseChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

      static string GfxLabel(int code) => code == 1 ? "独显直连" : code == 2 ? "Advanced Optimus" : code == 3 ? "仅集显 (UMA)" : "混合模式";

      Dictionary<string, string> BuildPreviewSubtitles(string activeCurve) {
        var map = new Dictionary<string, string> {
          { "PresetCustom1", "45W · 静音" },
          { "PresetCustom2", "65W · 均衡" },
          { "PresetCustom3", "85W · 散热" },
          { "PresetCustom4", "25W · 极静" },
          { "PresetCustom5", "115W · 满血" }
        };
        if (!string.IsNullOrEmpty(host.preset) && map.ContainsKey(host.preset)) {
          string fanTag = fanMode == FanControlMode.Max ? "狂暴"
            : fanMode == FanControlMode.Manual ? manualRpm + " RPM"
            : !string.IsNullOrEmpty(activeCurve) ? activeCurve
            : fanTable == "silent" ? "静音" : fanTable == "custom" ? "自定义" : "降温";
          string pName = host.slots.TryGetValue(host.preset, out var nm) ? nm : "";
          if (!string.IsNullOrEmpty(pName) && fanTag.Length > pName.Length && fanTag.StartsWith(pName, StringComparison.Ordinal)) {
            string rest = fanTag.Substring(pName.Length).TrimStart('·', ' ', '-', '/', '—');
            if (!string.IsNullOrEmpty(rest)) fanTag = rest;
          }
          map[host.preset] = cpuWatts.HasValue ? $"{cpuWatts.Value}W · {fanTag}" : fanTag;
        }
        return map;
      }

      public ControlSnapshot GetSnapshot() {
        var screens = Screen.AllScreens
          .OrderBy(sc => sc.Primary ? 0 : 1)
          .ThenBy(sc => sc.Bounds.Left)
          .Select((sc, idx) => new ScreenOption {
            DeviceName = sc.DeviceName,
            Label = $"显示器 {idx + 1}" + (sc.Primary ? "（主屏）" : ""),
            Primary = sc.Primary
          }).ToArray();
        string boundId = host.library?.Binding(host.preset);
        var boundEntry = host.library?.Find(boundId);
        string curveName = boundEntry?.Name;
        FanCurvePoint[] cpuCurvePts, gpuCurvePts;
        if (boundEntry?.RawProfile != null && boundEntry.RawProfile.CpuPoints.Count >= 2 && boundEntry.RawProfile.GpuPoints.Count >= 2) {
          cpuCurvePts = boundEntry.RawProfile.CpuPoints.ToArray();
          gpuCurvePts = boundEntry.RawProfile.GpuPoints.ToArray();
        } else if (fanTable == "silent") {
          cpuCurvePts = new[] {
            new FanCurvePoint(30, 0), new FanCurvePoint(60, 1800),
            new FanCurvePoint(82, 3400), new FanCurvePoint(95, 5000)
          };
          gpuCurvePts = new[] {
            new FanCurvePoint(30, 0), new FanCurvePoint(55, 1800),
            new FanCurvePoint(75, 3400), new FanCurvePoint(87, 5000)
          };
        } else {
          cpuCurvePts = new[] {
            new FanCurvePoint(40, 1600), new FanCurvePoint(55, 2200),
            new FanCurvePoint(70, 3200), new FanCurvePoint(82, 4400), new FanCurvePoint(92, 5600)
          };
          gpuCurvePts = new[] {
            new FanCurvePoint(40, 1600), new FanCurvePoint(55, 2400),
            new FanCurvePoint(68, 3400), new FanCurvePoint(78, 4600), new FanCurvePoint(85, 5600)
          };
        }
        var availPresets = CurveLibrary.Slots.Select(k => new PresetOption {
          Key = k,
          Name = host.slots.TryGetValue(k, out var n) ? n : k,
          IsCustom = true
        }).ToArray();
        var hk = host.phase.Value.Hotkeys;
        var hkItems = new List<HotkeySummaryItem>();
        int hkCount = 0;
        if (hk?.Bindings != null) {
          foreach (var kv in hk.Bindings) if (!string.IsNullOrWhiteSpace(kv.Value)) hkCount++;
          var pairs = new (string key, string label)[] {
            ("next", "下一预设"),
            ("toggle", "显示 / 隐藏浮窗"),
            ("history", "打开硬件历史"),
            ("PresetCustom1", host.slots.TryGetValue("PresetCustom1", out var s1) ? s1 : "办公"),
            ("PresetCustom2", host.slots.TryGetValue("PresetCustom2", out var s2) ? s2 : "日常"),
            ("PresetCustom3", host.slots.TryGetValue("PresetCustom3", out var s3) ? s3 : "游戏"),
            ("PresetCustom4", host.slots.TryGetValue("PresetCustom4", out var s4) ? s4 : "续航"),
            ("PresetCustom5", host.slots.TryGetValue("PresetCustom5", out var s5) ? s5 : "性能")
          };
          foreach (var p in pairs) {
            hk.Bindings.TryGetValue(p.key, out string bind);
            hkItems.Add(new HotkeySummaryItem { Label = p.label, Binding = string.IsNullOrWhiteSpace(bind) ? "未设置" : bind });
          }
        }
        return new ControlSnapshot {
          CurrentPreset = host.preset,
          CurrentPresetName = host.slots.TryGetValue(host.preset ?? "", out var pn) ? pn : host.preset,
          IsCustomPreset = host.slots.ContainsKey(host.preset ?? ""),
          PresetSwitchVersion = host.previewSwitchVersion,
          PresetNames = new Dictionary<string, string>(host.slots),
          PresetSubtitles = BuildPreviewSubtitles(curveName),
          FanMode = fanMode,
          ManualRpm = manualRpm,
          FanTable = fanTable,
          ActiveCurveName = curveName,
          PersistedCurveId = boundId,
          PersistedCurveName = curveName,
          FanResponse = fanResponse,
          AutoFanProtect = autoFanProtect,
          FanCleaning = fanCleaning,
          ActiveCpuCurve = cpuCurvePts,
          ActiveGpuCurve = gpuCurvePts,
          ControlCpuTemp = host.lastLiveReading?.CpuTemp,
          ControlGpuTemp = host.lastLiveReading?.GpuTemp,
          CpuPowerWatts = cpuWatts,
          TppWatts = tppWatts,
          MaxFrameRate = maxFrameRate,
          TgpOn = tgp,
          PpabOn = ppab,
          DState = dState,
          GfxModeCode = gfxMode,
          GfxModeLabel = GfxLabel(gfxMode),
          PendingGfxModeCode = pendingGfxMode,
          PendingGfxModeLabel = pendingGfxMode >= 0 ? GfxLabel(pendingGfxMode) : null,
          CanHotSwitch = caps.HasHotSwitch && (gfxMode == 0 || gfxMode == 2),
          OmenKeyAction = omenAction,
          OmenKeyCandidates = CurveLibrary.Slots.Where(k => omenCandidates.Contains(k)).ToArray(),
          OmenKeyAvailablePresets = availPresets,
          OmenKeyAppName = string.IsNullOrWhiteSpace(omenAppName) ? "未选择应用" : omenAppName,
          OmenKeyHasApp = !string.IsNullOrWhiteSpace(omenAppName),
          OmenKeyShortcutText = string.IsNullOrWhiteSpace(omenShortcut) ? "未设置组合键" : omenShortcut,
          OmenKeyHasShortcut = !string.IsNullOrWhiteSpace(omenShortcut),
          HotkeysEnabled = hk?.Enabled == true,
          HotkeysActive = hk?.Enabled == true && hkCount > 0 && string.IsNullOrEmpty(SimulatedHotkeyError),
          HotkeysError = hk?.Enabled == true ? SimulatedHotkeyError : null,
          HotkeysConfiguredCount = hkCount,
          HotkeySummary = hkItems.ToArray(),
          OverlayVisible = host.overlayVisible,
          OverlaySize = host.size,
          OverlayLoc = host.loc,
          OverlayScreen = host.device,
          OverlayStyleKey = MonitorOverlay.StyleKey,
          OverlayStyleName = MonitorOverlay.StyleName(MonitorOverlay.StyleKey),
          Layout = host.layout,
          Screens = screens,
          MonitorCpu = monCpu,
          MonitorGpu = monGpu,
          MonitorFan = monFan,
          ShowCpuTemp = showCpuT,
          ShowCpuPower = showCpuP,
          ShowCpuFreq = showCpuF,
          ShowGpuTemp = showGpuT,
          ShowGpuPower = showGpuP,
          ShowGpuFreq = showGpuF,
          RefreshHigh = refreshHigh,
          TempRaw = tempRaw,
          PublishingPaused = pubPaused,
          AutoStart = autoStart,
          TrayScrollSwitch = trayScrollSwitch,
          PowerAutoSwitch = powerAutoSwitch,
          PowerAcPreset = powerAcPreset,
          PowerBatteryPreset = powerBatteryPreset,
          PowerSwitchDelaySec = powerSwitchDelaySec,
          IsPowerOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online,
          CustomIcon = customIcon,
          Notices = host.phase.Value.ShowPreset,
          Reading = host.lastLiveReading
        };
      }

      public DeviceInfoSnapshot GetDeviceInfo(bool forceRefresh) => new DeviceInfoSnapshot {
        Model = "OMEN 16 (只读试用模拟)",
        CpuModel = "Intel Core i7-14650HX",
        GpuModel = "NVIDIA GeForce RTX 5060 Laptop",
        BiosVersion = "F.12",
        AdapterPower = "280 W",
        CpuTjMax = "100 °C",
        GpuTjMax = "87 °C",
        PawnIoState = "RUNNING (预览模拟)"
      };

      public Task<DeviceInfoSnapshot> GetDeviceInfoAsync(bool forceRefresh, CancellationToken ct)
        => Task.FromResult(GetDeviceInfo(forceRefresh));

      public Task<SensorSnapshot> ReadSensorsAsync(CancellationToken ct) => Task.FromResult(new SensorSnapshot {
        Ok = true,
        UpdatedAt = DateTime.Now.ToString("HH:mm:ss"),
        IrTemp = "46 ℃",
        AmbientTemp = "31 ℃",
        PchTemp = "54 ℃",
        VrTemp = "61 ℃",
        GpuPowerLimit = "115 W / 115 W"
      });

      public Task<GpuAppsSnapshot> ReadGpuAppsAsync(CancellationToken ct) => Task.FromResult(new GpuAppsSnapshot {
        Ok = true,
        UpdatedAt = DateTime.Now.ToString("HH:mm:ss"),
        SourceNote = "预览模拟数据（不访问真实硬件）",
        Apps = new[] {
          new GpuAppEntry { Pid = 12544, Name = "explorer.exe", FullPath = @"C:\Windows\explorer.exe" },
          new GpuAppEntry { Pid = 40268, Name = "Weixin.exe", FullPath = @"D:\Tencent\Weixin\Weixin.exe" },
          new GpuAppEntry { Pid = 11848, Name = "wallpaper64.exe", FullPath = @"D:\steam\steamapps\common\wallpaper_engine\wallpaper64.exe" },
          new GpuAppEntry { Pid = 55468, Name = "msedge.exe", FullPath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" }
        }
      });

      public Task<DisplayRouteSnapshot> ReadDisplayRouteAsync(CancellationToken ct) {
        var kind = gfxMode == 3 ? DisplayRouteKind.Integrated
          : (gfxMode == 1 || gfxMode == 2) ? DisplayRouteKind.Discrete : DisplayRouteKind.Integrated;
        return Task.FromResult(new DisplayRouteSnapshot {
          Ok = true,
          Kind = kind,
          GpuName = kind == DisplayRouteKind.Discrete ? "NVIDIA GeForce RTX 5060 Laptop GPU" : "Intel(R) UHD Graphics",
          Summary = kind == DisplayRouteKind.Discrete ? "独显直出（预览模拟）" : "集显输出（预览模拟）",
          Detail = "eDP 内置屏 · 240 Hz",
          UpdatedAt = DateTime.Now.ToString("HH:mm:ss")
        });
      }

      public CommandResult SwitchPreset(string presetKey) {
        if (fanCleaning) return CommandResult.Fail("正在执行模拟除尘，暂不可切换预设。");
        if (!host.slots.ContainsKey(presetKey)) return CommandResult.Fail("无效预设。");
        host.CenterAction(presetKey);
        return CommandResult.Success();
      }

      public CommandResult RenamePreset(string slotKey, string newName) {
        if (!host.slots.ContainsKey(slotKey)) return CommandResult.Fail("内置预设不支持重命名。");
        string trimmed = (newName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return CommandResult.Fail("预设名称不能为空。");
        if (host.slots.Any(p => p.Key != slotKey && string.Equals(p.Value, trimmed, StringComparison.Ordinal)))
          return CommandResult.Fail("预设名称重复。");
        host.slots[slotKey] = trimmed;
        RaiseChanged();
        return CommandResult.Success("预览模拟：已重命名为 " + trimmed);
      }

      public CommandResult SetFanAuto() {
        if (fanCleaning) return CommandResult.Fail("正在执行模拟除尘。");
        if (!monCpu && !monGpu) return CommandResult.Fail("自动风扇需要至少开启 CPU 或 GPU 监控。");
        fanMode = FanControlMode.Auto; RaiseChanged(); return CommandResult.Success("预览模拟：已切换为自动调速");
      }
      public CommandResult SetFanMax() {
        if (fanCleaning) return CommandResult.Fail("正在执行模拟除尘。");
        fanMode = FanControlMode.Max; RaiseChanged(); return CommandResult.Success("预览模拟：已切换为狂暴全速");
      }
      public CommandResult SetFanManualRpm(int rpm) {
        if (fanCleaning) return CommandResult.Fail("正在执行模拟除尘。");
        fanMode = FanControlMode.Manual;
        manualRpm = Math.Max(0, Math.Min(caps.MaxFanRpm, (int)Math.Round(rpm / 100.0) * 100));
        RaiseChanged();
        return CommandResult.Success($"预览模拟：已设定手动 {manualRpm} RPM");
      }
      public CommandResult SetFanTable(string table, string expectedPreset = null, int? expectedPresetVersion = null, string expectedCurveId = null) {
        if (fanCleaning) return CommandResult.Fail("正在执行模拟除尘。");
        if (expectedPreset != null && !string.Equals(host.preset, expectedPreset, StringComparison.Ordinal))
          return CommandResult.Fail("预设已切换，本次操作已取消。");
        if (expectedPresetVersion.HasValue && host.previewSwitchVersion != expectedPresetVersion.Value)
          return CommandResult.Fail("预设已切换，本次操作已取消。");
        string curBound = host.library?.Binding(host.preset);
        if (expectedPreset != null && !string.Equals(curBound, expectedCurveId, StringComparison.Ordinal))
          return CommandResult.Fail("曲线绑定已变更，本次操作已取消。");
        fanTable = table == "silent" || table == "custom" ? table : "cool";
        if (host.library != null && host.slots.ContainsKey(host.preset)) host.library.Bind(host.preset, null);
        RaiseChanged();
        return CommandResult.Success("预览模拟：已切换曲线模式");
      }
      public CommandResult SetFanResponse(string sensitivity) {
        if (sensitivity != "realtime" && sensitivity != "high" && sensitivity != "medium" && sensitivity != "low")
          return CommandResult.Fail("未知响应速度档位。");
        fanResponse = sensitivity;
        RaiseChanged();
        return CommandResult.Success("预览模拟：风扇响应速度已更新");
      }
      public CommandResult SetAutoFanProtect(bool enabled) {
        autoFanProtect = enabled;
        RaiseChanged();
        return CommandResult.Success(enabled ? "预览模拟：高温保护已开启" : "预览模拟：高温保护已关闭");
      }
      public CommandResult StartFanClean(IWin32Window owner) {
        if (fanCleaning) return CommandResult.Fail("预览模拟除尘正在进行中。");
        if (StudioDialog.Show(owner ?? host.owner, "预览模式将模拟 3 秒除尘倒计时，不会改动真实风扇转速。\n\n继续演示吗？",
            "风扇反转除尘（预览）", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
          return CommandResult.Success("已取消模拟除尘");
        fanCleaning = true;
        RaiseChanged();
        try {
          float d = StudioUi.Dpi();
          int Px(int v) => (int)Math.Round(v * d);
          using (var f = new Form {
            Text = "风扇反转除尘（预览模拟）",
            AutoScaleMode = AutoScaleMode.None,
            ClientSize = new Size(Px(336), Px(132)),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            ControlBox = false,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = StudioUi.Page,
            ForeColor = StudioUi.Ink
          })
          using (var t = new System.Windows.Forms.Timer { Interval = 1000 }) {
            StudioUi.CaptionTheme(f);
            int rem = 3;
            var lbl = new Label {
              Text = $"模拟除尘中，剩余 {rem} 秒…",
              Font = new Font("Microsoft YaHei UI", (float)Math.Round(StudioUi.FontBody * d), FontStyle.Regular, GraphicsUnit.Pixel),
              TextAlign = ContentAlignment.MiddleCenter,
              ForeColor = StudioUi.Ink,
              BackColor = StudioUi.Page,
              Bounds = new Rectangle(Px(16), Px(20), Px(304), Px(44))
            };
            var stop = new StudioButton(d, "停止", null, () => { t.Stop(); f.Close(); }) { BackColor = StudioUi.Page };
            stop.SetBounds(Px(118), Px(80), Px(100), Px(StudioUi.BtnHeight));
            t.Tick += (s, e) => { if (--rem <= 0) { t.Stop(); f.Close(); } else lbl.Text = $"模拟除尘中，剩余 {rem} 秒…"; };
            f.Controls.AddRange(new Control[] { lbl, stop });
            f.Disposed += (s, e) => lbl.Font?.Dispose();
            t.Start();
            f.ShowDialog(owner ?? host.owner);
          }
        } finally {
          fanCleaning = false;
          RaiseChanged();
        }
        return CommandResult.Success("预览模拟：风扇除尘演示已结束");
      }
      public CommandResult SetCpuPower(int? watts) {
        cpuWatts = watts.HasValue ? (int?)Math.Max(10, Math.Min(254, watts.Value)) : null;
        RaiseChanged();
        return CommandResult.Success(cpuWatts.HasValue ? $"预览模拟：CPU 功耗上限 {cpuWatts.Value} W" : "预览模拟：已取消 CPU 功耗限制");
      }
      public CommandResult SetTppPower(int? watts) {
        tppWatts = watts.HasValue ? (int?)Math.Max(20, Math.Min(254, watts.Value)) : null;
        RaiseChanged();
        return CommandResult.Success(tppWatts.HasValue ? $"预览模拟：TPP 联合功耗 {tppWatts.Value} W" : "预览模拟：TPP 已设为不设置");
      }
      public CommandResult SetMaxFrameRate(int fps) {
        maxFrameRate = fps < 0 ? -1 : Math.Max(0, Math.Min(1000, fps));
        RaiseChanged();
        return CommandResult.Success(maxFrameRate < 0 ? "预览模拟：限帧已设为不设置" : maxFrameRate == 0 ? "预览模拟：限帧已设为不限制" : $"预览模拟：GPU 限帧 {maxFrameRate} FPS");
      }
      public CommandResult SetGpuPower(bool tgpOn, bool ppabOn, string dStateVal) {
        tgp = tgpOn; ppab = ppabOn; dState = dStateVal == "low" ? "low" : "normal";
        RaiseChanged();
        return CommandResult.Success("预览模拟：已更新 GPU 功耗策略");
      }
      public CommandResult SetGfxMode(int modeCode) {
        gfxMode = modeCode;
        pendingGfxMode = modeCode != 2 ? modeCode : -1;
        RaiseChanged();
        return CommandResult.Success($"预览模拟：已切换 BIOS 显卡模式至 {GfxLabel(modeCode)}（不改动真实硬件）", needReboot: pendingGfxMode >= 0);
      }
      public CommandResult TriggerHotSwitch() => CommandResult.Success("预览模拟：热切换面板调用（未改动真实硬件）");
      public CommandResult SetOmenKeyAction(string action) {
        if (!OmenKeyActions.IsKnown(action)) return CommandResult.Fail("未知动作。");
        if (action == OmenKeyActions.App && string.IsNullOrWhiteSpace(omenAppName)) omenAppName = "notepad.exe (模拟)";
        if (action == OmenKeyActions.Shortcut && string.IsNullOrWhiteSpace(omenShortcut)) omenShortcut = "Ctrl+Alt+S";
        omenAction = action;
        RaiseChanged();
        return CommandResult.Success("预览模拟：OMEN 键动作已更新");
      }
      public CommandResult SetOmenKeyCandidate(string presetKey, bool enabled) {
        if (!host.slots.ContainsKey(presetKey)) return CommandResult.Fail("无效预设。");
        if (enabled) omenCandidates.Add(presetKey);
        else {
          if (omenCandidates.Count <= 1 && omenCandidates.Contains(presetKey))
            return CommandResult.Fail("至少需要保留一个参与切换的候选预设。");
          omenCandidates.Remove(presetKey);
        }
        RaiseChanged();
        return CommandResult.Success();
      }
      public void SelectOmenApp(bool uwp) {
        omenAppName = uwp ? "Windows 终端 (模拟 UWP)" : "notepad.exe (模拟)";
        omenAction = OmenKeyActions.App;
        RaiseChanged();
      }
      public CommandResult ClearOmenApp() {
        omenAppName = "";
        if (omenAction == OmenKeyActions.App) omenAction = OmenKeyActions.None;
        RaiseChanged();
        return CommandResult.Success("预览模拟：已清除启动应用");
      }
      public void SelectOmenShortcut() {
        omenShortcut = "Ctrl+Shift+M";
        omenAction = OmenKeyActions.Shortcut;
        RaiseChanged();
      }
      public CommandResult ClearOmenShortcut() {
        omenShortcut = "";
        if (omenAction == OmenKeyActions.Shortcut) omenAction = OmenKeyActions.None;
        RaiseChanged();
        return CommandResult.Success("预览模拟：已清除组合键");
      }
      public CommandResult SetHotkeysEnabled(bool enabled) {
        if (enabled && !string.IsNullOrEmpty(SimulatedHotkeyError)) {
          RaiseChanged();
          return CommandResult.Fail(SimulatedHotkeyError);
        }
        host.phase.Value.Hotkeys.Enabled = enabled;
        RaiseChanged();
        return CommandResult.Success(enabled ? "预览模拟：全局快捷键已启用（不注册系统热键）" : "预览模拟：全局快捷键已关闭");
      }
      public CommandResult SetOverlayVisible(bool visible) {
        host.overlayVisible = visible;
        if (visible) host.DisplaySampleBelow(MonitorOverlay.NamedSample(host.lastLiveReading ?? new MonitorSample(), host.sample.Preset));
        else host.ClearSample();
        RaiseChanged();
        return CommandResult.Success();
      }
      public CommandResult SetOverlaySize(int nextSize) {
        host.size = Math.Max(24, Math.Min(72, (int)Math.Round(nextSize / 4.0) * 4));
        RaiseChanged();
        return CommandResult.Success($"预览模拟：浮窗字号 {host.size}");
      }
      public CommandResult SetOverlayScreen(string deviceName) { host.device = deviceName ?? ""; RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetOverlayCorner(string corner) { host.loc = corner; host.DisplaySample(); RaiseChanged(); return CommandResult.Success(); }
      public CommandResult ResetOverlayPosition() { host.device = ""; host.loc = "right"; host.DisplaySample(); RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetMonitorCpu(bool on) {
        if (!on && !monGpu && fanMode == FanControlMode.Auto) return CommandResult.Fail("自动风扇模式下不能关闭最后一个温度监控源。");
        monCpu = on; RaiseChanged(); return CommandResult.Success();
      }
      public CommandResult SetMonitorGpu(bool on) {
        if (!on && !monCpu && fanMode == FanControlMode.Auto) return CommandResult.Fail("自动风扇模式下不能关闭最后一个温度监控源。");
        monGpu = on; RaiseChanged(); return CommandResult.Success();
      }
      public CommandResult SetMonitorFan(bool on) { monFan = on; RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetMonitorMetric(string key, bool on) {
        switch (key) {
          case "ShowCPUTemp": showCpuT = on; break;
          case "ShowCPUPower": showCpuP = on; break;
          case "ShowCPUFrequency": showCpuF = on; break;
          case "ShowGPUTemp": showGpuT = on; break;
          case "ShowGPUPower": showGpuP = on; break;
          case "ShowGPUFrequency": showGpuF = on; break;
        }
        RaiseChanged(); return CommandResult.Success();
      }
      public CommandResult SetRefreshHigh(bool high) { refreshHigh = high; RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetTempRaw(bool raw) { tempRaw = raw; RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetPublishingPaused(bool paused) { pubPaused = paused; RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetAutoStart(bool on) { autoStart = on; RaiseChanged(); return CommandResult.Success(); }
      public CommandResult SetTrayScrollSwitch(bool on) { trayScrollSwitch = on; RaiseChanged(); return CommandResult.Success(on ? "预览模拟：已启用托盘滚轮切档" : "预览模拟：已关闭托盘滚轮切档"); }
      public CommandResult SetPowerAutoSwitch(bool enabled, string acPreset, string batteryPreset, int delaySec) {
        powerAutoSwitch = enabled;
        if (!string.IsNullOrEmpty(acPreset)) powerAcPreset = acPreset;
        if (!string.IsNullOrEmpty(batteryPreset)) powerBatteryPreset = batteryPreset;
        powerSwitchDelaySec = Math.Max(0, Math.Min(15, delaySec));
        RaiseChanged();
        return CommandResult.Success(enabled ? "预览模拟：已开启电源自动切换预设" : "预览模拟：已关闭电源自动切换预设");
      }
      public CommandResult SetCustomIcon(string mode) { customIcon = mode ?? "original"; RaiseChanged(); return CommandResult.Success(); }
      public void OpenHelp() { StudioDialog.Show(host.owner, "当前为只读预览模式，不会改动现用配置或硬件状态。", "OSH 预览", MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }
  }
}
