using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using static OmenSuperHub.OmenHardware;

namespace OmenSuperHub {
  static partial class Program {
    static readonly SemaphoreSlim sensorDiagGate = new SemaphoreSlim(1, 1);
    static readonly SemaphoreSlim gpuAppsDiagGate = new SemaphoreSlim(1, 1);
    static readonly SemaphoreSlim displayRouteGate = new SemaphoreSlim(1, 1);
    static readonly SemaphoreSlim deviceInfoGate = new SemaphoreSlim(1, 1);

    sealed class ReadOnlyProcResult {
      internal bool Started;
      internal bool TimedOut;
      internal bool Cancelled;
      internal int ExitCode = -1;
      internal string Output = "";
      internal string Error = "";
    }

    static string ResolveNvidiaSmiPath() {
      string sys = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
      if (File.Exists(sys)) return sys;
      string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
      if (File.Exists(pf)) return pf;
      return "nvidia-smi.exe";
    }

    static void ObserveFaults(Task task) {
      task?.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }

    // Independent read-only async process executor: parallel stdout/stderr reading,
    // end-to-end timeout covering BOTH process exit and stream EOF, and clean cancellation.
    static async Task<ReadOnlyProcResult> RunReadOnlyProcessAsync(string fileName, string arguments, int timeoutMs, CancellationToken ct) {
      if (ct.IsCancellationRequested)
        return new ReadOnlyProcResult { Cancelled = true, Error = "已取消" };

      var psi = new ProcessStartInfo {
        FileName = fileName,
        Arguments = arguments,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
        WindowStyle = ProcessWindowStyle.Hidden
      };

      Process proc = null;
      try {
        proc = new Process { StartInfo = psi };
        if (!proc.Start()) {
          try { proc.Dispose(); } catch { }
          return new ReadOnlyProcResult { Error = "无法启动查询进程" };
        }
      } catch (Exception ex) {
        try { proc?.Dispose(); } catch { }
        return new ReadOnlyProcResult { Error = ex.Message };
      }

      using (proc) {
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        ObserveFaults(stdoutTask);
        ObserveFaults(stderrTask);

        var exitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.EnableRaisingEvents = true;
        proc.Exited += (s, e) => exitTcs.TrySetResult(true);
        if (proc.HasExited) exitTcs.TrySetResult(true);

        var allDone = Task.WhenAll(exitTcs.Task, stdoutTask, stderrTask);
        var abortTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using (var timeoutCts = new CancellationTokenSource(timeoutMs))
        using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
        using (linked.Token.Register(() => {
          try { if (!proc.HasExited) proc.Kill(); } catch { }
          try { proc.StandardOutput.Close(); } catch { }
          try { proc.StandardError.Close(); } catch { }
          abortTcs.TrySetResult(true);
        })) {
          var winner = await Task.WhenAny(allDone, abortTcs.Task).ConfigureAwait(false);
          if (winner != allDone || ct.IsCancellationRequested || timeoutCts.IsCancellationRequested) {
            bool cancelled = ct.IsCancellationRequested;
            bool timedOut = !cancelled && timeoutCts.IsCancellationRequested;
            try { if (!proc.HasExited) proc.Kill(); } catch { }
            try { proc.StandardOutput.Close(); } catch { }
            try { proc.StandardError.Close(); } catch { }
            return new ReadOnlyProcResult {
              Started = true,
              Cancelled = cancelled,
              TimedOut = timedOut,
              Error = cancelled ? "已取消" : "查询超时"
            };
          }

          string stdout = stdoutTask.Status == TaskStatus.RanToCompletion ? (stdoutTask.Result ?? "") : "";
          string stderr = stderrTask.Status == TaskStatus.RanToCompletion ? (stderrTask.Result ?? "") : "";
          int code = -1;
          try { code = proc.ExitCode; } catch { }

          return new ReadOnlyProcResult {
            Started = true,
            ExitCode = code,
            Output = stdout,
            Error = stderr
          };
        }
      }
    }

    static async Task<string> ReadGpuPowerLimitTextAsync(CancellationToken ct) {
      if (!hasNVIDIAGpu) return "无独立显卡";
      var res = await RunReadOnlyProcessAsync(ResolveNvidiaSmiPath(), "-q -d POWER", 5000, ct).ConfigureAwait(false);
      if (res.Cancelled) return "—";
      if (!res.Started || res.TimedOut || res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Output))
        return "读取失败";
      var curMatch = Regex.Match(res.Output, @"Current Power Limit\s+:\s+([\d.]+)\s+W");
      var maxMatch = Regex.Match(res.Output, @"Max Power Limit\s+:\s+([\d.]+)\s+W");
      if (curMatch.Success && maxMatch.Success
        && float.TryParse(curMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float cur)
        && float.TryParse(maxMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float max)) {
        return $"{cur:F0} W / {max:F0} W";
      }
      return "暂不支持";
    }

