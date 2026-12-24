using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace OmenSuperHub {
  internal enum GpuTelemetryState {
    Unknown = 0,
    Active = 1,
    Sleeping = 2,
    Disabled = 3
  }

  // Construct once per sample. Published instances are shared, never edited.
  internal sealed class MonitorSample {
    internal double? CpuTemp, GpuTemp, CpuPower, GpuPower, FanRpm, CpuClock, GpuClock;
    internal double? RawCpuTemp, RawGpuTemp;
    internal int? Ram;
    internal double Ts;
    internal string Preset;
    internal bool HasHardwareFrame;
    internal GpuTelemetryState GpuState;

    internal static double Now { get { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0; } }

    internal static double? Positive(double value, int max) {
      return value > 0 && value <= max ? (double?)value : null;
    }

    // Use the original hwmonitor channel. Never write parsed data back to the controller.
    internal sealed class Frame {
      internal static readonly Frame Empty = new Frame();
      internal double? Cpu, Gpu, CpuW, GpuW, CpuMHz, GpuMHz;
      internal bool GotGpu;
      internal GpuTelemetryState GpuState;
      internal long Received;
      static double? Read(string s, int max) {
        double n;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n)
          ? Positive(n, max) : null;
      }

      static bool TryParseGpuState(string s, out GpuTelemetryState state) {
        state = GpuTelemetryState.Unknown;
        if (s == null || s.Length != 1) return false;
        switch (s[0]) {
          case '0': state = GpuTelemetryState.Unknown; return true;
          case '1': state = GpuTelemetryState.Active; return true;
          case '2': state = GpuTelemetryState.Sleeping; return true;
          case '3': state = GpuTelemetryState.Disabled; return true;
          default: return false;
        }
      }

      internal static Frame Parse(string[] fields, long ticks) {
        if (fields == null || (fields.Length != 5 && fields.Length != 7 && fields.Length != 8)
            || (fields[4] != "0" && fields[4] != "1")) return null;
        bool gotGpu = fields[4] == "1";
        GpuTelemetryState gpuState = gotGpu ? GpuTelemetryState.Active : GpuTelemetryState.Unknown;
        if (fields.Length == 8 && !TryParseGpuState(fields[7], out gpuState)) return null;
        var f = new Frame {
          Cpu = Read(fields[0], 125), CpuW = Read(fields[1], 400),
          Gpu = Read(fields[2], 125), GpuW = gotGpu ? Read(fields[3], 400) : null,
          GotGpu = gotGpu,
          GpuState = gpuState,
          CpuMHz = fields.Length >= 7 ? Read(fields[5], 10000) : null,
          GpuMHz = fields.Length >= 7 ? Read(fields[6], 10000) : null,
          Received = ticks
        };
        if (f.Cpu == null && f.Gpu == null && f.CpuW == null && f.GpuW == null
            && f.GpuState != GpuTelemetryState.Sleeping && f.GpuState != GpuTelemetryState.Disabled)
          return null;
        return f;
      }

      internal static Frame ParseLine(string line, long ticks) {
        if (string.IsNullOrEmpty(line)) return null;
        int len = line.Length;
        int c0 = line.IndexOf(';'); if (c0 < 0) return null;
        int c1 = line.IndexOf(';', c0 + 1); if (c1 < 0) return null;
        int c2 = line.IndexOf(';', c1 + 1); if (c2 < 0) return null;
        int c3 = line.IndexOf(';', c2 + 1); if (c3 < 0) return null;
        int c4 = line.IndexOf(';', c3 + 1);
        int gLen = (c4 < 0 ? len : c4) - (c3 + 1);
        if (gLen != 1) return null;
        char gFlag = line[c3 + 1];
        if (gFlag != '0' && gFlag != '1') return null;

        int c5 = -1, c6 = -1;
        GpuTelemetryState gpuState = gFlag == '1' ? GpuTelemetryState.Active : GpuTelemetryState.Unknown;
        if (c4 >= 0) {
          c5 = line.IndexOf(';', c4 + 1);
          if (c5 < 0) return null;
          c6 = line.IndexOf(';', c5 + 1);
          if (c6 >= 0) {
            if (line.IndexOf(';', c6 + 1) >= 0) return null;
            int sLen = len - (c6 + 1);
            if (sLen != 1) return null;
            switch (line[c6 + 1]) {
              case '0': gpuState = GpuTelemetryState.Unknown; break;
              case '1': gpuState = GpuTelemetryState.Active; break;
              case '2': gpuState = GpuTelemetryState.Sleeping; break;
              case '3': gpuState = GpuTelemetryState.Disabled; break;
              default: return null;
            }
          }
        }
        int gpuClockEnd = c6 >= 0 ? c6 : len;
        var f = new Frame {
          Cpu = ReadSlice(line, 0, c0, 125),
          CpuW = ReadSlice(line, c0 + 1, c1 - c0 - 1, 400),
          Gpu = ReadSlice(line, c1 + 1, c2 - c1 - 1, 125),
          GpuW = gFlag == '1' ? ReadSlice(line, c2 + 1, c3 - c2 - 1, 400) : null,
          GotGpu = gFlag == '1',
          GpuState = gpuState,
          CpuMHz = c4 >= 0 ? ReadSlice(line, c4 + 1, c5 - c4 - 1, 10000) : null,
          GpuMHz = c4 >= 0 ? ReadSlice(line, c5 + 1, gpuClockEnd - c5 - 1, 10000) : null,
          Received = ticks
        };
        if (f.Cpu == null && f.Gpu == null && f.CpuW == null && f.GpuW == null
            && f.GpuState != GpuTelemetryState.Sleeping && f.GpuState != GpuTelemetryState.Disabled)
          return null;
        return f;
      }

      static double? ReadSlice(string s, int start, int count, int max) {
        int end = start + count;
        while (start < end && char.IsWhiteSpace(s[start])) start++;
        while (end > start && char.IsWhiteSpace(s[end - 1])) end--;
        if (start >= end) return null;
        int i = start;
        bool neg = false;
        if (s[i] == '-') { neg = true; i++; }
        else if (s[i] == '+') i++;
        if (i >= end) return null;
        long ip = 0; int id = 0;
        while (i < end) {
          int d = s[i] - '0';
          if ((uint)d > 9u) break;
          if (id < 12) ip = ip * 10 + d; else return Read(s.Substring(start, end - start), max);
          id++; i++;
        }
        long fp = 0; int fd = 0;
        if (i < end && s[i] == '.') {
          i++;
          while (i < end) {
            int d = s[i] - '0';
            if ((uint)d > 9u) break;
            if (fd < 6) { fp = fp * 10 + d; fd++; } else return Read(s.Substring(start, end - start), max);
            i++;
          }
        }
        if (i != end || (id == 0 && fd == 0)) return Read(s.Substring(start, end - start), max);
        double val = ip;
        if (fd > 0) {
          double scale = 1.0;
          for (int k = 0; k < fd; k++) scale *= 0.1;
          val += fp * scale;
        }
        return Positive(neg ? -val : val, max);
      }
    }

    private const uint MemoryStatusSize = 64;

    internal static MonitorSample Create(Frame frame, long ticks, string preset,
        bool cpu, bool gpu, double? displayCpu, double? displayGpu, double? fan,
        Func<double?> fallback, int? ram) {
      bool fresh = frame != null && ticks - frame.Received <= 5000;
      if (!fresh) frame = Frame.Empty;
      var gpuState = !gpu ? GpuTelemetryState.Disabled : (fresh ? frame.GpuState : GpuTelemetryState.Unknown);
      var s = new MonitorSample {
        Ts = Now, Preset = preset, Ram = ram, FanRpm = fan,
        HasHardwareFrame = fresh, GpuState = gpuState
      };
      if (cpu && fresh) {
        s.RawCpuTemp = frame.Cpu;
        if (frame.Cpu.HasValue) s.CpuTemp = Math.Round(displayCpu ?? frame.Cpu.Value);
        s.CpuPower = frame.CpuW;
        s.CpuClock = frame.CpuMHz;
      }
      if (gpu && fresh && gpuState != GpuTelemetryState.Sleeping && gpuState != GpuTelemetryState.Disabled) {
        s.RawGpuTemp = frame.Gpu;
        if (frame.Gpu.HasValue) s.GpuTemp = Math.Round(displayGpu ?? frame.Gpu.Value);
        bool allowNvmlFallback = gpuState == GpuTelemetryState.Active || frame.Gpu.HasValue;
        s.GpuPower = frame.GpuW ?? (allowNvmlFallback ? fallback?.Invoke() : null);
        s.GpuClock = frame.GpuMHz;
      }
      return s;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus {
      public uint Length, Load;
      public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus data);
    // No static field initializers on MonitorSample (keeps zero .cctor for reflection Activator.CreateInstance compatibility).
    static double cachedTotalMemGb;
    internal static int? MemoryLoad() {
      var data = new MemoryStatus { Length = MemoryStatusSize };
      return GlobalMemoryStatusEx(ref data) ? (int?)data.Load : null;
    }
    internal static double? TotalMemoryGb() {
      double cached = System.Threading.Volatile.Read(ref cachedTotalMemGb);
      if (cached > 0) return cached;
      var data = new MemoryStatus { Length = MemoryStatusSize };
      if (GlobalMemoryStatusEx(ref data) && data.TotalPhys > 0) {
        double gb = data.TotalPhys / (1024.0 * 1024.0 * 1024.0);
        System.Threading.Volatile.Write(ref cachedTotalMemGb, gb);
        return gb;
      }
      return null;
    }
  }

  // Only used if OSH reports no valid GPU package power. No driver settings are changed.
  internal sealed class MonitorNvml : IDisposable {
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlInit_v2();
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr handle);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlDeviceGetPowerUsage(IntPtr handle, out uint mw);
    [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int nvmlShutdown();
    bool initialized, disposed;
    int resetPending;
    IntPtr device;
    DateTime retry;
    internal void Reset() {
      System.Threading.Interlocked.Exchange(ref resetPending, 1);
    }
    internal double? Read() {
      if (disposed) return null;
      if (System.Threading.Interlocked.Exchange(ref resetPending, 0) != 0) {
        device = IntPtr.Zero;
        retry = DateTime.MinValue;
      }
      if (DateTime.UtcNow < retry) return null;
      try {
        if (!initialized) initialized = nvmlInit_v2() == 0;
        uint mw;
        if (initialized && (device != IntPtr.Zero || nvmlDeviceGetHandleByIndex_v2(0, out device) == 0)
            && nvmlDeviceGetPowerUsage(device, out mw) == 0)
          return MonitorSample.Positive(mw / 1000.0, 400);
      } catch (Exception) { }
      device = IntPtr.Zero;
      retry = DateTime.UtcNow.AddMinutes(1);
      return null;
    }
    public void Dispose() {
      disposed = true;
      if (initialized) {
        try { nvmlShutdown(); } catch (Exception) { }
        initialized = false;
      }
    }
  }
}
