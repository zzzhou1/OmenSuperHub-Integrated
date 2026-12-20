using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;

namespace OmenSuperHub {
  // Pure native Win32 CCD / DisplayConfig probe for identifying which GPU
  // actively drives the laptop's internal panel (including NVIDIA Advanced Optimus MUX,
  // where the dGPU may expose the internal eDP panel as DISPLAYPORT_EXTERNAL while the
  // inactive iGPU path exposes the same monitor hardware ID / EDID as INTERNAL).
  internal static class DisplayRouteProbe {
    const uint QDC_ALL_PATHS = 0x00000001;
    const uint DISPLAYCONFIG_PATH_ACTIVE = 0x00000001;
    const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    const int DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME = 4;

    const uint OUTPUT_TECH_LVDS = 6;
    const uint OUTPUT_TECH_DISPLAYPORT_EXTERNAL = 10;
    const uint OUTPUT_TECH_DISPLAYPORT_EMBEDDED = 11;
    const uint OUTPUT_TECH_UDI_EMBEDDED = 13;
    const uint OUTPUT_TECH_INTERNAL = 0x80000000;
    const uint TARGET_FLAG_EDID_IDS_VALID = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    struct LUID {
      public uint LowPart;
      public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_RATIONAL {
      public uint Numerator;
      public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_PATH_SOURCE_INFO {
      public LUID adapterId;
      public uint id;
      public uint modeInfoIdx;
      public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_PATH_TARGET_INFO {
      public LUID adapterId;
      public uint id;
      public uint modeInfoIdx;
      public uint outputTechnology;
      public uint rotation;
      public uint scaling;
      public DISPLAYCONFIG_RATIONAL refreshRate;
      public uint scanLineOrdering;
      public int targetAvailable;
      public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_PATH_INFO {
      public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
      public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
      public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_MODE_INFO {
      public uint infoType;
      public uint id;
      public LUID adapterId;
      public uint d0, d1, d2, d3, d4, d5, d6, d7, d8, d9, d10, d11;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DISPLAYCONFIG_DEVICE_INFO_HEADER {
      public int type;
      public uint size;
      public LUID adapterId;
      public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAYCONFIG_ADAPTER_NAME {
      public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
      public string adapterDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAYCONFIG_TARGET_DEVICE_NAME {
      public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
      public uint flags;
      public uint outputTechnology;
      public ushort edidManufactureId;
      public ushort edidProductCodeId;
      public uint connectorInstance;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
      public string monitorFriendlyDeviceName;
      [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
      public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(
      uint flags,
      ref uint numPathArrayElements,
      [Out] DISPLAYCONFIG_PATH_INFO[] pathInfoArray,
      ref uint numModeInfoArrayElements,
      [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
      IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_ADAPTER_NAME requestPacket);

    [DllImport("user32.dll")]
    static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    sealed class TargetIdentity {
      internal string FriendlyName;
      internal string MonitorModelId;
      internal uint EdidKey;
      internal bool HasEdid;
    }

    sealed class MatchedRoute {
      internal DISPLAYCONFIG_PATH_INFO Path;
      internal TargetIdentity Target;
      internal string GpuName;
      internal DisplayRouteKind Kind;
      internal int Priority;
      internal bool MatchedViaMux;
    }

    static bool IsInternalTechnology(uint tech) {
      return tech == OUTPUT_TECH_INTERNAL
        || tech == OUTPUT_TECH_DISPLAYPORT_EMBEDDED
        || tech == OUTPUT_TECH_LVDS
        || tech == OUTPUT_TECH_UDI_EMBEDDED;
    }

    static string TechLabel(uint tech, bool matchedViaMux) {
      if (matchedViaMux) return tech == OUTPUT_TECH_DISPLAYPORT_EXTERNAL ? "eDP MUX 直连" : "MUX 内置屏直连";
      if (tech == OUTPUT_TECH_DISPLAYPORT_EMBEDDED) return "eDP 内置屏";
      if (tech == OUTPUT_TECH_LVDS) return "LVDS 内置屏";
      if (tech == OUTPUT_TECH_UDI_EMBEDDED) return "嵌入式内置屏";
      if (tech == OUTPUT_TECH_INTERNAL) return "内部显示通路";
      return "内置屏";
    }

    static string ExtractMonitorModelId(string monitorDevicePath) {
      // Format: \\?\DISPLAY#BOE0CD1#5&26dd9ee8&0&UID4353#{e6f07b5f-...}
      if (string.IsNullOrEmpty(monitorDevicePath)) return null;
      string upper = monitorDevicePath.ToUpperInvariant();
      int idx = upper.IndexOf("DISPLAY#", StringComparison.Ordinal);
      if (idx < 0) return null;
      int start = idx + 8;
      int end = upper.IndexOf('#', start);
      if (end <= start) return null;
      string model = upper.Substring(start, end - start).Trim();
      return model.Length > 0 ? model : null;
    }

    static bool TryGetAdapterPath(LUID adapterId, out string devicePath) {
      devicePath = null;
      var req = new DISPLAYCONFIG_ADAPTER_NAME();
      req.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME;
      req.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_ADAPTER_NAME));
      req.header.adapterId = adapterId;
      if (DisplayConfigGetDeviceInfo(ref req) != 0) return false;
      devicePath = req.adapterDevicePath ?? "";
      return devicePath.Length > 0;
    }

    static TargetIdentity TryGetTargetIdentity(LUID adapterId, uint targetId) {
      var req = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
      req.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
      req.header.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_TARGET_DEVICE_NAME));
      req.header.adapterId = adapterId;
      req.header.id = targetId;
      if (DisplayConfigGetDeviceInfo(ref req) != 0) return null;
      bool hasEdid = (req.flags & TARGET_FLAG_EDID_IDS_VALID) != 0
        && (req.edidManufactureId != 0 || req.edidProductCodeId != 0);
      return new TargetIdentity {
        FriendlyName = string.IsNullOrWhiteSpace(req.monitorFriendlyDeviceName) ? null : req.monitorFriendlyDeviceName.Trim(),
        MonitorModelId = ExtractMonitorModelId(req.monitorDevicePath),
        HasEdid = hasEdid,
        EdidKey = hasEdid ? (((uint)req.edidManufactureId << 16) | req.edidProductCodeId) : 0u
      };
    }

    static Dictionary<string, string> QueryDisplayAdapterNames() {
      var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      try {
        using (var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_VideoController"))
        using (var results = searcher.Get()) {
          foreach (ManagementObject obj in results) {
            using (obj) {
              string name = obj["Name"]?.ToString();
              string pnp = obj["PNPDeviceID"]?.ToString();
              if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(pnp)) continue;
              string token = ExtractVenDev(pnp);
              if (!string.IsNullOrEmpty(token) && !map.ContainsKey(token))
                map[token] = name.Trim();
            }
          }
        }
      } catch { }
      return map;
    }

    static string ExtractVenDev(string path) {
      if (string.IsNullOrEmpty(path)) return null;
      string upper = path.ToUpperInvariant();
      int venIdx = upper.IndexOf("VEN_", StringComparison.Ordinal);
      if (venIdx < 0 || venIdx + 8 > upper.Length) return null;
      int devIdx = upper.IndexOf("DEV_", venIdx, StringComparison.Ordinal);
      if (devIdx < 0 || devIdx + 8 > upper.Length) return null;
      return upper.Substring(venIdx, 8) + "&" + upper.Substring(devIdx, 8);
    }

    static DisplayRouteKind ClassifyVendor(string adapterPath, string gpuName) {
      string p = (adapterPath ?? "").ToUpperInvariant();
      string n = (gpuName ?? "").ToUpperInvariant();
      if (p.Contains("VEN_10DE") || n.Contains("NVIDIA")) return DisplayRouteKind.Discrete;
      if (p.Contains("VEN_8086") || n.Contains("INTEL")) return DisplayRouteKind.Integrated;
      if (p.Contains("VEN_1002") || n.Contains("AMD") || n.Contains("RADEON")) {
        if (n.Contains("RADEON(TM) GRAPHICS") || n.Contains("780M") || n.Contains("680M") || n.Contains("880M") || n.Contains("890M"))
          return DisplayRouteKind.Integrated;
        return DisplayRouteKind.Unknown;
      }
      return DisplayRouteKind.Unknown;
    }

    internal static DisplayRouteSnapshot ProbeInternalPanel() {
      string now = DateTime.Now.ToString("HH:mm:ss");
      try {
        DISPLAYCONFIG_PATH_INFO[] allPaths = null;
        for (int attempt = 0; attempt < 3; attempt++) {
          uint pathCount, modeCount;
          int szErr = GetDisplayConfigBufferSizes(QDC_ALL_PATHS, out pathCount, out modeCount);
          if (szErr != 0 || pathCount == 0) {
            return new DisplayRouteSnapshot {
              Ok = false, Kind = DisplayRouteKind.Unknown,
              GpuName = "—", Summary = "暂无法确认",
              Detail = $"QueryDisplayConfig 缓冲查询失败（错误 {szErr}）",
              UpdatedAt = now
            };
          }
          var pArr = new DISPLAYCONFIG_PATH_INFO[pathCount];
          var mArr = new DISPLAYCONFIG_MODE_INFO[modeCount];
          int qErr = QueryDisplayConfig(QDC_ALL_PATHS, ref pathCount, pArr, ref modeCount, mArr, IntPtr.Zero);
          if (qErr == 122) continue; // ERROR_INSUFFICIENT_BUFFER
          if (qErr != 0) {
            return new DisplayRouteSnapshot {
              Ok = false, Kind = DisplayRouteKind.Unknown,
              GpuName = "—", Summary = "暂无法确认",
              Detail = $"显示路径读取失败（错误 {qErr}）",
              UpdatedAt = now
            };
          }
          if (pathCount < pArr.Length) Array.Resize(ref pArr, (int)pathCount);
          allPaths = pArr;
          break;
        }

        if (allPaths == null) {
          return new DisplayRouteSnapshot {
            Ok = false, Kind = DisplayRouteKind.Unknown,
            GpuName = "—", Summary = "暂无法确认",
            Detail = "显示拓扑持续变动，读取缓冲重试耗尽",
            UpdatedAt = now
          };
        }

        if (allPaths.Length == 0) {
          return new DisplayRouteSnapshot {
            Ok = true, Kind = DisplayRouteKind.PanelInactive,
            GpuName = "—", Summary = "内置屏未启用",
            Detail = "未检测到活动显示输出路径",
            UpdatedAt = now
          };
        }

        // Pass 1: Collect internal panel hardware IDs & EDIDs across ALL paths (including inactive iGPU INTERNAL standby path).
        var internalModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var internalEdids = new HashSet<uint>();
        var targetCache = new Dictionary<string, TargetIdentity>();
        var activePaths = new List<DISPLAYCONFIG_PATH_INFO>();
        var seenActiveTargets = new HashSet<string>();

        Func<LUID, uint, TargetIdentity> getTargetCached = (aid, tid) => {
          string key = aid.HighPart + ":" + aid.LowPart + ":" + tid;
          if (!targetCache.TryGetValue(key, out var info)) {
            info = TryGetTargetIdentity(aid, tid);
            targetCache[key] = info;
          }
          return info;
        };

        for (int i = 0; i < allPaths.Length; i++) {
          var p = allPaths[i];
          bool isActive = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
          if (IsInternalTechnology(p.targetInfo.outputTechnology)) {
            var ti = getTargetCached(p.targetInfo.adapterId, p.targetInfo.id);
            if (ti != null) {
              if (!string.IsNullOrEmpty(ti.MonitorModelId)) internalModels.Add(ti.MonitorModelId);
              if (ti.HasEdid) internalEdids.Add(ti.EdidKey);
            }
          }
          if (isActive) {
            string tKey = p.targetInfo.adapterId.HighPart + ":" + p.targetInfo.adapterId.LowPart + ":" + p.targetInfo.id;
            if (seenActiveTargets.Add(tKey)) activePaths.Add(p);
          }
        }

        if (activePaths.Count == 0) {
          return new DisplayRouteSnapshot {
            Ok = true, Kind = DisplayRouteKind.PanelInactive,
            GpuName = "—", Summary = "内置屏未启用",
            Detail = "当前没有处于活动状态的显示路径",
            UpdatedAt = now
          };
        }

        // Pass 2: Match active paths driving the internal panel (direct eDP/LVDS/INTERNAL, or MUX-matched hardware ID / EDID).
        var adapterNames = QueryDisplayAdapterNames();
        var matches = new List<MatchedRoute>();

        foreach (var p in activePaths) {
          if (p.targetInfo.targetAvailable == 0) continue;
          uint tech = p.targetInfo.outputTechnology;
          var ti = getTargetCached(p.targetInfo.adapterId, p.targetInfo.id);
          bool directInternal = IsInternalTechnology(tech);
          bool muxMatched = !directInternal && ti != null
            && ((!string.IsNullOrEmpty(ti.MonitorModelId) && internalModels.Contains(ti.MonitorModelId))
                || (ti.HasEdid && internalEdids.Contains(ti.EdidKey)));

          if (!directInternal && !muxMatched) continue;

          if (!TryGetAdapterPath(p.targetInfo.adapterId, out string adapterPath)) continue;
          string venDev = ExtractVenDev(adapterPath);
          string friendlyGpu = (venDev != null && adapterNames.TryGetValue(venDev, out string found)) ? found : null;
          var kind = ClassifyVendor(adapterPath, friendlyGpu);
          if (string.IsNullOrEmpty(friendlyGpu)) {
            friendlyGpu = kind == DisplayRouteKind.Discrete ? "NVIDIA 独立显卡"
              : kind == DisplayRouteKind.Integrated ? "Intel 集成显卡" : (venDev ?? "未知显示适配器");
          }

          int prio = muxMatched || tech == OUTPUT_TECH_DISPLAYPORT_EMBEDDED || tech == OUTPUT_TECH_LVDS || tech == OUTPUT_TECH_UDI_EMBEDDED ? 3 : 2;
          matches.Add(new MatchedRoute {
            Path = p, Target = ti, GpuName = friendlyGpu, Kind = kind, Priority = prio, MatchedViaMux = muxMatched
          });
        }

        if (matches.Count == 0) {
          if (internalModels.Count == 0 && internalEdids.Count == 0) {
            return new DisplayRouteSnapshot {
              Ok = true, Kind = DisplayRouteKind.Unknown,
              GpuName = "—", Summary = "暂无法确认",
              Detail = $"当前有 {activePaths.Count} 条活动显示路径，但驱动未暴露内置屏标识",
              UpdatedAt = now
            };
          }
          return new DisplayRouteSnapshot {
            Ok = true, Kind = DisplayRouteKind.PanelInactive,
            GpuName = "仅外接显示器输出", Summary = "内置屏未启用",
            Detail = $"当前有 {activePaths.Count} 条外接活动显示路径，笔记本内置屏未点亮",
            UpdatedAt = now
          };
        }

        int topPrio = 0;
        foreach (var m in matches) if (m.Priority > topPrio) topPrio = m.Priority;
        var top = matches.FindAll(m => m.Priority == topPrio);

        var distinctAdapters = new HashSet<string>();
        var distinctKinds = new HashSet<DisplayRouteKind>();
        foreach (var m in top) {
          distinctKinds.Add(m.Kind);
          distinctAdapters.Add(m.Path.targetInfo.adapterId.HighPart + ":" + m.Path.targetInfo.adapterId.LowPart);
        }
        if (distinctKinds.Count > 1 || distinctAdapters.Count > 1) {
          return new DisplayRouteSnapshot {
            Ok = true, Kind = DisplayRouteKind.Unknown,
            GpuName = "多个内置输出路径", Summary = "暂无法确认",
            Detail = "同时检测到多个不同适配器驱动内置屏路径，请以 NVIDIA 显示模式面板为准",
            UpdatedAt = now
          };
        }

        var chosen = top[0];
        string hz = chosen.Path.targetInfo.refreshRate.Denominator > 0
          ? $"{(int)Math.Round((double)chosen.Path.targetInfo.refreshRate.Numerator / chosen.Path.targetInfo.refreshRate.Denominator)} Hz"
          : "";
        string panelTag = chosen.Target?.FriendlyName ?? chosen.Target?.MonitorModelId;

        var detailParts = new List<string>();
        detailParts.Add(TechLabel(chosen.Path.targetInfo.outputTechnology, chosen.MatchedViaMux));
        if (!string.IsNullOrEmpty(panelTag)) detailParts.Add(panelTag);
        if (!string.IsNullOrEmpty(hz)) detailParts.Add(hz);

        string summary = chosen.Kind == DisplayRouteKind.Discrete ? "独显直出"
          : chosen.Kind == DisplayRouteKind.Integrated ? "集显输出（混合）" : "暂无法确认";

        return new DisplayRouteSnapshot {
          Ok = true,
          Kind = chosen.Kind,
          GpuName = chosen.GpuName,
          Summary = summary,
          Detail = string.Join(" · ", detailParts),
          UpdatedAt = now
        };
      } catch (Exception ex) {
        return new DisplayRouteSnapshot {
          Ok = false, Kind = DisplayRouteKind.Unknown,
          GpuName = "—", Summary = "暂无法确认",
          Detail = ex.Message,
          UpdatedAt = now
        };
      }
    }
  }
}
