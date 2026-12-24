using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OmenSuperHub {
  internal enum FanControlMode {
    Auto = 0,
    Max = 1,
    Manual = 2
  }

  internal enum DisplayRouteKind {
    Unknown = 0,
    Discrete = 1,
    Integrated = 2,
    PanelInactive = 3
  }

  internal sealed class ScreenOption {
    internal string DeviceName;
    internal string Label;
    internal bool Primary;
  }

  internal sealed class GfxModeOption {
    // 0=Hybrid, 1=Discrete, 2=Optimus, 3=UMA
    internal int Code;
    internal string RawName;
    internal string Label;
    internal string Desc;
    internal bool ConfirmUma;
  }

  internal sealed class PresetOption {
    internal string Key;
    internal string Name;
    internal bool IsCustom;
  }

  internal sealed class HotkeySummaryItem {
    internal string Label;
    internal string Binding;
  }

  internal sealed class SensorSnapshot {
    internal bool Ok;
    internal string Error;
    internal string UpdatedAt = "";
    internal string IrTemp = "—";
    internal string AmbientTemp = "—";
    internal string PchTemp = "—";
    internal string VrTemp = "—";
    internal string GpuPowerLimit = "—";
  }

  internal sealed class GpuAppEntry {
    internal int Pid;
    internal string Name;
    internal string FullPath;
  }

  internal sealed class GpuAppsSnapshot {
    internal bool Ok;
    internal string Error;
    internal string UpdatedAt = "";
    internal string SourceNote = "";
    internal GpuAppEntry[] Apps = new GpuAppEntry[0];
  }

  internal sealed class DisplayRouteSnapshot {
    internal bool Ok;
    internal DisplayRouteKind Kind;
    internal string GpuName = "—";
    internal string Summary = "暂无法确认";
    internal string Detail = "";
    internal string UpdatedAt = "";
  }

  internal sealed class ControlCapabilities {
    internal static int[] BuildUniqueFrameRateMap() {
      var list = new List<int> { 0 };
      for (int v = 1; v <= 5; v += 1) list.Add(v);
      for (int v = 10; v <= 60; v += 5) list.Add(v);
      for (int v = 70; v <= 240; v += 10) list.Add(v);
      for (int v = 260; v <= 1000; v += 20) list.Add(v);
      return list.ToArray();
    }

    internal bool HasCpuPower;
    internal int CpuPowerMin = 10;
    internal int CpuPowerMax = 254;
    internal int CpuPowerDefault = 100;
    internal bool HasTpp;
    internal int TppMin = 20;
    internal int TppMax = 254;
    internal int TppDefault = 100;
    internal bool HasNvidiaGpu;
    internal bool HasHotSwitch;
    internal GfxModeOption[] GfxModes = new GfxModeOption[0];
    internal int[] FrameRates = new int[0];
    internal int MaxFanRpm = 5800;
    internal bool HasFanClean;
    internal bool FanCleanLegacy;
    internal int FanCleanDurationMs = 30000;
  }

  internal sealed class DeviceInfoSnapshot {
    internal string Model = "—";
    internal string CpuModel = "—";
    internal string GpuModel = "—";
    internal string BiosVersion = "—";
    internal string AdapterPower = "—";
    internal string CpuTjMax = "—";
    internal string GpuTjMax = "—";
    internal string PawnIoState = "—";
  }

  internal sealed class ControlSnapshot {
    // Presets
    internal string CurrentPreset;
    internal string CurrentPresetName;
    internal bool IsCustomPreset;
    internal int PresetSwitchVersion;
    internal Dictionary<string, string> PresetNames = new Dictionary<string, string>();
    internal Dictionary<string, string> PresetSubtitles = new Dictionary<string, string>();

    // Fan
    internal FanControlMode FanMode;
    internal int ManualRpm;
    internal string FanTable = "cool"; // silent | cool | custom
    internal string ActiveCurveName;
    internal string PersistedCurveId;
    internal string PersistedCurveName;
    internal string CurveError;
    internal string FanResponse = "high"; // realtime | high | medium | low
    internal bool AutoFanProtect = true;
    internal bool FanCleaning;
    internal FanCurvePoint[] ActiveCpuCurve = new FanCurvePoint[0];
    internal FanCurvePoint[] ActiveGpuCurve = new FanCurvePoint[0];
    internal double? ControlCpuTemp;
    internal double? ControlGpuTemp;

    // Performance
    internal int? CpuPowerWatts;
    internal int? TppWatts;
    internal int MaxFrameRate = -1; // -1=NotSet, 0=Unlimited, >0=FPS limit
    internal string MaxFrameRateError;
    internal bool TgpOn = true;
    internal bool PpabOn = true;
    internal string DState = "normal"; // normal | low
    internal int GfxModeCode = -1;
    internal string GfxModeLabel = "—";
    internal int PendingGfxModeCode = -1;
    internal string PendingGfxModeLabel;
    internal bool CanHotSwitch;
    internal string PerfLockedReason;

    // Keys (OMEN Key + Global Hotkeys summary)
    internal string OmenKeyAction = OmenKeyActions.Default;
    internal string[] OmenKeyCandidates = new string[0];
    internal PresetOption[] OmenKeyAvailablePresets = new PresetOption[0];
    internal string OmenKeyAppName = "";
    internal bool OmenKeyHasApp;
    internal string OmenKeyShortcutText = "";
    internal bool OmenKeyHasShortcut;
    internal bool HotkeysEnabled;
    internal bool HotkeysActive;
    internal string HotkeysError;
    internal int HotkeysConfiguredCount;
    internal HotkeySummaryItem[] HotkeySummary = new HotkeySummaryItem[0];

    // Overlay
    internal bool OverlayVisible = true;
    internal int OverlaySize = 40;
    internal string OverlayLoc = "right";
    internal string OverlayScreen = "";
    internal string OverlayStyleKey = "none";
    internal string OverlayStyleName = "默认";
    internal OverlayLayout Layout;
    internal ScreenOption[] Screens = new ScreenOption[0];

    // Monitoring
    internal bool MonitorCpu = true;
    internal bool MonitorGpu = true;
    internal bool MonitorFan;
    internal bool ShowCpuTemp = true;
    internal bool ShowCpuPower = true;
    internal bool ShowCpuFreq;
    internal bool ShowGpuTemp = true;
    internal bool ShowGpuPower = true;
    internal bool ShowGpuFreq;
    internal bool RefreshHigh;
    internal bool TempRaw;
    internal bool PublishingPaused;

    // System & Prefs
    internal bool AutoStart;
    internal bool TrayScrollSwitch = true;
    internal bool PowerAutoSwitch;
    internal string PowerAcPreset = "PresetCustom3";
    internal string PowerBatteryPreset = "PresetCustom4";
    internal int PowerSwitchDelaySec = 3;
    internal bool IsPowerOnline = true;
    internal string CustomIcon = "original"; // original | custom | dynamic
    internal bool Notices = true;

    // Telemetry
    internal MonitorSample Reading;

    internal string FanModeLabel() {
      if (FanCleaning) return "反转除尘中";
      switch (FanMode) {
        case FanControlMode.Max: return "狂暴全速";
        case FanControlMode.Manual: return ManualRpm > 0 ? $"手动 {ManualRpm} RPM" : "手动目标 0 RPM";
        default: return "自动风扇";
      }
    }

    internal string CurveDisplayName() {
      if (!string.IsNullOrEmpty(ActiveCurveName)) return ActiveCurveName;
      if (FanTable == "silent") return "静音曲线";
      if (FanTable == "custom") return "自定义曲线";
      return "降温曲线";
    }

    internal string BuildSummary(ControlCapabilities caps) {
      var parts = new List<string>(6);
      parts.Add("当前：" + (string.IsNullOrEmpty(CurrentPresetName) ? "—" : CurrentPresetName));
      parts.Add(FanCleaning ? "反转除尘中" : (FanMode == FanControlMode.Auto ? "自动 · " + CurveDisplayName() : FanModeLabel()));
      bool hasPendingGfx = PendingGfxModeCode >= 0 && PendingGfxModeCode != GfxModeCode;
      if (hasPendingGfx) parts.Add("显卡模式待重启");
      if (caps != null && caps.HasCpuPower)
        parts.Add(CpuPowerWatts.HasValue ? $"CPU 限制 {CpuPowerWatts.Value} W" : "CPU 未限");
      string gpuPart = DState == "low" ? "GPU 节能策略"
        : (TgpOn && PpabOn ? "GPU 性能策略" : TgpOn ? "GPU TGP" : "GPU 基础策略");
      parts.Add(gpuPart);
      if (!hasPendingGfx) {
        if (MaxFrameRate > 0) parts.Add($"限帧 {MaxFrameRate} FPS");
        else if (caps != null && caps.HasTpp && TppWatts.HasValue) parts.Add($"TPP {TppWatts.Value} W");
        else if (caps != null && caps.GfxModes != null && caps.GfxModes.Length > 0 && !string.IsNullOrEmpty(GfxModeLabel) && GfxModeLabel != "—")
          parts.Add(GfxModeLabel);
      }
      return string.Join("  ·  ", parts);
    }

    internal List<(string Key, string Val, bool IsWarn)> BuildSummaryPairs(ControlCapabilities caps) {
      var pairs = new List<(string Key, string Val, bool IsWarn)>(6);
      if (FanCleaning)
        pairs.Add(("风扇", "反转除尘中", true));
      else if (FanMode == FanControlMode.Auto)
        pairs.Add(("曲线", CurveDisplayName(), false));
      else
        pairs.Add(("风扇", FanModeLabel(), FanMode == FanControlMode.Max));

      if (caps != null && caps.HasCpuPower)
        pairs.Add(("CPU", CpuPowerWatts.HasValue ? $"{CpuPowerWatts.Value} W" : "不限", false));

      if (caps != null && caps.HasTpp && TppWatts.HasValue)
        pairs.Add(("TPP", $"{TppWatts.Value} W", false));

      if (caps != null && caps.HasNvidiaGpu) {
        string gpuTag = DState == "low" ? "节能"
          : (TgpOn && PpabOn ? "满血" : TgpOn ? "TGP" : "基础");
        pairs.Add(("GPU", gpuTag, false));
      }

      bool hasPendingGfx = PendingGfxModeCode >= 0 && PendingGfxModeCode != GfxModeCode;
      if (hasPendingGfx)
        pairs.Add(("显卡", "待重启", true));
      else if (MaxFrameRate > 0)
        pairs.Add(("限帧", $"{MaxFrameRate} FPS", false));

      return pairs;
    }

    internal string BuildFullSummaryTooltip(ControlCapabilities caps) {
      var lines = new List<string>();
      lines.Add("当前预设：" + (string.IsNullOrEmpty(CurrentPresetName) ? "—" : CurrentPresetName));
      lines.Add("风扇模式：" + (FanCleaning ? "反转除尘中" : (FanMode == FanControlMode.Auto ? "自动 · " + CurveDisplayName() : FanModeLabel())));
      if (caps != null && caps.HasCpuPower)
        lines.Add("CPU 功耗限制：" + (CpuPowerWatts.HasValue ? CpuPowerWatts.Value + " W" : "不设置"));
      if (caps != null && caps.HasTpp)
        lines.Add("TPP 联合功耗：" + (TppWatts.HasValue ? TppWatts.Value + " W" : "不设置"));
      if (caps != null && caps.HasNvidiaGpu) {
        string fpsText = MaxFrameRate > 0 ? MaxFrameRate + " FPS" : MaxFrameRate == 0 ? "不限制 (0)" : "不设置";
        lines.Add("GPU 帧率限制：" + fpsText);
        string gpuPart = DState == "low" ? "节能策略 (DState 低功耗)" : (TgpOn && PpabOn ? "性能策略 (TGP + PPAB)" : TgpOn ? "TGP 开启" : "基础策略");
        lines.Add("GPU 功耗策略：" + gpuPart);
      }
      if (caps != null && caps.GfxModes != null && caps.GfxModes.Length > 0 && !string.IsNullOrEmpty(GfxModeLabel) && GfxModeLabel != "—") {
        string gfxLine = "BIOS 显卡模式：" + GfxModeLabel;
        if (PendingGfxModeCode >= 0 && PendingGfxModeCode != GfxModeCode && !string.IsNullOrEmpty(PendingGfxModeLabel))
          gfxLine += $"（重启后生效：{PendingGfxModeLabel}）";
        lines.Add(gfxLine);
      }
      return string.Join("\n", lines);
    }
  }

  internal sealed class CommandResult {
    internal readonly bool Ok;
    internal readonly string Message;
    internal readonly bool NeedReboot;
    internal CommandResult(bool ok, string message = null, bool needReboot = false) {
      Ok = ok; Message = message; NeedReboot = needReboot;
    }
    internal static CommandResult Success(string message = null, bool needReboot = false)
      => new CommandResult(true, message, needReboot);
    internal static CommandResult Fail(string message)
      => new CommandResult(false, message);
  }

  internal interface IControlDiagnostics {
    Task<DeviceInfoSnapshot> GetDeviceInfoAsync(bool forceRefresh, CancellationToken ct);
    Task<SensorSnapshot> ReadSensorsAsync(CancellationToken ct);
    Task<GpuAppsSnapshot> ReadGpuAppsAsync(CancellationToken ct);
    Task<DisplayRouteSnapshot> ReadDisplayRouteAsync(CancellationToken ct);
  }

  internal interface IControlActions {
    ControlCapabilities Capabilities { get; }
    ControlSnapshot GetSnapshot();
    DeviceInfoSnapshot GetDeviceInfo(bool forceRefresh);
    event EventHandler StateChanged;

    // Presets
    CommandResult SwitchPreset(string presetKey);
    CommandResult RenamePreset(string slotKey, string newName);

    // Fan
    CommandResult SetFanAuto();
    CommandResult SetFanMax();
    CommandResult SetFanManualRpm(int rpm);
    CommandResult SetFanTable(string table, string expectedPreset = null, int? expectedPresetVersion = null, string expectedCurveId = null); // silent | cool | custom
    CommandResult SetFanResponse(string sensitivity); // realtime | high | medium | low
    CommandResult SetAutoFanProtect(bool enabled);
    CommandResult StartFanClean(IWin32Window owner);

    // Performance & Graphics
    CommandResult SetCpuPower(int? watts);
    CommandResult SetTppPower(int? watts);
    CommandResult SetMaxFrameRate(int fps); // -1=NotSet, 0=Unlimited, >0=FPS
    CommandResult SetGpuPower(bool tgp, bool ppab, string dState);
    CommandResult SetGfxMode(int modeCode);
    CommandResult TriggerHotSwitch();

    // OMEN Key
    CommandResult SetOmenKeyAction(string action);
    CommandResult SetOmenKeyCandidate(string presetKey, bool enabled);
    void SelectOmenApp(bool uwp);
    CommandResult ClearOmenApp();
    void SelectOmenShortcut();
    CommandResult ClearOmenShortcut();
    CommandResult SetHotkeysEnabled(bool enabled);

    // Overlay
    CommandResult SetOverlayVisible(bool visible);
    CommandResult SetOverlaySize(int size);
    CommandResult SetOverlayScreen(string deviceName);
    CommandResult SetOverlayCorner(string corner); // left | right | bottomLeft | bottomRight
    CommandResult ResetOverlayPosition();

    // Monitoring
    CommandResult SetMonitorCpu(bool on);
    CommandResult SetMonitorGpu(bool on);
    CommandResult SetMonitorFan(bool on);
    CommandResult SetMonitorMetric(string metricKey, bool on);
    CommandResult SetRefreshHigh(bool high);
    CommandResult SetTempRaw(bool raw);
    CommandResult SetPublishingPaused(bool paused);

    // System
    CommandResult SetAutoStart(bool on);
    CommandResult SetTrayScrollSwitch(bool on);
    CommandResult SetPowerAutoSwitch(bool enabled, string acPreset, string batteryPreset, int delaySec);
    CommandResult SetCustomIcon(string mode); // original | custom | dynamic
    void OpenHelp();
  }
}
