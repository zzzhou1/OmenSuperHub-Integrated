using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Hp.Bridge.Client.SDKs.PerformanceControl.DataStructure;
using HP.Omen.Core.Common.NVidiaApi;
using HP.Omen.Core.Model.Device.Models;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
using static OmenSuperHub.GpuAppManager;
using static OmenSuperHub.OmenHardware;

namespace OmenSuperHub {
  static partial class Program {
    private static List<int> frameRateMap = new List<int>();

    internal static int[] BuildUniqueFrameRateMap() => ControlCapabilities.BuildUniqueFrameRateMap();

    private static void InitFrameRateMap() {
      frameRateMap.Clear();
      frameRateMap.AddRange(BuildUniqueFrameRateMap());
    }

    private static void EnsureFrameRateMap() {
      if (frameRateMap.Count == 0) InitFrameRateMap();
    }

    private static int IndexToFrameRate(int index) {
      EnsureFrameRateMap();
      if (index < 0) return 0;
      if (index >= frameRateMap.Count) return frameRateMap[frameRateMap.Count - 1];
      return frameRateMap[index];
    }

    private static int FrameRateToIndex(int value) {
      EnsureFrameRateMap();
      int bestIndex = 0;
      int bestDiff = int.MaxValue;

      for (int i = 0; i < frameRateMap.Count; i++) {
        int diff = Math.Abs(frameRateMap[i] - value);
        if (diff < bestDiff) {
          bestDiff = diff;
          bestIndex = i;
        }
      }

      return bestIndex;
    }

    /// <summary>
    /// 获取当前系统 UI 语言对应的语言代码（zh-CN / zh-TW / en）
    /// 若无法匹配，返回 "en"
    /// </summary>
    private static string GetSystemLanguage() {
      string cultureName = CultureInfo.CurrentUICulture.Name;

      // 简体中文：zh-CN, zh-Hans, zh-SG 等
      if (cultureName.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
          cultureName.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ||
          cultureName.Equals("zh-SG", StringComparison.OrdinalIgnoreCase)) {
        return "zh-CN";
      }
      // 繁体中文：zh-TW, zh-HK, zh-MO, zh-Hant 等
      if (cultureName.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
          cultureName.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
          cultureName.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
          cultureName.Equals("zh-MO", StringComparison.OrdinalIgnoreCase)) {
        return "zh-TW";
      }
      // 英语：en, en-US, en-GB 等
      if (cultureName.StartsWith("en", StringComparison.OrdinalIgnoreCase)) {
        return "en";
      }
      // 其他语言默认英语
      return "en";
    }

    /// <summary>
    /// 从注册表加载设备信息缓存（deviceDisplayName / cycleNumber / deviceType / supportDojo）及 alreadyRead。
    /// 若注册表中无对应设备信息项，则从 DeviceModel 获取后写入注册表供后续启动使用。
    /// </summary>
    static void LoadDeviceInfoFromRegistry() {
      // ── 设备信息（缓存命中则直接用，否则从 DeviceModel 获取）────────────────
      bool needFetch = false;
      // ── alreadyRead（无论设备信息是否缓存都要读）────────────────────────────
      try {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")) {
          if (key != null) {
            alreadyRead = (int)key.GetValue("AlreadyRead", 0);
            string cachedName = key.GetValue("DeviceDisplayName") as string;
            object cachedCycle = key.GetValue("CycleNumber");
            string cachedType = key.GetValue("DeviceType") as string;
            object cachedDojo = key.GetValue("SupportDojo");
            string cachedSSID = key.GetValue("SystemSSID") as string;
            string cachedSku = key.GetValue("Sku") as string;

            if (!string.IsNullOrEmpty(cachedName)
              && cachedCycle != null
              && !string.IsNullOrEmpty(cachedType)
              && cachedDojo != null
              && !string.IsNullOrEmpty(cachedSSID)
              && !string.IsNullOrEmpty(cachedSku)) {
              deviceDisplayName = cachedName;
              cycleNumber = (int)cachedCycle;
              supportDojo = ((int)cachedDojo) != 0;
              systemSSID = cachedSSID;
              sku = cachedSku;
              if (Enum.TryParse<DeviceEnums.DeviceType>(cachedType, out var parsedType))
                deviceType = parsedType;
              else {
                needFetch = true;
                Logger.Error($"LoadDeviceInfoFromRegistry: 无法解析 DeviceType={cachedType}，将重新从 DeviceModel 获取");
              }
            } else {
              needFetch = true;
            }
          } else {
            needFetch = true; // 全新安装，注册表键不存在
          }
        }
      } catch (Exception ex) {
        needFetch = true;
        Logger.Error($"LoadDeviceInfoFromRegistry: 读取设备信息失败: {ex.Message}");
      }

      if (needFetch)
        FetchAndCacheDeviceInfo();
      else
        System.Threading.Tasks.Task.Delay(2000).ContinueWith(_ => FetchAndCacheDeviceInfo());
    }

    /// <summary>
    /// 从 DeviceModel 获取设备信息并写入注册表缓存。
    /// </summary>
    static void FetchAndCacheDeviceInfo() {
      try {
        deviceDisplayName = DeviceModel.OmenPlatform.DisplayName;
        cycleNumber = DeviceModel.GetCycleNumber(DeviceModel.OmenPlatform.ProductNum.FirstOrDefault((SSIDInfo x) => x.SSID.Equals(DeviceModel.ThisSystemID)).Cycle);
        deviceType = DeviceModel.OmenPlatform.Name;
        supportDojo = DeviceModel.OmenPlatform.Feature.Contains("DojoLighting");
        systemSSID = DeviceModel.ThisSystemID;
        sku = PerformanceControlHelper.GetPlatformSku(isInit: true);
        SaveDeviceInfoToRegistry();
      } catch (Exception ex) {
        Logger.Error($"FetchAndCacheDeviceInfo 失败: {ex.Message}");
      }
    }