    static async Task<SensorSnapshot> ReadSensorsDiagnosticsAsync(CancellationToken ct) {
      bool entered = false;
      try {
        await sensorDiagGate.WaitAsync(ct).ConfigureAwait(false);
        entered = true;
        ct.ThrowIfCancellationRequested();
        var gpuPowerTask = ReadGpuPowerLimitTextAsync(ct);
        var temps = await Task.Run(() => new[] {
          GetSensorTemperature(0),
          GetSensorTemperature(1),
          GetSensorTemperature(2),
          GetSensorTemperature(3)
        }, ct).ConfigureAwait(false);
        string gpuLimit = await gpuPowerTask.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new SensorSnapshot {
          Ok = true,
          UpdatedAt = DateTime.Now.ToString("HH:mm:ss"),
          IrTemp = FormatSensorTemperature(temps[0]),
          AmbientTemp = FormatSensorTemperature(temps[1]),
          PchTemp = FormatSensorTemperature(temps[2]),
          VrTemp = FormatSensorTemperature(temps[3]),
          GpuPowerLimit = gpuLimit
        };
      } catch (OperationCanceledException) {
        return new SensorSnapshot { Ok = false, Error = "已取消" };
      } catch (Exception ex) {
        return new SensorSnapshot { Ok = false, Error = "传感器读取失败：" + ex.Message };
      } finally {
        if (entered) sensorDiagGate.Release();
      }
    }

    static async Task<GpuAppsSnapshot> ReadGpuAppsDiagnosticsAsync(CancellationToken ct) {
      if (!hasNVIDIAGpu) {
        return new GpuAppsSnapshot {
          Ok = false,
          Error = "当前未检测到 NVIDIA 独立显卡。",
          UpdatedAt = DateTime.Now.ToString("HH:mm:ss")
        };
      }
      bool entered = false;
      try {
        await gpuAppsDiagGate.WaitAsync(ct).ConfigureAwait(false);
        entered = true;
        ct.ThrowIfCancellationRequested();
        var res = await RunReadOnlyProcessAsync(
          ResolveNvidiaSmiPath(),
          "--query-compute-apps=pid,process_name --format=csv,noheader",
          5000, ct).ConfigureAwait(false);
        if (res.Cancelled) return new GpuAppsSnapshot { Ok = false, Error = "已取消" };
        if (!res.Started || res.TimedOut || res.ExitCode != 0) {
          string err = !string.IsNullOrWhiteSpace(res.Error) ? res.Error.Trim() : "无法连接 NVIDIA 驱动查询接口";
          return new GpuAppsSnapshot {
            Ok = false,
            Error = res.TimedOut ? "查询独显进程超时，请稍后重试。" : err,
            UpdatedAt = DateTime.Now.ToString("HH:mm:ss")
          };
        }

        var list = new List<GpuAppEntry>();
        var seenPid = new HashSet<int>();
        string[] lines = (res.Output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string line in lines) {
          int comma = line.IndexOf(',');
          if (comma <= 0) continue;
          string pidText = line.Substring(0, comma).Trim();
          string rawPath = line.Substring(comma + 1).Trim();
          if (!int.TryParse(pidText, out int pid) || !seenPid.Add(pid)) continue;
          string displayName;
          if (string.IsNullOrWhiteSpace(rawPath) || rawPath.IndexOf("Insufficient Permissions", StringComparison.OrdinalIgnoreCase) >= 0) {
            displayName = "受保护系统进程";
          } else {
            try { displayName = Path.GetFileName(rawPath); } catch { displayName = rawPath; }
            if (string.IsNullOrWhiteSpace(displayName)) displayName = rawPath;
          }
          list.Add(new GpuAppEntry {
            Pid = pid,
            Name = displayName,
            FullPath = rawPath
          });
        }

        list.Sort((a, b) => {
          int cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
          return cmp != 0 ? cmp : a.Pid.CompareTo(b.Pid);
        });

        return new GpuAppsSnapshot {
          Ok = true,
          UpdatedAt = DateTime.Now.ToString("HH:mm:ss"),
          SourceNote = "来源：nvidia-smi 驱动进程枚举（只读；部分驱动下可能不含全部图形句柄，结束进程保留在托盘右键）",
          Apps = list.ToArray()
        };
      } catch (OperationCanceledException) {
        return new GpuAppsSnapshot { Ok = false, Error = "已取消" };
      } catch (Exception ex) {
        return new GpuAppsSnapshot { Ok = false, Error = "独显进程查询失败：" + ex.Message };
      } finally {
        if (entered) gpuAppsDiagGate.Release();
      }
    }

