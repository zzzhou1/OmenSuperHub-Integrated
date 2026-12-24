using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace OmenSuperHub {
  static partial class Program {
    static PhaseSettingsStore phaseStore;
    static PhaseHotkeys phaseKeys;
    static PresetNotice phaseNotice;
    static bool restartAfterRestore, phaseBusy;
    static ControlCenter controlCenter;
    static Point? lastControlCenterLocation;

    static void OpenControlCenter() {
      if(phaseStore==null || monitorClosing || phaseBusy)return;
      if(controlCenter==null || controlCenter.IsDisposed) {
        controlCenter=new ControlCenter(false);
        if(lastControlCenterLocation.HasValue) {
          Point saved=lastControlCenterLocation.Value;
          Rectangle work;
          try { work=Screen.FromPoint(saved).WorkingArea; }
          catch { work=StudioUi.ResolveWorkingArea(null); }
          int x=Math.Max(work.Left,Math.Min(saved.X,work.Right-controlCenter.Width));
          int y=Math.Max(work.Top,Math.Min(saved.Y,work.Bottom-controlCenter.Height));
          controlCenter.StartPosition=FormStartPosition.Manual;
          controlCenter.Location=new Point(x,y);
        }
        var cc = controlCenter;
        cc.FormClosing+=(s,e)=> {
          if(cc!=null && cc.WindowState==FormWindowState.Normal)
            lastControlCenterLocation=cc.Location;
        };
        cc.FormClosed+=(s,e)=> {
          if(ReferenceEquals(controlCenter,cc))controlCenter=null;
        };
        controlCenter.Actions=GetControlActions();
        controlCenter.PopulateCurves=(root,slot)=>CurveQuickMenu.Populate(root,slot,
          ()=>ReadCurveLibraryFast()??ReadCurveLibrary(),(lib,id)=>{
            if(slot==currentPreset && !monitorSleeping && !phaseBusy && !monitorClosing)BindFanCurve(lib,slot,id);
          });
        controlCenter.SeedRecentSamples=spanSec=>{
          var mem=GetRecentMemorySamples(MonitorSample.Now,spanSec);
          return mem.Count>0?mem:CenterFeed.Recent(MonitorRoot,MonitorSample.Now,spanSec);
        };
        controlCenter.Snapshot=()=>phaseStore==null?null:new CenterState {
          Names=CurveLibrary.Slots.ToDictionary(k=>k,GetPresetDisplayName),
          Preset=currentPreset,Curve=activeCurveName??fanTable,Reading=lastReading,
          Layout=phaseStore.Value.For(currentPreset),Size=textSize,Notices=phaseStore.Value.ShowPreset
        };
        controlCenter.Command=id=>{
          if(phaseBusy || movingOverlay || monitorSleeping || monitorClosing || phaseStore==null)return;
          switch(id) {
            case "layout":case "keys":case "backup":OpenPhaseTool(id);break;
            case "notice":PhaseTools.ToggleNotice(controlCenter,phaseStore,phaseNotice);NotifyControlStateChanged();break;
            case "theme":PhaseTools.ToggleTheme(controlCenter,phaseStore);break;
            case "theme:system":PhaseTools.SetThemeMode(controlCenter,phaseStore,"system");break;
            case "theme:light":PhaseTools.SetThemeMode(controlCenter,phaseStore,"light");break;
            case "theme:dark":PhaseTools.SetThemeMode(controlCenter,phaseStore,"dark");break;
            case "move":MoveOverlay();break;
            case "curve":OpenCurveLibrary();NotifyControlStateChanged();break;
            case "style":ChooseOverlayStyle();break;
            default:InvokeShortcut(id);break;
          }
        };
        controlCenter.Show();
      }
      if(controlCenter.WindowState==FormWindowState.Minimized)controlCenter.WindowState=FormWindowState.Normal;
      controlCenter.BringToFront();
      controlCenter.Activate();
    }

    static void StartPhaseOne() {
      phaseStore=new PhaseSettingsStore(AppDomain.CurrentDomain.BaseDirectory,false);
      StudioUi.SetTheme(phaseStore.Value.Theme);
      phaseNotice=new PresetNotice();
      phaseKeys=new PhaseHotkeys(InvokeShortcut);
      string error=phaseStore.Error;
      if(error==null)phaseKeys.TryApply(phaseStore.Value.Hotkeys,out error);
      if(error!=null) {
        Logger.Error("浮窗与快捷键设置："+error);
        trayIcon?.ShowBalloonTip(5000,"OSH · 快捷键未启用",error,ToolTipIcon.Warning);
      }
      ShowFloatingForm();
    }

    static void StopPhaseOne() {
      controlCenter?.Dispose();controlCenter=null;
      phaseKeys?.Dispose();phaseKeys=null;
      phaseNotice?.Dispose();phaseNotice=null;
      phaseStore=null;
    }

    static void InvokeShortcut(string command) {
      if(phaseBusy || monitorClosing || monitorSleeping || movingOverlay || restartAfterRestore ||
        Application.OpenForms.Cast<Form>().Any(f=>f.Modal))return;
      try {
        switch(command) {
          case "next": if(!IsFanCleaning)CyclePresetCandidate(1);break;
          case "toggle": ToggleFloatingBar();break;
          case "history": ShowMonitorHistory();break;
          default:
            if(!IsFanCleaning && command!=currentPreset && CurveLibrary.Slots.Contains(command) && IsPresetAvailable(command))
              applyPresetLogic(command);
            break;
        }
      } catch(Exception ex){Logger.Error("快捷键操作失败："+ex.Message);}
    }

    static void OnPresetSwitched() {
      if(phaseStore==null || monitorClosing || monitorSleeping || restartAfterRestore)return;
      ShowFloatingForm();
      if(phaseStore.Value.ShowPreset)
        phaseNotice.Show(GetCurrentPresetDisplayName(),GetFloatingScreen(),overlay?.Bounds??Rectangle.Empty,false);
    }

    static void OpenPhaseTool(string tool) {
      if(phaseBusy || phaseStore==null || monitorClosing || movingOverlay || restartAfterRestore)return;
      phaseBusy=true;
      try {
        var names=CurveLibrary.Slots.ToDictionary(k=>k,GetPresetDisplayName);
        switch(tool) {
          case "layout":
            if(PhaseTools.Layout(DialogOwner,phaseStore,names,currentPreset,false,textSize)){ShowFloatingForm();NotifyControlStateChanged();}
            break;
          case "keys":
            PhaseTools.Keys(DialogOwner,phaseStore,names,phaseKeys);
            NotifyControlStateChanged();
            break;
          case "backup":
            if(libraryDialog!=null && !libraryDialog.IsDisposed || Application.OpenForms.Cast<Form>().Any(f=>f.Modal)) {
              StudioDialog.Show(DialogOwner,"请先关闭其他设置窗口，再打开备份与恢复。","OSH",MessageBoxButtons.OK,MessageBoxIcon.Information);return;
            }
            if(SettingsBackup.ShowDialog(DialogOwner,false)) {
              restartAfterRestore=true;
              Exit();
            }
            break;
        }
      } finally { phaseBusy = false; TryReplayDeferredPowerAutoSwitch(); }
    }

    static CommandResult ApplyHotkeysEnabledShared(bool enabled) {
      if(phaseBusy || phaseStore==null || phaseKeys==null || monitorClosing)
        return CommandResult.Fail("当前状态暂不可切换全局快捷键。");
      var change=phaseStore.Value.Copy();
      change.Hotkeys.Enabled=enabled;
      if(!phaseKeys.TryApplyAndSave(change.Hotkeys,()=>phaseStore.Save(change),out string error)) {
        NotifyControlStateChanged();
        return CommandResult.Fail(error ?? "全局快捷键注册失败。");
      }
      NotifyControlStateChanged();
      return CommandResult.Success(enabled ? "全局快捷键已启用" : "全局快捷键已关闭");
    }

    static void RestartRestoredSession() {
      if(!restartAfterRestore)return;
      try {
        Process.Start(new ProcessStartInfo { FileName=Application.ExecutablePath,
          WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory, UseShellExecute=true });
      } catch(Exception ex) {
        StudioDialog.Show(null,"设置已恢复，请手动启动 OSH。\n"+ex.Message,"OSH",MessageBoxButtons.OK,MessageBoxIcon.Warning);
      }
    }

    static ToolStripMenuItem PhaseMenu() {
      var menu=new ToolStripMenuItem("个性化与备份");
      menu.DropDownItems.Add("自定义浮窗布局…",null,(s,e)=>OpenPhaseTool("layout"));
      menu.DropDownItems.Add("全局快捷键…",null,(s,e)=>OpenPhaseTool("keys"));
      var notice=new ToolStripMenuItem("预设切换提示");
      menu.DropDownOpening+=(s,e)=>notice.Checked=phaseStore?.Value.ShowPreset==true;
      notice.Click+=(s,e)=>{
        if(phaseStore==null || phaseBusy)return;
        PhaseTools.ToggleNotice(DialogOwner,phaseStore,phaseNotice);
        notice.Checked=phaseStore.Value.ShowPreset;
        NotifyControlStateChanged();
      };
      menu.DropDownItems.Add(notice);
      menu.DropDownItems.Add(new ToolStripSeparator());
      menu.DropDownItems.Add("备份与恢复…",null,(s,e)=>OpenPhaseTool("backup"));
      return menu;
    }
  }

  // Shared editors, with persistence supplied by the caller. Preview never creates a hotkey window.
  internal static class PhaseTools {
    internal static MonitorSample Example(string name) => new MonitorSample {
      CpuTemp=64,CpuPower=45,GpuTemp=51,GpuPower=30,Ram=66,FanRpm=2600,CpuClock=4838,GpuClock=2312,Preset=name
    };
    internal static bool Layout(IWin32Window owner,PhaseSettingsStore store,Dictionary<string,string> slots,string preset,bool preview,int textSize) {
      var names=new Dictionary<string,string>{{"global","通用布局"}};
      foreach(var pair in slots)names.Add(pair.Key,pair.Value);
      var change=store.Value.Copy();
      using(var dialog=new LayoutEditor(change.Layouts,names,preset,Example(names.TryGetValue(preset??"",out string name)?name:"日常"),
        preview,layouts=>{change.Layouts=layouts;return store.Save(change);})) {
        dialog.UseTextSize(textSize);
        return dialog.ShowDialog(owner)==DialogResult.OK;
      }
    }
    internal static void Keys(IWin32Window owner,PhaseSettingsStore store,Dictionary<string,string> names,PhaseHotkeys keys) {
      var change=store.Value.Copy();
      PhaseHotkeys.Edit(owner,change.Hotkeys,names,keys==null,settings=>{
        change.Hotkeys=settings;
        if(keys==null)return store.Save(change);
        return keys.TryApplyAndSave(settings,()=>store.Save(change),out string error)?null:error;
      });
    }
    internal static void ToggleNotice(IWin32Window owner,PhaseSettingsStore store,PresetNotice notice) {
      var change=store.Value.Copy();
      change.ShowPreset=!change.ShowPreset;
      string error=store.Save(change);
      if(error!=null)StudioDialog.Show(owner,error,"预设提示",MessageBoxButtons.OK,MessageBoxIcon.Warning);
      else if(!change.ShowPreset)notice.Clear();
    }
    internal static void ToggleTheme(IWin32Window owner,PhaseSettingsStore store) {
      SetThemeMode(owner,store,StudioUi.IsLight?"dark":"light");
    }
    internal static void SetThemeMode(IWin32Window owner,PhaseSettingsStore store,string mode) {
      string next=mode=="light"?"light":mode=="dark"?"dark":"system";
      var change=store.Value.Copy();
      change.Theme=next;
      string error=store.Save(change);
      if(error!=null)StudioDialog.Show(owner,error,"界面主题",MessageBoxButtons.OK,MessageBoxIcon.Warning);
      else StudioUi.SetTheme(next);
    }
  }
}