    /// <summary>
    /// 将设备信息写入注册表缓存。
    /// </summary>
    static void SaveDeviceInfoToRegistry() {
      try {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub", writable: true)) {
          if (key == null) {
            Logger.Info($"全新安装，暂不保存键值。");
            return;
          }
          key.SetValue("DeviceDisplayName", deviceDisplayName, RegistryValueKind.String);
          key.SetValue("CycleNumber", cycleNumber, RegistryValueKind.DWord);
          key.SetValue("DeviceType", deviceType.ToString(), RegistryValueKind.String);
          key.SetValue("SupportDojo", supportDojo ? 1 : 0, RegistryValueKind.DWord);
          key.SetValue("SystemSSID", systemSSID, RegistryValueKind.String);
          key.SetValue("Sku", sku, RegistryValueKind.String);
        }
      } catch (Exception ex) {
        Logger.Error($"SaveDeviceInfoToRegistry 失败: {ex.Message}");
      }
    }

    static void LoadLanguageSetting() {
      try {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")) {
          if (key != null) {
            // 注册表中有保存的语言 → 使用保存的值
            string savedLang = (string)key.GetValue("AppLanguage", null);
            if (!string.IsNullOrEmpty(savedLang)) {
              appLanguage = savedLang;
            } else {
              // 首次运行，无注册表值 → 使用系统语言
              appLanguage = GetSystemLanguage();
              // 可选：立即将系统语言写入注册表，避免下次启动再检测
              SaveConfig("AppLanguage");
            }
          } else {
            // 注册表键不存在（全新安装）→ 使用系统语言
            appLanguage = GetSystemLanguage();
          }
        }
      } catch { }
      ApplyLanguage(appLanguage);
    }

    static void ApplyLanguage(string lang) {
      switch (lang) {
        case "zh-TW": Strings.Current = AppLanguage.TraditionalChinese; break;
        case "en": Strings.Current = AppLanguage.English; break;
        default: Strings.Current = AppLanguage.SimplifiedChinese; break;
      }
    }

    static void ApplyCommonTaskSettings(TaskDefinition td) {
      td.Principal.RunLevel = TaskRunLevel.Highest;
      td.Settings.DisallowStartIfOnBatteries = false;
      td.Settings.StopIfGoingOnBatteries = false;
      td.Settings.ExecutionTimeLimit = TimeSpan.Zero;
      td.Settings.AllowHardTerminate = false;
    }

    // 任务计划程序
    static void AutoStartEnable() {
      string currentPath = AppDomain.CurrentDomain.BaseDirectory;
      string exePath = Path.Combine(currentPath, "OmenSuperHub.exe");
      string workDir = currentPath.TrimEnd('\\');

      using (TaskService ts = new TaskService()) {
        TaskDefinition tdBoot = ts.NewTask();
        tdBoot.RegistrationInfo.Description = "Start OmenSuperHub at system boot";
        ApplyCommonTaskSettings(tdBoot);
        tdBoot.Principal.UserId = "SYSTEM";
        tdBoot.Principal.LogonType = TaskLogonType.ServiceAccount;
        tdBoot.Actions.Add(new ExecAction(exePath, null, workDir));
        tdBoot.Triggers.Add(new BootTrigger());
        ts.RootFolder.RegisterTaskDefinition(@"OmenSuperHub", tdBoot);

        TaskDefinition tdLogon = ts.NewTask();
        tdLogon.RegistrationInfo.Description = "Restart OmenSuperHub at user logon";
        ApplyCommonTaskSettings(tdLogon);
        tdLogon.Actions.Add(new ExecAction(exePath, "--relaunch", workDir));
        LogonTrigger logonTrigger = new LogonTrigger();
        try {
          string currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
          if (!string.IsNullOrWhiteSpace(currentUser)) logonTrigger.UserId = currentUser;
        } catch { }
        tdLogon.Triggers.Add(logonTrigger);
        tdLogon.Settings.Hidden = true;
        ts.RootFolder.RegisterTaskDefinition(@"OmenSuperHub_Logon", tdLogon);
      }

      CleanUpAndRemoveTasks();
    }

    static void AutoStartDisable() {
      using (TaskService ts = new TaskService()) {
        foreach (string taskName in new[] { "OmenSuperHub", "OmenSuperHub_Logon" }) {
          if (ts.FindTask(taskName) != null) ts.RootFolder.DeleteTask(taskName);
        }
      }
    }

    // 清理旧版自启
    public static void CleanUpAndRemoveTasks() {
      string targetFolder = @"C:\Program Files\OmenSuperHub";
      if (Directory.Exists(targetFolder)) ExecuteCommand($"rd /s /q \"{targetFolder}\"");
      foreach (string f in new[] { @"C:\Windows\SysWOW64\silent.txt", @"C:\Windows\SysWOW64\cool.txt" }) {
        if (File.Exists(f)) ExecuteCommand($"del /f /q \"{f}\"");
      }
      if (ExecuteCommand("schtasks /query /tn \"Omen Boot\"").ExitCode == 0)
        ExecuteCommand("schtasks /delete /tn \"Omen Boot\" /f");
      ExecuteCommand(@"reg delete ""HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"" /v ""OmenSuperHub"" /f");
    }

    static bool TryParseSuffixedInt(string raw, string suffix, int min, int max, out int value) {
      value = 0;
      if (string.IsNullOrEmpty(raw) || !raw.Contains(suffix)) return false;
      return int.TryParse(raw.Replace(suffix, "").Trim(), out value) && value >= min && value <= max;
    }

    static void RestoreCPUPower() {
      if (isCPUPowerControlSupported && TryParseSuffixedInt(cpuPower, " W", 10, 254, out int value))
        SetCpuPowerLimit((byte)value);
    }

    static void RestorePowerConfig() {
      SetUnleashMode();
      int cpuVer = Volatile.Read(ref cpuWriteVersion);
      int gpuVer = Volatile.Read(ref gpuWriteVersion);
      int tppVer = Volatile.Read(ref tppWriteVersion);
      int capturedEpoch = Volatile.Read(ref powerEpoch);
      string cpuSnapshot = cpuPower;
      string tppSnapshot = tppPower;
      bool tgpSnapshot = tgpPower == "on";
      bool ppabSnapshot = ppabPower == "on";
      int dStateSnapshot = dState == "normal" ? 1 : 2;
      System.Threading.Tasks.Task.Delay(1000).ContinueWith(_ => {
        lock (tppWriteLock) {
          if (monitorClosing || monitorSleeping || !powerOnline || capturedEpoch != Volatile.Read(ref powerEpoch)) return;
          if (cpuVer == Volatile.Read(ref cpuWriteVersion) && isCPUPowerControlSupported && TryParseSuffixedInt(cpuSnapshot, " W", 10, 254, out int cpuW))
            SetCpuPowerLimit((byte)cpuW);
          if (monitorClosing || monitorSleeping || !powerOnline || capturedEpoch != Volatile.Read(ref powerEpoch)) return;
          if (gpuVer == Volatile.Read(ref gpuWriteVersion))
            SetGpuPowerState(tgpSnapshot, ppabSnapshot, dStateSnapshot);
          if (monitorClosing || monitorSleeping || !powerOnline || capturedEpoch != Volatile.Read(ref powerEpoch)) return;
          if (tppVer == Volatile.Read(ref tppWriteVersion)) {
            if (tppSnapshot == "max") SetConcurrentTdp(254);
            else if (TryParseSuffixedInt(tppSnapshot, " W", 20, 254, out int value))
              SetConcurrentTdp((byte)value);
          }
        }
      });
    }

    static void RestoreFanControl() {
      if (fanControl == "auto") {
        lock (fanCommandLock) {
          ClearCommandedFanLevel();
          SetMaxFanSpeedOff();
          fanControlTimer.Change(0, 1000);
        }
        UpdateCheckedState("fanControlGroup", Strings.FanAuto);
      } else if (fanControl.Contains("max")) {
        lock (fanCommandLock) {
          ClearCommandedFanLevel();
          SetMaxFanSpeedOn();
          fanControlTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
        UpdateCheckedState("fanControlGroup", Strings.FanMax);
      } else if (TryParseSuffixedInt(fanControl, " RPM", 0, 12000, out int rpmValue)) {
        int lvl = rpmValue / 100;
        lock (fanCommandLock) {
          SetMaxFanSpeedOff();
          fanControlTimer.Change(Timeout.Infinite, Timeout.Infinite);
          if (TrySetFanLevel(lvl, lvl, Is3FanNb))
            RecordCommandedFanLevel(lvl, lvl);
          else
            ClearCommandedFanLevel();
        }
        SyncTraySlider(fanTrackBar, fanValueLabel, lvl, v => $"{v * 100} RPM");
        UpdateCheckedState("fanControlGroup", Strings.SetFanSpeedSlider);
      }
    }

    static void InitMaxTemp() {
      maxCPUTemp = null;
      if (platformSettings != null) {
        int throttle = platformSettings.temperatureThrottlingPerformance;
        if (throttle > 0) {
          maxCPUTemp = throttle;
        }
        if (hasNVIDIAGpu) {
          System.Threading.Tasks.Task.Run(() => {
            throttle = GetGpuTemperatureTarget();
            if (throttle > 50) {
              maxGPUTemp = throttle;
            }
          });
        }
      }
    }

    // 从 platformSettings 提取平台最大转速，独立于风扇配置加载，启动时调用一次
    static void InitPlatformMaxFanSpeed() {
      if (platformSettings == null) return;
      int? maxFanSpeed = null;
      var candidates = new[] {
        platformSettings.SwFanControlCustomDefault,
        platformSettings.SwFanControlCustomPerformance,
        platformSettings.SwFanControlCustomUnleashed
      };
      foreach (var fanCustom in candidates) {
        if (fanCustom?.FanTable == null) continue;
        var cpuSpeeds = fanCustom.FanTable.Fan_Table_CPU_Fan_Speed_List;
        var gpuSpeeds = fanCustom.FanTable.Fan_Table_GPU_Fan_Speed_List;
        if (cpuSpeeds != null)
          foreach (var v in cpuSpeeds)
            if (!maxFanSpeed.HasValue || v > maxFanSpeed.Value) maxFanSpeed = v;
        if (gpuSpeeds != null)
          foreach (var v in gpuSpeeds)
            if (!maxFanSpeed.HasValue || v > maxFanSpeed.Value) maxFanSpeed = v;
      }
      if (maxFanSpeed.HasValue)
        platformMaxFanSpeed = maxFanSpeed.Value * 100;
    }

    static FanCurveProfile CreateDefaultFanCurveProfile(bool isSilent) {
      int? tempDelta = null;
      int maxGPUT = 87;
      if (maxGPUTemp.HasValue) {
        maxGPUT = maxGPUTemp.Value;
      }
      if (maxCPUTemp.HasValue) {
        tempDelta = maxCPUTemp.Value - maxGPUT;
      }

      if (platformMaxFanSpeed.HasValue && maxCPUTemp.HasValue && tempDelta.HasValue) {
        int maxRpm = platformMaxFanSpeed.Value;
        int maxCpu = maxCPUTemp.Value;
        int delta = tempDelta.Value;

        List<int> cpuTempList, cpuSpeedList, gpuTempList, gpuSpeedList;

        if (isSilent) {
          // silent: cpu30/gpu20 → 0RPM, 60℃ → maxRpm/3, 87℃ → maxRpm*2/3, maxTemp → maxRpm
          cpuTempList = new List<int> { 30, 60, 87, maxCpu };
          cpuSpeedList = new List<int> { 0, maxRpm / 3, maxRpm * 2 / 3, maxRpm - maxRpm / 10 };
          gpuTempList = new List<int> { 30 - delta, 60 - delta, 87 - delta, maxGPUT };
          gpuSpeedList = new List<int> { 0, maxRpm / 3, maxRpm * 2 / 3, maxRpm - maxRpm / 10 };
        } else {
          // cool: cpu45/gpu35 → maxRpm/4, (maxTemp-5)℃ → maxRpm
          cpuTempList = new List<int> { 45, maxCpu - 5, maxCpu };
          cpuSpeedList = new List<int> { maxRpm / 4, maxRpm, maxRpm + maxRpm / 10 };
          gpuTempList = new List<int> { 45 - delta, maxGPUT - 5, maxGPUT };
          gpuSpeedList = new List<int> { maxRpm / 4, maxRpm, maxRpm + maxRpm / 10 };
        }

        return new FanCurveProfile(
            NormalizeDefaultFanCurve(cpuTempList, cpuSpeedList, maxCpu),
            NormalizeDefaultFanCurve(gpuTempList, gpuSpeedList, maxGPUT));
      }

      int fallbackCpuMaximum = maxCPUTemp ?? 100;
      int fallbackGpuMaximum = maxGPUTemp ?? 90;
      return new FanCurveProfile(
          NormalizeDefaultFanCurve(
              new List<int> { 50, 60, 85, 100 },
              new List<int> { 1600, 2000, 4000, 5600 },
              fallbackCpuMaximum),
          NormalizeDefaultFanCurve(
              new List<int> { 40, 50, 75, 90 },
              new List<int> { 1600, 2000, 4000, 5600 },
              fallbackGpuMaximum));
    }

    static IEnumerable<FanCurvePoint> NormalizeDefaultFanCurve(
        IList<int> temperatures,
        IList<int> fanSpeeds,
        int temperatureMaximum) {
      var points = temperatures
          .Select((temperature, index) => new FanCurvePoint(
              Math.Max(0, Math.Min(temperatureMaximum, temperature)),
              Math.Max(0, fanSpeeds[index])))
          .GroupBy(point => point.Temperature)
          .Select(group => group.Last())
          .OrderBy(point => point.Temperature)
          .ToList();

      if (points.Count < 2) {
        int finalFanSpeed = fanSpeeds.Count > 0 ? Math.Max(0, fanSpeeds[fanSpeeds.Count - 1]) : 5600;
        points.Clear();
        points.Add(new FanCurvePoint(0, 0));
        points.Add(new FanCurvePoint(Math.Max(1, temperatureMaximum), finalFanSpeed));
      }
      return points;
    }

    static void LoadDefaultFanConfig(string filePath, bool saveToDisk = true) {
      // 只有包含 "silent" 的路径才使用静音模板，否则使用冷静模板（cool / custom 等）
      bool useSilentDefaults = filePath.IndexOf("silent", StringComparison.OrdinalIgnoreCase) >= 0;
      FanCurveProfile profile = CreateDefaultFanCurveProfile(useSilentDefaults);
      if (saveToDisk) {
        try { profile.Save(filePath); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
          Logger.Error($"Failed to write default curve {filePath}: {ex.Message}");
        }
      }
      LoadFanConfigFromProfile(profile);
    }

    static string FormatProfileLines(FanCurveProfile profile) {
      return string.Join(Environment.NewLine, new[] {
        "Fan_Table_CPU_Temperature_List=" + string.Join(",", profile.CpuPoints.Select(p => p.Temperature)),
        "Fan_Table_CPU_Fan_Speed_List=" + string.Join(",", profile.CpuPoints.Select(p => p.FanSpeed)),
        "Fan_Table_GPU_Temperature_List=" + string.Join(",", profile.GpuPoints.Select(p => p.Temperature)),
        "Fan_Table_GPU_Fan_Speed_List=" + string.Join(",", profile.GpuPoints.Select(p => p.FanSpeed))
      }) + Environment.NewLine;
    }

    static bool TryAtomicMigrateLegacyCurve(string absoluteFilePath, FanCurveProfile profile) {
      try {
        MonitorStorage.WriteTextAtomic(absoluteFilePath, FormatProfileLines(profile));
        return true;
      } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
        Logger.Error($"Legacy curve atomic migration skipped ({absoluteFilePath}): {ex.Message}");
        return false;
      }
    }

    static volatile string originalCurveWarning;

    static bool TryParseOriginalCurveLines(
        string[] allLines,
        out FanCurveProfile profile,
        out bool isNewFormat, out string error) {
      profile = null;
      isNewFormat = false;
      error = null;
      if (allLines == null || allLines.Length == 0) {
        error = "曲线文件为空。";
        return false;
      }
      try {
        var candidate = FanCurveProfile.ParseLines(allLines, out isNewFormat);
        FanCurveProfile.ValidateSafeCurve(candidate);
        profile = candidate;
        return true;
      } catch (Exception ex) when (
          ex is InvalidDataException || ex is FormatException || ex is OverflowException || ex is ArgumentException) {
        error = ex.Message;
        return false;
      }
    }

    // Pure read-only validation for existing files (never mutates existing disk files; only initializes missing files).
    static bool TryReadValidatedOriginalCurve(string fileName, out FanCurveProfile profile, out bool needsLegacyMigration, out string error) {
      profile = null;
      needsLegacyMigration = false;
      error = null;
      string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
      string absoluteFilePath = Path.Combine(baseDirectory, fileName);
      bool isCustom = string.Equals(fileName, "custom.txt", StringComparison.OrdinalIgnoreCase);
      bool isSilent = fileName.IndexOf("silent", StringComparison.OrdinalIgnoreCase) >= 0;

      try {
        if (!File.Exists(absoluteFilePath)) {
          if (isCustom) {
            string coolFilePath = Path.Combine(baseDirectory, "cool.txt");
            if (!File.Exists(coolFilePath)) {
              var def = CreateDefaultFanCurveProfile(false);
              string formatted = FormatProfileLines(def);
              MonitorStorage.WriteTextAtomic(coolFilePath, formatted);
              MonitorStorage.WriteTextAtomic(absoluteFilePath, formatted);
              profile = def;
              return true;
            }
            string[] coolLines = File.ReadAllLines(coolFilePath);
            if (coolLines.Length == 0) {
              error = $"无法从 cool.txt 初始化 {fileName}：cool.txt 内容为空。";
              return false;
            }
            if (!TryParseOriginalCurveLines(coolLines, out FanCurveProfile coolProfile, out bool coolIsNew, out string coolErr)) {
              error = $"无法从 cool.txt 初始化 {fileName}：{coolErr}";
              return false;
            }
            File.Copy(coolFilePath, absoluteFilePath);
            needsLegacyMigration = !coolIsNew;
            profile = coolProfile;
            return true;
          } else {
            var def = CreateDefaultFanCurveProfile(isSilent);
            MonitorStorage.WriteTextAtomic(absoluteFilePath, FormatProfileLines(def));
            profile = def;
            return true;
          }
        }

        string[] allLines = File.ReadAllLines(absoluteFilePath);
        if (allLines.Length == 0) {
          error = $"曲线文件 {fileName} 内容为空，已保留原文件未切换。";
          return false;
        }

        if (!TryParseOriginalCurveLines(allLines, out FanCurveProfile candidate, out bool isNewFormat, out string parseErr)) {
          error = $"曲线文件 {fileName}：{parseErr}";
          return false;
        }

        needsLegacyMigration = !isNewFormat;
        profile = candidate;
        return true;
      } catch (Exception ex) when (
          ex is IOException || ex is UnauthorizedAccessException ||
          ex is InvalidDataException || ex is FormatException || ex is OverflowException) {
        error = $"无法读取曲线文件 {fileName}：{ex.Message}";
        return false;
      }
    }

    static void LoadFanConfig(string filePath) {
      string absoluteFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, filePath);
      string shortName = Path.GetFileName(filePath);
      if (!File.Exists(absoluteFilePath)) {
        originalCurveWarning = null;
        LoadDefaultFanConfig(absoluteFilePath, saveToDisk: true);
        return;
      }

      string[] allLines;
      try {
        allLines = File.ReadAllLines(absoluteFilePath);
      } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
        Logger.Error($"{absoluteFilePath} read error ({ex.Message}), using in-memory safe default without overwriting.");
        originalCurveWarning = $"{shortName} 读取失败，已回退内置安全默认曲线（{ex.Message}）";
        LoadDefaultFanConfig(absoluteFilePath, saveToDisk: false);
        return;
      }
      if (allLines.Length == 0) {
        Logger.Error($"{absoluteFilePath} is empty (0 bytes), using in-memory safe default without overwriting.");
        originalCurveWarning = $"{shortName} 内容为空，已回退内置安全默认曲线，请修复后重试。";
        LoadDefaultFanConfig(absoluteFilePath, saveToDisk: false);
        return;
      }

      if (!TryParseOriginalCurveLines(allLines, out FanCurveProfile profile, out bool isNewFormat, out string parseErr)) {
        Logger.Error($"{absoluteFilePath} {parseErr} Using in-memory safe default without overwriting.");
        originalCurveWarning = $"{shortName} 未通过安全校验（{parseErr}），已回退内置安全默认曲线，请调高转速或修复后保存。";
        LoadDefaultFanConfig(absoluteFilePath, saveToDisk: false);
        return;
      }

      originalCurveWarning = null;
      LoadFanConfigFromProfile(profile);
      if (!isNewFormat) TryAtomicMigrateLegacyCurve(absoluteFilePath, profile);
    }

    static float[] cpuCurveTemps = Array.Empty<float>(), gpuCurveTemps = Array.Empty<float>();
    static int[] cpuCurveRpms = Array.Empty<int>(), gpuCurveRpms = Array.Empty<int>();

    static void SyncCurveArrays(SortedDictionary<float, int> map, out float[] temps, out int[] rpms) {
      int n = map.Count;
      temps = new float[n];
      rpms = new int[n];
      int i = 0;
      foreach (var kv in map) {
        temps[i] = kv.Key;
        rpms[i] = kv.Value;
        i++;
      }
    }

    static void LoadFanConfigFromLists(List<int> cpuTempList, List<int> cpuSpeedList,
                                   List<int> gpuTempList, List<int> gpuSpeedList) {
      lock (CPUTempFanMap) {
        CPUTempFanMap.Clear();
        GPUTempFanMap.Clear();

        for (int i = 0; i < cpuTempList.Count; i++)
          CPUTempFanMap[cpuTempList[i]] = cpuSpeedList[i];
        for (int i = 0; i < gpuTempList.Count; i++)
          GPUTempFanMap[gpuTempList[i]] = gpuSpeedList[i];

        SyncCurveArrays(CPUTempFanMap, out cpuCurveTemps, out cpuCurveRpms);
        SyncCurveArrays(GPUTempFanMap, out gpuCurveTemps, out gpuCurveRpms);
        Interlocked.Increment(ref fanCurveVersion);
      }
    }

    static void LoadFanConfigFromProfile(FanCurveProfile profile) {
      lock (CPUTempFanMap) {
        CPUTempFanMap.Clear();
        GPUTempFanMap.Clear();

        var cpu = profile.CpuPoints;
        for (int i = 0; i < cpu.Count; i++)
          CPUTempFanMap[cpu[i].Temperature] = cpu[i].FanSpeed;
        var gpu = profile.GpuPoints;
        for (int i = 0; i < gpu.Count; i++)
          GPUTempFanMap[gpu[i].Temperature] = gpu[i].FanSpeed;

        SyncCurveArrays(CPUTempFanMap, out cpuCurveTemps, out cpuCurveRpms);
        SyncCurveArrays(GPUTempFanMap, out gpuCurveTemps, out gpuCurveRpms);
        Interlocked.Increment(ref fanCurveVersion);
      }
    }

    static int EvalCurveFast(float temperature, SortedDictionary<float, int> map, float[] temps, int[] rpms) {
      return temps.Length == map.Count && temps.Length > 0
        ? InterpolateFanCurve(temperature, temps, rpms)
        : GetFanSpeedForSpecificTemperature(temperature, map);
    }

    // Get fan speed for CPU and GPU and return the maximum
    // 使用平滑后的温度查表，保证高中低档响应速度生效；实时档下平滑温度==原始温度
    // 只有对应监控开启且温度已完成初始化时，才参与风扇转速计算
    static int GetFanSpeedForTemperature() {
      lock (CPUTempFanMap) return EvaluateFanCurve();
    }

    static int EvaluateFanCurve() {
      if (CPUTempFanMap.Count == 0 || GPUTempFanMap.Count == 0) return 0;

      // 首次获取到真实温度数据前不进行转速控制，fanControlTimer处理-100将直接return
      int resultSpeed = -100;

      if (tempReady && monitorCPU && cpuTempReady) {
        int cpuFanSpeed = EvalCurveFast(smoothedCPUTemp, CPUTempFanMap, cpuCurveTemps, cpuCurveRpms);
        resultSpeed = Math.Max(resultSpeed, cpuFanSpeed);
      }

      if (tempReady && monitorGPU && gpuTempReady) {
        int gpuFanSpeed = EvalCurveFast(smoothedGPUTemp, GPUTempFanMap, gpuCurveTemps, gpuCurveRpms);
        resultSpeed = Math.Max(resultSpeed, gpuFanSpeed);
      }

      // 获取不到可信温度时：先尝试校验合法范围的环境传感器（拒收 WMI 失败 -1 / 断开 1）；
      // 若仍无可信温度且已启用非休眠温度源持续沉默 >10s（含子进程重启后仍无读数），强制进入保守安全转速兜底。
      if (resultSpeed < 0) {
        if (monitorCPU && isAmbientSensorSupported && (!monitorGPU || !gpuTempReady || CPUPower == 0)) {
          float fit = GetFittingTemperature();
          if (fit >= 20f && fit <= 125f) {
            resultSpeed = EvalCurveFast(fit, CPUTempFanMap, cpuCurveTemps, cpuCurveRpms);
          }
        }
        if (resultSpeed < 0) {
          bool needSafeFloor = monitorCPU || (monitorGPU && rawGpuState != GpuTelemetryState.Sleeping && rawGpuState != GpuTelemetryState.Disabled);
          if (needSafeFloor) {
            long sinceMs = Volatile.Read(ref sensorSilenceSinceMs);
            if (sinceMs == long.MinValue) {
              long cs = Interlocked.Read(ref childStarted);
              if (cs > 0) sinceMs = cs;
            }
            if (sinceMs != long.MinValue && monitorClock.ElapsedMilliseconds - sinceMs > 10000) {
              resultSpeed = Math.Max(2800, (platformMaxFanSpeed ?? 5600) / 2);
            }
          }
        }
      }

      return resultSpeed;
    }

    static bool IsBuiltInPreset(string presetKey) {
      return presetKey == "PresetExtreme" || presetKey == "PresetGpuPriority" || presetKey == "PresetLightUse";
    }

    sealed class MonitorMetricSpec {
      internal readonly string Key, Group;
      internal readonly Func<string> Label;
      internal readonly bool DefaultValue;
      internal readonly Func<bool> Get;
      internal readonly Action<bool> Set;
      internal MonitorMetricSpec(string key, string group, Func<string> label, bool def, Func<bool> get, Action<bool> set) {
        Key = key; Group = group; Label = label; DefaultValue = def; Get = get; Set = set;
      }
    }

    static readonly MonitorMetricSpec[] MonitorMetrics = {
      new MonitorMetricSpec("ShowCPUTemp", "showCPUTempGroup", () => Strings.MonitorCpuTempLabel, true, () => showCPUTemp, v => showCPUTemp = v),
      new MonitorMetricSpec("ShowCPUPower", "showCPUPowerGroup", () => Strings.MonitorCpuPowerLabel, true, () => showCPUPower, v => showCPUPower = v),
      new MonitorMetricSpec("ShowCPUFrequency", "showCPUFrequencyGroup", () => Strings.MonitorCpuFrequencyLabel, false, () => showCPUFrequency, v => showCPUFrequency = v),
      new MonitorMetricSpec("ShowGPUTemp", "showGPUTempGroup", () => Strings.MonitorGpuTempLabel, true, () => showGPUTemp, v => showGPUTemp = v),
      new MonitorMetricSpec("ShowGPUPower", "showGPUPowerGroup", () => Strings.MonitorGpuPowerLabel, true, () => showGPUPower, v => showGPUPower = v),
      new MonitorMetricSpec("ShowGPUFrequency", "showGPUFrequencyGroup", () => Strings.MonitorGpuFrequencyLabel, false, () => showGPUFrequency, v => showGPUFrequency = v)
    };

    static bool IsMonitorMetricConfig(string configName) {
      if (configName == null) return false;
      for (int i = 0; i < MonitorMetrics.Length; i++)
        if (MonitorMetrics[i].Key == configName) return true;
      return false;
    }

    sealed class ConfigEntry {
      internal readonly string Name, RegKey;
      internal readonly Func<object> Get;
      internal readonly bool FullSave, NeedsNvidia, BuiltInOnly, PresetField;
      internal ConfigEntry(string name, Func<object> get, bool preset = false, string regKey = null,
          bool fullSave = true, bool needsNvidia = false, bool builtInOnly = false) {
        Name = name; RegKey = regKey ?? name; Get = get;
        FullSave = fullSave; NeedsNvidia = needsNvidia; BuiltInOnly = builtInOnly; PresetField = preset;
      }
    }

    static readonly ConfigEntry[] ConfigEntries = {
      new ConfigEntry("CurrentPreset", () => currentPreset),
      new ConfigEntry("FanTable", () => fanTable, preset: true),
      new ConfigEntry("FanControl", () => fanControl, preset: true),
      new ConfigEntry("TempSensitivity", () => tempSensitivity, preset: true),
      new ConfigEntry("CpuPower", () => cpuPower, preset: true),
      new ConfigEntry("TgpPower", () => tgpPower, preset: true),
      new ConfigEntry("PpabPower", () => ppabPower, preset: true),
      new ConfigEntry("DState", () => dState, preset: true),
      new ConfigEntry("GpuCoreOverclock", () => gpuCoreOverclock, preset: true, needsNvidia: true),
      new ConfigEntry("GpuMemoryOverclock", () => gpuMemoryOverclock, preset: true, needsNvidia: true),
      new ConfigEntry("GpuClock", () => gpuClock, preset: true, needsNvidia: true),
      new ConfigEntry("MaxFrameRate", () => maxFrameRate, preset: true, needsNvidia: true),
      new ConfigEntry("DBVersion", () => DBVersion, needsNvidia: true),
      new ConfigEntry("AutoStart", () => autoStart),
      new ConfigEntry("TrayScrollSwitch", () => trayScrollSwitch),
      new ConfigEntry("PowerAutoSwitch", () => powerAutoSwitch),
      new ConfigEntry("PowerAcPreset", () => powerAcPreset),
      new ConfigEntry("PowerBatteryPreset", () => powerBatteryPreset),
      new ConfigEntry("PowerSwitchDelaySec", () => powerSwitchDelaySec),
      new ConfigEntry("AlreadyRead", () => alreadyRead),
      new ConfigEntry("CustomIcon", () => customIcon),
      new ConfigEntry("OmenKey", () => omenKey),
      new ConfigEntry("OmenKeyAppPath", () => omenKeyAppPath),
      new ConfigEntry("OmenKeyAppName", () => omenKeyAppName),
      new ConfigEntry("OmenKeyShortcut", () => omenKeyShortcut),
      new ConfigEntry("OmenKeyPresetCandidates", () => omenKeyPresetCandidates),
      new ConfigEntry("MonitorGPU", () => monitorGPU, preset: true, needsNvidia: true),
      new ConfigEntry("MonitorCPU", () => monitorCPU, preset: true),
      new ConfigEntry("MonitorFan", () => monitorFan, preset: true),
      new ConfigEntry("MonitorRefreshRate", () => monitorRefreshRate, preset: true),
      new ConfigEntry("TempDisplayMode", () => tempDisplayMode, preset: true),
      new ConfigEntry("ShowCPUTemp", () => showCPUTemp, builtInOnly: true),
      new ConfigEntry("ShowCPUPower", () => showCPUPower, builtInOnly: true),
      new ConfigEntry("ShowCPUFrequency", () => showCPUFrequency, builtInOnly: true),
      new ConfigEntry("ShowGPUTemp", () => showGPUTemp, builtInOnly: true),
      new ConfigEntry("ShowGPUPower", () => showGPUPower, builtInOnly: true),
      new ConfigEntry("ShowGPUFrequency", () => showGPUFrequency, builtInOnly: true),
      new ConfigEntry("FloatingBarSize", () => textSize, regKey: "IntegratedFloatingBarSize", fullSave: false),
      new ConfigEntry("FloatingBarLoc", () => floatingBarLoc, regKey: "IntegratedFloatingBarLoc"),
      new ConfigEntry("FloatingBar", () => floatingBar, regKey: "IntegratedFloatingBar"),
      new ConfigEntry("FloatingBarScreen", () => floatingBarScreen, regKey: "IntegratedFloatingBarScreen"),
      new ConfigEntry("FloatingBarBg", () => floatingBarBg, regKey: "IntegratedFloatingBarBg"),
      new ConfigEntry("DataLocalize", () => dataLocalize),
      new ConfigEntry("AppLanguage", () => appLanguage),
      new ConfigEntry("AutoFanProtect", () => autoFanProtect),
      new ConfigEntry("TppPower", () => tppPower, preset: true),
      new ConfigEntry("IccMax", () => iccMax, preset: true),
      new ConfigEntry("AcLoadLine", () => acLoadline, preset: true)
    };

    static readonly Dictionary<string, ConfigEntry> ConfigMap = ConfigEntries.ToDictionary(e => e.Name, StringComparer.Ordinal);

    static bool TrySaveFanTable(string presetKey, string newFanTable, out string error, string registryRootPath = @"Software\OmenSuperHub") {
      error = null;
      bool isCustom = !IsBuiltInPreset(presetKey);
      string subPath = registryRootPath + @"\" + presetKey;
      bool subExistedBefore = false;
      bool subNeedsFullInit = false;
      bool subMutated = false;
      Dictionary<string, Tuple<object, RegistryValueKind>> previousSubValues = null;
      string previousSubFanTable = null;
      bool hadPreviousSubFanTable = false;

      try {
        if (isCustom) {
          using (RegistryKey existing = Registry.CurrentUser.OpenSubKey(subPath, false)) {
            subExistedBefore = existing != null;
            if (existing == null) {
              subNeedsFullInit = true;
            } else {
              // SettingsBackup requires every non-empty custom preset subkey to contain both FanTable and CpuPower (P2-11).
              subNeedsFullInit = existing.GetValue("CpuPower", null) == null;
              if (subNeedsFullInit) {
                previousSubValues = new Dictionary<string, Tuple<object, RegistryValueKind>>(StringComparer.Ordinal);
                foreach (string name in existing.GetValueNames())
                  previousSubValues[name] = Tuple.Create(
                    existing.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames),
                    existing.GetValueKind(name));
              } else {
                object prevSub = existing.GetValue("FanTable", null);
                if (prevSub is string ps) { previousSubFanTable = ps; hadPreviousSubFanTable = true; }
              }
            }
          }

          // Write custom preset subkey first so subkey write denial never dirties global FanTable.
          try {
            using (RegistryKey sub = Registry.CurrentUser.CreateSubKey(subPath)) {
              if (sub == null) throw new IOException("无法打开预设注册表子键。");
              subMutated = true;
              if (subNeedsFullInit) WritePresetFieldsToKey(sub, newFanTable);
              else sub.SetValue("FanTable", newFanTable);
            }
          } catch (Exception subEx) {
            string rbErr = subMutated
              ? TryRollbackPresetSubkey(registryRootPath, presetKey, subExistedBefore, subNeedsFullInit, previousSubValues, hadPreviousSubFanTable, previousSubFanTable)
              : null;
            error = string.IsNullOrEmpty(rbErr) ? subEx.Message : $"{subEx.Message}（子键回滚失败：{rbErr}）";
            return false;
          }
        }

        // Write global FanTable; roll back custom preset subkey if root write fails and report any rollback failure.
        try {
          using (RegistryKey root = Registry.CurrentUser.CreateSubKey(registryRootPath)) {
            if (root == null) throw new IOException("无法打开配置注册表项。");
            root.SetValue("FanTable", newFanTable);
          }
        } catch (Exception rootEx) {
          string rbErr = isCustom && subMutated
            ? TryRollbackPresetSubkey(registryRootPath, presetKey, subExistedBefore, subNeedsFullInit, previousSubValues, hadPreviousSubFanTable, previousSubFanTable)
            : null;
          error = string.IsNullOrEmpty(rbErr) ? rootEx.Message : $"{rootEx.Message}（子键回滚失败：{rbErr}）";
          return false;
        }
        return true;
      } catch (Exception ex) {
        error = ex.Message;
        return false;
      }
    }

    static string TryRollbackPresetSubkey(
        string registryRootPath, string presetKey,
        bool subExistedBefore, bool subNeedsFullInit,
        Dictionary<string, Tuple<object, RegistryValueKind>> previousSubValues,
        bool hadPreviousSubFanTable, string previousSubFanTable) {
      try {
        if (!subExistedBefore) {
          using (RegistryKey root = Registry.CurrentUser.OpenSubKey(registryRootPath, true)) {
            if (root == null) return "无法打开父级注册表项以清理新建子键。";
            root.DeleteSubKeyTree(presetKey, false);
          }
          return null;
        }
        using (RegistryKey sub = Registry.CurrentUser.OpenSubKey(registryRootPath + @"\" + presetKey, true)) {
          if (sub == null) return "无法重新打开预设子键。";
          if (subNeedsFullInit && previousSubValues != null) {
            foreach (string name in sub.GetValueNames()) {
              if (!previousSubValues.ContainsKey(name)) sub.DeleteValue(name, false);
            }
            foreach (var kv in previousSubValues)
              sub.SetValue(kv.Key, kv.Value.Item1, kv.Value.Item2);
          } else {
            if (hadPreviousSubFanTable) sub.SetValue("FanTable", previousSubFanTable);
            else sub.DeleteValue("FanTable", false);
          }
        }
        return null;
      } catch (Exception ex) {
        Logger.Error($"TryRollbackPresetSubkey({presetKey}) failed: {ex.Message}");
        return ex.Message;
      }
    }

    static void SaveConfig(string configName = null) {
      // 内置预设下调整设置时，不再强制切换到 Custom1，直接保存注册表（不关联任何预设子键）
      try {
        // 六项监控显示开关在自定义预设下只写入当前预设，避免污染内置预设的全局值。
        if (!IsBuiltInPreset(currentPreset) && IsMonitorMetricConfig(configName)) {
          SavePresetToRegistry(currentPreset);
          return;
        }

        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\OmenSuperHub")) {
          if (key == null) return;
          if (configName == null) {
            bool builtIn = IsBuiltInPreset(currentPreset);
            foreach (string slot in CustomPresetKeys)
              key.SetValue(slot + "Name", GetCustomPresetName(slot));
            foreach (var entry in ConfigEntries) {
              if (!entry.FullSave) continue;
              if (entry.NeedsNvidia && !hasNVIDIAGpu) continue;
              if (entry.BuiltInOnly && !builtIn) continue;
              key.SetValue(entry.RegKey, entry.Get());
            }
            SavePresetToRegistry(currentPreset);
          } else if (configName.EndsWith("Name", StringComparison.Ordinal) &&
                     IsCustomPreset(configName.Substring(0, configName.Length - 4))) {
            key.SetValue(configName, GetCustomPresetName(configName.Substring(0, configName.Length - 4)));
          } else if (ConfigMap.TryGetValue(configName, out var entry)) {
            key.SetValue(entry.RegKey, entry.Get());
            if (entry.PresetField) SavePresetToRegistry(currentPreset);
          }
        }
      } catch (Exception ex) {
        Logger.Error($"Error saving configuration: {ex.Message}");
      }
    }

    static string ReadRegString(RegistryKey key, string name, string fallback) {
      try {
        object val = key.GetValue(name, null);
        return val is string s ? s : fallback;
      } catch { return fallback; }
    }

    static int ReadRegInt(RegistryKey key, string name, int fallback) {
      try {
        object val = key.GetValue(name, null);
        if (val == null) return fallback;
        return Convert.ToInt32(val, CultureInfo.InvariantCulture);
      } catch { return fallback; }
    }

    static bool ReadRegBool(RegistryKey key, string name, bool fallback) {
      try {
        object val = key.GetValue(name, null);
        if (val == null) return fallback;
        return Convert.ToBoolean(val, CultureInfo.InvariantCulture);
      } catch { return fallback; }
    }

    static void ReadCorePresetValues(RegistryKey key, bool keepCurrentAsDefault) {
      fanTable = ReadRegString(key, "FanTable", keepCurrentAsDefault ? fanTable : "cool");
      fanControl = ReadRegString(key, "FanControl", keepCurrentAsDefault ? fanControl : "auto");
      tempSensitivity = ReadRegString(key, "TempSensitivity", keepCurrentAsDefault ? tempSensitivity : "high");
      cpuPower = ReadRegString(key, "CpuPower", keepCurrentAsDefault ? cpuPower : "null");
      gpuCoreOverclock = ReadRegInt(key, "GpuCoreOverclock", keepCurrentAsDefault ? gpuCoreOverclock : -1);
      gpuMemoryOverclock = ReadRegInt(key, "GpuMemoryOverclock", keepCurrentAsDefault ? gpuMemoryOverclock : -1);
      tgpPower = ReadRegString(key, "TgpPower", keepCurrentAsDefault ? tgpPower : "on");
      ppabPower = ReadRegString(key, "PpabPower", keepCurrentAsDefault ? ppabPower : "on");
      dState = ReadRegString(key, "DState", keepCurrentAsDefault ? dState : "normal");
      gpuClock = ReadRegInt(key, "GpuClock", keepCurrentAsDefault ? gpuClock : 0);
      maxFrameRate = ReadRegInt(key, "MaxFrameRate", keepCurrentAsDefault ? maxFrameRate : -1);
      tppPower = ReadRegString(key, "TppPower", keepCurrentAsDefault ? tppPower : "null");
      iccMax = ReadRegString(key, "IccMax", keepCurrentAsDefault ? iccMax : "null");
      acLoadline = ReadRegString(key, "AcLoadLine", keepCurrentAsDefault ? acLoadline : "null");
    }

    static void ResetCustomPresetDefaults() {
      fanTable = "cool";
      fanControl = "auto";
      tempSensitivity = "high";
      cpuPower = "null";
      tppPower = "null";
      tgpPower = "on";
      ppabPower = "on";
      dState = "normal";
      gpuCoreOverclock = -1;
      gpuMemoryOverclock = -1;
      gpuClock = 0;
      maxFrameRate = -1;
      iccMax = "null";
      acLoadline = "null";
    }

    static void ApplyBuiltInPresetDefaults(string presetKey) {
      int targetPL1Perf = (platformSettings?.NbPL1UpperBoundPerformance > 0) ? platformSettings.NbPL1UpperBoundPerformance : 160;
      int targetPL1Default = (platformSettings?.NbPL1UpperBoundDefault > 0) ? platformSettings.NbPL1UpperBoundDefault : 55;
      fanTable = "cool"; fanControl = "auto"; tempSensitivity = "high";
      tgpPower = "on"; ppabPower = "on"; dState = "normal";
      gpuCoreOverclock = 120; gpuMemoryOverclock = presetKey == "PresetExtreme" ? 400 : 0;
      gpuClock = 0; iccMax = "null"; acLoadline = "null";
      switch (presetKey) {
        case "PresetExtreme":
          cpuPower = $"{targetPL1Perf} W"; tppPower = $"{targetPL1Perf} W"; maxFrameRate = 0;
          break;
        case "PresetGpuPriority":
          cpuPower = $"{targetPL1Default} W"; tppPower = $"{targetPL1Perf} W"; maxFrameRate = 0;
          break;
        case "PresetLightUse":
          fanTable = "silent";
          cpuPower = $"{(int)(targetPL1Default * 0.6)} W"; tppPower = "null";
          tgpPower = "off"; ppabPower = "off"; maxFrameRate = 60;
          break;
      }
    }

    /// <summary>
    /// 将指定预设的字段值加载到内存变量。
    /// 内置预设直接从主注册表键读取；自定义预设从各自子键读取。
    /// 不执行任何硬件操作，不更新 UI。
    /// </summary>
    static void LoadPresetFields(string presetKey) {
      try {
        if (IsBuiltInPreset(presetKey)) {
          using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")) {
            if (key != null) ReadCorePresetValues(key, keepCurrentAsDefault: false);
          }
        } else {
          // Always reset custom preset fields BEFORE reading registry so missing/corrupt values never inherit prior preset's wattage.
          ResetCustomPresetDefaults();
          using (RegistryKey key = Registry.CurrentUser.OpenSubKey($@"Software\OmenSuperHub\{presetKey}")) {
            if (key == null) return;
            ReadCorePresetValues(key, keepCurrentAsDefault: false);
            gpuCoreOverclock = ReadRegInt(key, "GpuCoreOverclock", -1);
            gpuMemoryOverclock = ReadRegInt(key, "GpuMemoryOverclock", -1);
            monitorCPU = ReadRegBool(key, "MonitorCPU", monitorCPU);
            if (hasNVIDIAGpu) monitorGPU = ReadRegBool(key, "MonitorGPU", monitorGPU);
            monitorFan = ReadRegBool(key, "MonitorFan", monitorFan);
            monitorRefreshRate = ReadRegString(key, "MonitorRefreshRate", monitorRefreshRate);
            tempDisplayMode = ReadRegString(key, "TempDisplayMode", tempDisplayMode);
          }
        }
      } catch (Exception ex) {
        Logger.Error($"LoadPresetFields({presetKey}): {ex.Message}");
      }
    }

    static void LoadMonitorMetricSettings(string presetKey) {
      try {
        using (RegistryKey globalKey = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub"))
        using (RegistryKey presetKeyHandle = IsBuiltInPreset(presetKey) ? null : Registry.CurrentUser.OpenSubKey($@"Software\OmenSuperHub\{presetKey}")) {
          foreach (var m in MonitorMetrics) {
            bool globalVal = globalKey != null ? Convert.ToBoolean(globalKey.GetValue(m.Key, m.DefaultValue)) : m.DefaultValue;
            m.Set(presetKeyHandle != null ? Convert.ToBoolean(presetKeyHandle.GetValue(m.Key, globalVal)) : globalVal);
          }
        }
      } catch (Exception ex) {
        Logger.Error($"LoadMonitorMetricSettings({presetKey}): {ex.Message}");
      }
    }

    static void UpdateMonitorMetricCheckedStates() {
      foreach (var m in MonitorMetrics) SetMenuItemChecked(m.Group, m.Label(), m.Get());
    }

    /// <summary>
    /// 将当前内存中的预设字段应用到硬件，并同步更新菜单勾选状态。
    /// 不读写注册表，可以在启动恢复和运行时切换预设时复用。
    /// </summary>
    static void ApplyPresetSettings(string presetKey) {
      // 自定义预设特有字段：监控项、温度显示模式等
      if (presetKey == "Restore" || IsCustomPreset(presetKey)) {
        if (presetKey == "Restore") {
          try {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")) {
              // Restore时已经判断过key
              if (key != null) {
                // 硬件监控：内置预设从主键读取，自定义预设已由 LoadPresetFields 覆盖
                if (currentPreset == "PresetExtreme" || currentPreset == "PresetGpuPriority" || currentPreset == "PresetLightUse") {
                  monitorCPU = Convert.ToBoolean(key.GetValue("MonitorCPU", true));
                  if (hasNVIDIAGpu)
                    monitorGPU = Convert.ToBoolean(key.GetValue("MonitorGPU", true));
                  else
                    monitorGPU = false;
                  monitorFan = Convert.ToBoolean(key.GetValue("MonitorFan", false));
                  monitorRefreshRate = (string)key.GetValue("MonitorRefreshRate", "low");
                  tempDisplayMode = (string)key.GetValue("TempDisplayMode", "smoothed");
                }
              }
            }
          } catch (Exception ex) {
            Logger.Error($"RestoreConfig: {ex.Message}");
          }
        }

        UpdateCheckedState("monitorCPUGroup", monitorCPU ? Strings.MonitorCpuOn : Strings.MonitorCpuOff);
        UpdateCheckedState("monitorGPUGroup", monitorGPU ? Strings.MonitorGpuOn : Strings.MonitorGpuOff);
        UpdateCheckedState("monitorFanGroup", monitorFan ? Strings.MonitorFanOn : Strings.MonitorFanOff);

        bool wasMonitorRunning = hwMonitorProcess != null && !hwMonitorProcess.HasExited;
        if (monitorCPU || monitorGPU) {
          if (!wasMonitorRunning) {
            cpuTempReady = gpuTempReady = tempReady = false;
            StartHardwareMonitor();
          } else {
            long nowEnable = monitorClock.ElapsedMilliseconds;
            lock (powerGate) {
              if (!monitorCPU) { cpuTempReady = false; lastCpuTempMs = 0; rawPowerCPU = 0f; CPUPower = 0f; }
              else if (lastCpuTempMs <= 0) cpuMonitorEnabledAtMs = nowEnable;
              if (!monitorGPU) { gpuTempReady = false; lastGpuTempMs = 0; rawPowerGPU = 0f; GPUPower = 0f; }
              else if (lastGpuTempMs <= 0) gpuMonitorEnabledAtMs = nowEnable;
            }
            SetCpuMonitorState(monitorCPU);
            SetGpuMonitorState(monitorGPU);
          }
        } else {
          if (wasMonitorRunning) {
            cpuTempReady = gpuTempReady = tempReady = false;
            StopHardwareMonitor();
          }
        }

        switch (monitorRefreshRate) {
          case "high":
            tooltipUpdateTimer.Interval = 250; SetMonitorInterval(250);
            UpdateCheckedState("monitorRefreshGroup", Strings.MonitorRefreshHigh);
            break;
          default:
            monitorRefreshRate = "low";
            tooltipUpdateTimer.Interval = 1000; SetMonitorInterval(1000);
            UpdateCheckedState("monitorRefreshGroup", Strings.MonitorRefreshLow);
            break;
        }

        UpdateCheckedState("tempDisplayGroup", tempDisplayMode == "raw" ? Strings.TempRaw : Strings.TempSmoothed);
        if (tempDisplayMode != "raw") tempDisplayMode = "smoothed";
      }

      RestoreFanCurve();
      RestoreFanControl();

      // 风扇响应速度
      switch (tempSensitivity) {
        case "realtime": respondSpeed = 1; UpdateCheckedState("tempSensitivityGroup", Strings.FanRespRealtime); break;
        case "high": respondSpeed = 0.4f; UpdateCheckedState("tempSensitivityGroup", Strings.FanRespHigh); break;
        case "medium": respondSpeed = 0.1f; UpdateCheckedState("tempSensitivityGroup", Strings.FanRespMedium); break;
        case "low": respondSpeed = 0.04f; UpdateCheckedState("tempSensitivityGroup", Strings.FanRespLow); break;
      }

      // CPU 功耗（统一经 tppWriteLock 串行，避免与延迟 RestorePowerConfig 交错）
      if (isCPUPowerControlSupported) {
        if (cpuPower == "null") {
          UpdateCheckedState("cpuPowerGroup", Strings.NotSet);
        } else if (cpuPower == "max") {
          lock (tppWriteLock) SetCpuPowerLimit(254);
          SyncTraySlider(cpuPowerTrackBar, cpuPowerValueLabel, 254, v => $"{v} W");
          UpdateCheckedState("cpuPowerGroup", Strings.SetCpuPowerSlider);
        } else if (TryParseSuffixedInt(cpuPower, " W", 5, 254, out int value)) {
          lock (tppWriteLock) SetCpuPowerLimit((byte)value);
          SyncTraySlider(cpuPowerTrackBar, cpuPowerValueLabel, value, v => $"{v} W");
          UpdateCheckedState("cpuPowerGroup", Strings.SetCpuPowerSlider);
        }
      }

      // GPU 电源状态
      lock (tppWriteLock) SetGpuPowerState(tgpPower == "on", ppabPower == "on", dState == "normal" ? 1 : 2);
      UpdateCheckedState("tgpPowerGroup", tgpPower == "on" ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("ppabPowerGroup", ppabPower == "on" ? Strings.Enable : Strings.Disable);
      UpdateCheckedState("dStateGroup", dState == "normal" ? Strings.Standard : Strings.LowPower);

      // NVIDIA 专属
      if (hasNVIDIAGpu) {
        SyncOverclockSlider(gpuCoreOverclockTrackBar, gpuCoreOverclockValueLabel, gpuCoreOverclock, 15, "gpuCoreOverclockGroup", Strings.SetGpuCoreOverclockSlider, SetCoreClockOffset);
        SyncOverclockSlider(gpuMemoryOverclockTrackBar, gpuMemoryOverclockValueLabel, gpuMemoryOverclock, 100, "gpuMemoryOverclockGroup", Strings.SetGpuMemoryOverclockSlider, SetMemoryClockOffset);

        if (gpuClockTrackBar != null) {
          if (gpuClock < gpuClockTrackBar.Minimum * 10) {
            System.Threading.Tasks.Task.Run(() => SetGPUClockReset());
            UpdateCheckedState("gpuClockGroup", Strings.Unlimited);
          } else {
            System.Threading.Tasks.Task.Run(() => SetGPUClockLimit(gpuClock));
            SyncTraySlider(gpuClockTrackBar, gpuClockValueLabel, gpuClock / 10, v => $"{v * 10} MHz");
            UpdateCheckedState("gpuClockGroup", Strings.SetGpuClockSlider);
          }
        }

        EnsureFrameRateMap();
        int fpsTarget = maxFrameRate;
        if (fpsTarget >= 0) {
          QueueMaxFrameRateWrite(fpsTarget);
          SyncTraySlider(maxFrameRateTrackBar, maxFrameRateValueLabel, FrameRateToIndex(fpsTarget), v => { int fps = IndexToFrameRate(v); return fps > 0 ? $"{fps} FPS" : Strings.Unlimited; });
          UpdateCheckedState("maxFrameRateGroup", Strings.SetMaxFrameRateSlider);
        } else {
          int ver = Interlocked.Increment(ref fpsApplyVersion);
          System.Threading.Tasks.Task.Run(() => {
            int driverFps = 0;
            lock (fpsWriteLock) {
              if (monitorClosing || ver != Volatile.Read(ref fpsApplyVersion)) return;
              try { driverFps = NvApiWrapper.NVAPI_GetMaxFrameRate(); } catch { driverFps = 0; }
            }
            System.Action sync = () => {
              if (monitorClosing || ver != Volatile.Read(ref fpsApplyVersion)) return;
              SyncTraySlider(maxFrameRateTrackBar, maxFrameRateValueLabel, FrameRateToIndex(driverFps), v => { int fps = IndexToFrameRate(v); return fps > 0 ? $"{fps} FPS" : Strings.Unlimited; });
            };
            if (uiContext != null) uiContext.Post(_ => sync(), null);
            else sync();
          });
          UpdateCheckedState("maxFrameRateGroup", Strings.NotSet);
        }
      }

      // IccMax
      if (iccMax == "null") {
        UpdateCheckedState("iccMaxGroup", Strings.NotSet);
      } else if (iccMax.Contains(" A")) {
        if (int.TryParse(iccMax.Replace(" A", "").Trim(), out int ampVal) && ampVal >= 150 && ampVal <= 350) {
          SetIccMaxByWmi((decimal)ampVal);
          UpdateCheckedState("iccMaxGroup", iccMax);
        }
      }

      // AC Loadline
      if (acLoadline == "null") {
        UpdateCheckedState("acLoadLineGroup", Strings.NotSet);
      } else if (int.TryParse(acLoadline, out int llVal) && llVal >= 1) {
        SetLoadLine(llVal);
        UpdateCheckedState("acLoadLineGroup", (180 - 10 * llVal).ToString());
      }

      // TPP 延迟 1s 应用，避免与其他设置冲突（带独立 TPP 版本号 + 电源会话 + 串行锁防竞态）
      string tppSnapshot = tppPower;
      int tppVer = Volatile.Read(ref tppWriteVersion);
      int capturedEpoch = Volatile.Read(ref powerEpoch);
      System.Threading.Tasks.Task.Delay(1000).ContinueWith(_ => {
        if (monitorClosing || monitorSleeping || capturedEpoch != Volatile.Read(ref powerEpoch) || tppVer != Volatile.Read(ref tppWriteVersion)) return;
        System.Action applyUi = null;
        lock (tppWriteLock) {
          if (monitorClosing || monitorSleeping || capturedEpoch != Volatile.Read(ref powerEpoch) || tppVer != Volatile.Read(ref tppWriteVersion)) return;
          if (tppSnapshot == "null") {
            applyUi = () => UpdateCheckedState("tppPowerGroup", Strings.NotSet);
          } else if (tppSnapshot == "max") {
            SetConcurrentTdp(254);
            applyUi = () => {
              SyncTraySlider(tppTrackBar, tppValueLabel, 254, v => $"{v} W");
              UpdateCheckedState("tppPowerGroup", Strings.SetTppSlider);
            };
          } else if (TryParseSuffixedInt(tppSnapshot, " W", 20, 254, out int value)) {
            SetConcurrentTdp((byte)value);
            applyUi = () => {
              SyncTraySlider(tppTrackBar, tppValueLabel, value, v => $"{v} W");
              UpdateCheckedState("tppPowerGroup", Strings.SetTppSlider);
            };
          }
        }
        if (applyUi != null) {
          if (uiContext != null) uiContext.Post(s => { if (!monitorClosing && !monitorSleeping && capturedEpoch == Volatile.Read(ref powerEpoch) && tppVer == Volatile.Read(ref tppWriteVersion)) applyUi(); }, null);
          else applyUi();
        }
      });
    }

    static void SyncOverclockSlider(ToolStripTrackBar bar, ToolStripMenuItem label, int value, int step,
        string group, string sliderLabel, Action<int> apply) {
      if (bar != null) {
        int clamped = value >= 0 ? value : 0;
        int idx = Math.Max(bar.Minimum, Math.Min(bar.Maximum, clamped / step));
        SyncTraySlider(bar, label, idx, v => $"{v * step} MHz");
      }
      if (value < 0) {
        UpdateCheckedState(group, Strings.NotSet);
      } else {
        System.Threading.Tasks.Task.Run(() => apply(value));
        UpdateCheckedState(group, sliderLabel);
      }
    }

    /// <summary>
    /// 切换预设时调用。设置内置预设的默认字段值（或从注册表读取自定义预设），
    /// 保存到注册表，然后应用到硬件。
    /// </summary>
    static void applyPresetLogic(string targetPreset, bool cancelPowerAuto = true) {
      if (IsFanCleaning) return;
      if (cancelPowerAuto) CancelPendingPowerAutoSwitch();
      Interlocked.Increment(ref presetSwitchVersion);
      Interlocked.Increment(ref cpuWriteVersion);
      Interlocked.Increment(ref gpuWriteVersion);
      Interlocked.Increment(ref tppWriteVersion);
      Interlocked.Increment(ref fanCurveVersion);
      string previousPreset = currentPreset;
      currentPreset = targetPreset;

      if (IsBuiltInPreset(targetPreset))
        ApplyBuiltInPresetDefaults(targetPreset);
      else
        LoadPresetFields(targetPreset);

      LoadMonitorMetricSettings(targetPreset);
      UpdateMonitorMetricCheckedStates();
      if (IsBuiltInPreset(targetPreset))
        SaveConfig();                                        // 内置预设沿用主键保存路径
      else
        SaveConfig("CurrentPreset");                         // 切换自定义预设时只记录当前项，不回写旧配置
      var item = FindMenuItemByName(trayIcon.ContextMenuStrip.Items, currentPreset);
      if (item != null)
        UpdateCheckedState("presetsGroup", null, item);
      ApplyPresetSettings(targetPreset);                                 // 应用到硬件 + 刷新其余菜单
      UpdateTrayIconText();
      QueueRedraw();
      if (previousPreset != currentPreset) OnPresetSwitched();
      NotifyControlStateChanged();
    }

    /// <summary>
    /// 启动时从注册表还原全部配置，包含预设字段和所有非预设配置项。
    /// 仅在程序初始化阶段调用一次。
    /// </summary>
    static void RestoreConfig() {
      try {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub")) {
          if (key == null) {
            // 全新安装，无注册表键：应用默认预设
            floatingBar = "on";
            floatingBarLoc = "right";
            floatingBarBg = "none";
            trayScrollSwitch = "off";
            MonitorOverlay.StyleKey = floatingBarBg;
            RestoreOmenKeyAction();
            SyncTrayScrollHook(delay: true);
            applyPresetLogic(platformSettings != null ? "PresetExtreme" : "PresetCustom1");
            SaveConfig("TrayScrollSwitch");
            if (monitorCPU || monitorGPU) StartHardwareMonitor();
            UpdateCheckedState("floatingBarGroup", Strings.FloatingShow);
            QueueRedraw();
            return;
          }

          // ── 预设字段 ─────────────────────────────────────────────────────────
          currentPreset = (string)key.GetValue("CurrentPreset", platformSettings != null ? "PresetExtreme" : "PresetCustom1");
          foreach (string slot in CustomPresetKeys) {
            customPresetNames[slot] = (string)key.GetValue(slot + "Name", GetDefaultCustomPresetName(slot));
          }

          // 旧版升级兼容：不存在 CurrentPreset 键时迁移
          if (key.GetValue("CurrentPreset") == null) {
            currentPreset = "PresetCustom1";
            SavePresetToRegistry(currentPreset);
            SaveConfig("CurrentPreset");
          }

          // 内置预设：先按预设逻辑写入默认字段，再用注册表已保存的值覆盖
          // 自定义预设：直接从子键读取
          if (IsBuiltInPreset(currentPreset)) {
            ApplyBuiltInPresetDefaults(currentPreset);
            ReadCorePresetValues(key, keepCurrentAsDefault: true);
          } else {
            LoadPresetFields(currentPreset);
          }
          LoadMonitorMetricSettings(currentPreset);

          var item = FindMenuItemByName(trayIcon.ContextMenuStrip.Items, currentPreset);
          if (item != null)
            UpdateCheckedState("presetsGroup", null, item);
          ApplyPresetSettings("Restore");

          // ── DB 版本（仅启动时处理）────────────────────────────────────────────
          if (hasNVIDIAGpu && performanceControlMenu.Enabled) {
            DBVersion = (int)key.GetValue("DBVersion", 2);
            switch (DBVersion) {
              case 1:
                if (IsAbove50Series() || !powerOnline || !CheckDBVersion(1)) {
                  DBVersion = 2;
                  ChangeDBState(true);
                  UpdateCheckedState("DBGroup", Strings.DbNormal);
                } else {
                  Volatile.Write(ref _dbUnlockActive, 1);
                  Volatile.Write(ref countDB, countDBInit + 60);
                  // 启用DB驱动
                  ChangeDBState(true);
                  SetGpuPowerState(true, true);
                  SyncDbMenuState(false, Strings.UnavailableReasonTip(countDBInit + 61));
                  UpdateCheckedState("DBGroup", Strings.DbUnlocked);
                }
                break;
              case 2:
                ChangeDBState(true);
                UpdateCheckedState("DBGroup", Strings.DbNormal);
                break;
            }
          }

          // ── 非预设配置项 ──────────────────────────────────────────────────────
          autoStart = (string)key.GetValue("AutoStart", "off");
          if (autoStart == "on") {
            System.Threading.Tasks.Task.Run(() => AutoStartEnable());
            UpdateCheckedState("autoStartGroup", Strings.Enable);
          } else {
            UpdateCheckedState("autoStartGroup", Strings.Disable);
          }

          alreadyRead = (int)key.GetValue("AlreadyRead", 0);

          customIcon = (string)key.GetValue("CustomIcon", "original");
          switch (customIcon) {
            case "original": SetTrayIconOwned(Properties.Resources.smallfan, owned: false); UpdateCheckedState("customIconGroup", Strings.IconOriginal); break;
            case "custom": SetCustomIcon(); UpdateCheckedState("customIconGroup", Strings.IconCustom); break;
            case "dynamic": UpdateDynamicIcon(); UpdateCheckedState("customIconGroup", Strings.IconDynamic); break;
          }

          omenKey = (string)key.GetValue("OmenKey", OmenKeyActions.Default);
          omenKeyAppPath = (string)key.GetValue("OmenKeyAppPath", "");
          omenKeyAppName = (string)key.GetValue("OmenKeyAppName", "");
          omenKeyShortcut = (string)key.GetValue("OmenKeyShortcut", "");
          omenKeyPresetCandidates = (string)key.GetValue("OmenKeyPresetCandidates", GetDefaultOmenKeyPresetCandidates());
          GetOmenKeyPresetCandidateKeys();
          RestoreOmenKeyAction();

          int rawSize = 40;
          try { rawSize = Convert.ToInt32(key.GetValue("IntegratedFloatingBarSize", 40)); } catch { }
          textSize = Math.Min(72, Math.Max(24, rawSize));
          SyncTraySlider(textSizeTrackBar, textSizeLabel, textSize / 4, v => $"{v * 4}");

          floatingBarLoc = (string)key.GetValue("IntegratedFloatingBarLoc", "right");
          if (floatingBarLoc != "left" && floatingBarLoc != "right" && floatingBarLoc != "bottomLeft" &&
              floatingBarLoc != "bottomRight" && !OverlayPlacement.IsCustom(floatingBarLoc)) floatingBarLoc = "right";

          floatingBarScreen = (string)key.GetValue("IntegratedFloatingBarScreen", "");
          floatingBarBg = MonitorOverlay.NormalizeStyle(key.GetValue("IntegratedFloatingBarBg") as string);
          MonitorOverlay.StyleKey = floatingBarBg;
          floatingBar = (string)key.GetValue("IntegratedFloatingBar", File.Exists(Path.Combine(MonitorRoot, "hidden.flag")) ? "off" : "on");
          if (floatingBar == "on") {
            uiContext.Post(_ => {
              ShowFloatingForm();
            }, null);
            UpdateCheckedState("floatingBarGroup", Strings.FloatingShow);
          } else {
            uiContext.Post(_ => {
              CloseFloatingForm();
            }, null);
            UpdateCheckedState("floatingBarGroup", Strings.FloatingHide);
          }

          dataLocalize = (string)key.GetValue("DataLocalize", "off");
          UpdateCheckedState("dataLocalizeGroup", dataLocalize == "on" ? Strings.Enable : Strings.Disable);

          autoFanProtect = (string)key.GetValue("AutoFanProtect", "on");
          UpdateCheckedState("autoFanProtectGroup", autoFanProtect == "on" ? Strings.FanAutoProtectOn : Strings.FanAutoProtectOff);

          trayScrollSwitch = string.Equals((string)key.GetValue("TrayScrollSwitch", "on"), "off", StringComparison.OrdinalIgnoreCase) ? "off" : "on";
          SyncTrayScrollHook(delay: true);

          powerAutoSwitch = string.Equals((string)key.GetValue("PowerAutoSwitch", "off"), "on", StringComparison.OrdinalIgnoreCase) ? "on" : "off";
          string acP = (string)key.GetValue("PowerAcPreset", "PresetCustom3");
          powerAcPreset = IsCustomPreset(acP) ? acP : "PresetCustom3";
          string batP = (string)key.GetValue("PowerBatteryPreset", "PresetCustom4");
          powerBatteryPreset = IsCustomPreset(batP) ? batP : "PresetCustom4";
          try { powerSwitchDelaySec = Math.Max(0, Math.Min(15, Convert.ToInt32(key.GetValue("PowerSwitchDelaySec", 3)))); }
          catch { powerSwitchDelaySec = 3; }

          UpdateMonitorMetricCheckedStates();

          appLanguage = (string)key.GetValue("AppLanguage", "zh-CN");
          RestoreLanguageChecked();
        }
      } catch (Exception ex) {
        Logger.Error($"RestoreConfig: {ex.Message}");
      }
    }

    static void WritePresetFieldsToKey(RegistryKey key, string fanTableValue) {
      key.SetValue("FanTable", fanTableValue);
      key.SetValue("FanControl", fanControl);
      key.SetValue("TempSensitivity", tempSensitivity);
      key.SetValue("CpuPower", cpuPower);
      key.SetValue("TgpPower", tgpPower);
      key.SetValue("PpabPower", ppabPower);
      key.SetValue("DState", dState);
      key.SetValue("GpuCoreOverclock", gpuCoreOverclock);
      key.SetValue("GpuMemoryOverclock", gpuMemoryOverclock);
      key.SetValue("GpuClock", gpuClock);
      key.SetValue("MaxFrameRate", maxFrameRate);
      key.SetValue("TppPower", tppPower);
      key.SetValue("IccMax", iccMax);
      key.SetValue("AcLoadLine", acLoadline);
      key.SetValue("MonitorCPU", monitorCPU);
      if (hasNVIDIAGpu) key.SetValue("MonitorGPU", monitorGPU);
      key.SetValue("MonitorFan", monitorFan);
      key.SetValue("MonitorRefreshRate", monitorRefreshRate);
      key.SetValue("TempDisplayMode", tempDisplayMode);
      foreach (var m in MonitorMetrics) key.SetValue(m.Key, m.Get());
    }

    /// <summary>
    /// 将自定义预设的当前字段值持久化到注册表子键。
    /// 内置预设不需要单独子键，直接跳过。
    /// </summary>
    static void SavePresetToRegistry(string presetKey) {
      if (IsBuiltInPreset(presetKey)) return;
      try {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey($@"Software\OmenSuperHub\{presetKey}")) {
          if (key == null) return;
          WritePresetFieldsToKey(key, fanTable);
        }
      } catch { }
    }
  }
}