    static async Task<DisplayRouteSnapshot> ReadDisplayRouteDiagnosticsAsync(CancellationToken ct) {
      bool entered = false;
      try {
        await displayRouteGate.WaitAsync(ct).ConfigureAwait(false);
        entered = true;
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() => DisplayRouteProbe.ProbeInternalPanel(), ct).ConfigureAwait(false);
      } catch (OperationCanceledException) {
        return new DisplayRouteSnapshot { Ok = false, Kind = DisplayRouteKind.Unknown, Summary = "已取消" };
      } catch (Exception ex) {
        return new DisplayRouteSnapshot {
          Ok = false,
          Kind = DisplayRouteKind.Unknown,
          Summary = "暂无法确认",
          Detail = ex.Message,
          UpdatedAt = DateTime.Now.ToString("HH:mm:ss")
        };
      } finally {
        if (entered) displayRouteGate.Release();
      }
    }

    static async Task<DeviceInfoSnapshot> ReadDeviceInfoDiagnosticsAsync(bool forceRefresh, CancellationToken ct) {
      if (!forceRefresh && cachedDeviceInfo != null) return cachedDeviceInfo;
      bool entered = false;
      try {
        await deviceInfoGate.WaitAsync(ct).ConfigureAwait(false);
        entered = true;
        if (!forceRefresh && cachedDeviceInfo != null) return cachedDeviceInfo;
        ct.ThrowIfCancellationRequested();

        if (cachedCpuModel == null || forceRefresh) {
          cachedCpuModel = await Task.Run(() => {
            try { return GetCpuModel(); } catch { return "未知"; }
          }, ct).ConfigureAwait(false);
        }

        if (hasNVIDIAGpu && (cachedGpuModel == null || forceRefresh)) {
          var smi = await RunReadOnlyProcessAsync(ResolveNvidiaSmiPath(), "-L", 4000, ct).ConfigureAwait(false);
          if (smi.Started && !smi.TimedOut && smi.ExitCode == 0 && !string.IsNullOrWhiteSpace(smi.Output)) {
            string line = smi.Output.Trim();
            int colon = line.IndexOf(':');
            if (colon >= 0) {
              string after = line.Substring(colon + 1).TrimStart();
              int paren = after.IndexOf('(');
              if (paren >= 0) after = after.Substring(0, paren).TrimEnd();
              if (!string.IsNullOrWhiteSpace(after)) cachedGpuModel = after;
            }
          }
          if (string.IsNullOrWhiteSpace(cachedGpuModel)) cachedGpuModel = "NVIDIA GPU";
        }

        if (cachedAdapterPower < 0 || forceRefresh) {
          cachedAdapterPower = await Task.Run(() => {
            try { return GetAdapterPower(); } catch { return 0; }
          }, ct).ConfigureAwait(false);
        }

        ct.ThrowIfCancellationRequested();
        cachedDeviceInfo = new DeviceInfoSnapshot {
          Model = string.IsNullOrEmpty(deviceDisplayName) ? "HP OMEN" : deviceDisplayName,
          CpuModel = cachedCpuModel ?? "未知",
          GpuModel = hasNVIDIAGpu ? (cachedGpuModel ?? "NVIDIA GPU") : "集成显卡",
          BiosVersion = string.IsNullOrEmpty(biosVersion) ? "未知" : biosVersion,
          AdapterPower = cachedAdapterPower > 0 ? $"{cachedAdapterPower} W" : "未知",
          CpuTjMax = maxCPUTemp.HasValue ? $"{maxCPUTemp.Value} °C" : "—",
          GpuTjMax = maxGPUTemp.HasValue ? $"{maxGPUTemp.Value} °C" : "—",
          PawnIoState = string.IsNullOrEmpty(pawnIOState) ? "—" : pawnIOState
        };
        return cachedDeviceInfo;
      } catch (OperationCanceledException) {
        return cachedDeviceInfo ?? new DeviceInfoSnapshot();
      } finally {
        if (entered) deviceInfoGate.Release();
      }
    }
  }
}
