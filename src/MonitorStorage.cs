using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OmenSuperHub {
  internal sealed class MonitorStorage : IDisposable {
    private const string Header = "ts,preset,cpu_temp,gpu_temp,cpu_power,gpu_power,fan_rpm," +
      "cpu_clock,gpu_clock,raw_cpu_temp,raw_gpu_temp";
    private const string DateFormat = "yyyy-MM-dd";
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private static readonly byte[] HeaderBytes = Utf8.GetBytes(Header);
    private static readonly int Pid = System.Diagnostics.Process.GetCurrentProcess().Id;
    private static long tempSeq;

    private readonly string root;
    private readonly string metricsPath;
    private readonly string historyDir;
    private readonly string[] rootAncestors;
    private readonly StringBuilder jsonBuf = new StringBuilder(224);
    private readonly StringBuilder csvBuf = new StringBuilder(160);
    private readonly byte[] headerReadBuf = new byte[HeaderBytes.Length + 2];
    private readonly Queue<MonitorSample> pending = new Queue<MonitorSample>();
    private readonly Thread writer;
    private bool stopping;
    private bool rootCreated;
    private bool historyCreated;
    private volatile string lastError;
    private DateTime cleanedDay;
    private DateTime cachedCsvDay;
    private string cachedCsvPath;
    private double? lastHistory;

    internal string LastError { get { return lastError; } }

    internal MonitorStorage(string rootDirectory) {
      root = Path.GetFullPath(rootDirectory);
      metricsPath = Path.Combine(root, "metrics.json");
      historyDir = Path.Combine(root, "history");
      var list = new List<string>();
      for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
        list.Add(dir.FullName);
      rootAncestors = list.ToArray();
      writer = new Thread(Run) { Name = "Monitor storage", IsBackground = true };
      writer.Start();
    }

    internal void Publish(MonitorSample sample) {
      if (sample == null) return;
      lock (pending) {
        if (stopping) return;
        // Keep recent readings if the disk stalls. Never hold this lock during I/O.
        if (pending.Count == 8) pending.Dequeue();
        pending.Enqueue(sample);
        Monitor.Pulse(pending);
      }
    }

    public void Dispose() {
      lock (pending) {
        if (stopping) return;
        stopping = true;
        Monitor.Pulse(pending);
      }
      if (!writer.Join(1500)) lastError = "Monitor storage flush timed out.";
    }

    private void Run() {
      while (true) {
        MonitorSample sample;
        lock (pending) {
          while (pending.Count == 0) {
            if (stopping) return;
            Monitor.Wait(pending);
          }
          sample = pending.Dequeue();
        }
        try {
          Write(sample);
        } catch (Exception ex) {
          lastError = ex.Message;
        }
      }
    }

    private static string Value(double? value, int limit, int digits, bool allowZero) {
      if (!value.HasValue || !(value >= 0 && value <= limit) || (!allowZero && value == 0))
        return null;
      if (digits < 0) return value.Value.ToString("R", Culture);
      return Math.Round(value.Value, digits).ToString(digits == 0 ? "0" : "0.0", Culture);
    }

    private static bool IsValidPreset(string preset) {
      if (preset == null || !preset.StartsWith("Preset", StringComparison.Ordinal)) return false;
      for (int i = 0; i < preset.Length; i++) {
        if (!char.IsLetterOrDigit(preset[i])) return false;
      }
      return true;
    }

    private void Write(MonitorSample sample) {
      double ts = Math.Round(sample.Ts, 3);
      if (!(ts >= 0 && ts < 253402300800d))
        throw new InvalidDataException("Invalid monitor timestamp.");
      DateTime day = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(ts * 1000))
        .LocalDateTime.Date;
      string stamp = ts.ToString("0.###", Culture);
      string cpu = Value(sample.CpuTemp, 125, 1, false), gpu = Value(sample.GpuTemp, 125, 1, false);
      string cpuPower = Value(sample.CpuPower, 400, 1, false), gpuPower = Value(sample.GpuPower, 400, 1, false);
      string cpuClock = Value(sample.CpuClock, 10000, 0, false), gpuClock = Value(sample.GpuClock, 10000, 0, false);
      string fan = Value(sample.FanRpm, 12000, 0, true);

      for (int i = 0; i < rootAncestors.Length; i++) RejectLink(rootAncestors[i]);
      if (!rootCreated || !Directory.Exists(root)) {
        Directory.CreateDirectory(root);
        rootCreated = true;
      }

      string error = null;
      try {
        jsonBuf.Clear();
        jsonBuf.Append("{\"ts\":").Append(stamp)
          .Append(",\"cpu_temp\":").Append(cpu ?? "null")
          .Append(",\"cpu_power\":").Append(cpuPower ?? "null")
          .Append(",\"gpu_temp\":").Append(gpu ?? "null")
          .Append(",\"gpu_power\":").Append(gpuPower ?? "null")
          .Append(",\"cpu_clock\":").Append(cpuClock ?? "null")
          .Append(",\"gpu_clock\":").Append(gpuClock ?? "null")
          .Append(",\"fan_rpm\":").Append(fan ?? "null").Append('}');
        WriteMetrics(jsonBuf.ToString());
      } catch (Exception ex) {
        // A consumer may briefly lock metrics.json. History must still advance.
        error = ex.Message;
      }

      if (!lastHistory.HasValue || ts < lastHistory || ts >= lastHistory + 4.8) {
        string preset = IsValidPreset(sample.Preset) ? sample.Preset : "Unknown";
        csvBuf.Clear();
        csvBuf.Append(stamp).Append(',').Append(preset).Append(',');
        if (cpu != null) csvBuf.Append(cpu);
        csvBuf.Append(',');
        if (gpu != null) csvBuf.Append(gpu);
        csvBuf.Append(',');
        if (cpuPower != null) csvBuf.Append(cpuPower);
        csvBuf.Append(',');
        if (gpuPower != null) csvBuf.Append(gpuPower);
        csvBuf.Append(',');
        if (fan != null) csvBuf.Append(fan);
        csvBuf.Append(',');
        if (cpuClock != null) csvBuf.Append(cpuClock);
        csvBuf.Append(',');
        if (gpuClock != null) csvBuf.Append(gpuClock);
        csvBuf.Append(',');
        string rawCpu = Value(sample.RawCpuTemp, 125, -1, false);
        if (rawCpu != null) csvBuf.Append(rawCpu);
        csvBuf.Append(',');
        string rawGpu = Value(sample.RawGpuTemp, 125, -1, false);
        if (rawGpu != null) csvBuf.Append(rawGpu);

        RejectLink(historyDir);
        if (!historyCreated || !Directory.Exists(historyDir)) {
          Directory.CreateDirectory(historyDir);
          historyCreated = true;
        }
        if (cachedCsvPath == null || day != cachedCsvDay) {
          cachedCsvDay = day;
          cachedCsvPath = Path.Combine(historyDir, day.ToString(DateFormat, Culture) + ".csv");
        }
        Append(cachedCsvPath, csvBuf.ToString());
        lastHistory = ts;
        if (day != cleanedDay) {
          Prune(historyDir, day);
          cleanedDay = day;
        }
      }
      lastError = error;
    }

    private static bool IsLink(string path) {
      try {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
      } catch (FileNotFoundException) {
        return false;
      } catch (DirectoryNotFoundException) {
        return false;
      }
    }

    private static void RejectLink(string path) {
      if (IsLink(path)) throw new IOException("Refusing linked monitor path: " + path);
    }

    // Keep the same-directory rename used by Python's os.replace. ReplaceFile
    // can leave a brief missing-path window for a concurrent wallpaper reader.
    private const uint MoveFileReplaceExisting = 1;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string source, string target, uint flags);

    private void WriteMetrics(string json) {
      WriteTextAtomic(metricsPath, json);
    }

    internal static void WriteTextAtomic(string path, string content) {
      RejectLink(path);
      string dir = Path.GetDirectoryName(path);
      long seq = Interlocked.Increment(ref tempSeq);
      string temp = Path.Combine(dir, ".osh_" + Pid.ToString(Culture) + "_" + seq.ToString("x", Culture) + ".tmp");
      bool created = false;
      try {
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
          created = true;
          byte[] bytes = Utf8.GetBytes(content);
          stream.Write(bytes, 0, bytes.Length);
        }
        int lastErr = 0;
        bool moved = false;
        for (int attempt = 0; attempt < 3; attempt++) {
          if (MoveFileEx(temp, path, MoveFileReplaceExisting)) {
            moved = true;
            break;
          }
          lastErr = Marshal.GetLastWin32Error();
          if ((lastErr != 32 && lastErr != 5) || attempt == 2) break;
          Thread.Sleep(10);
        }
        if (!moved)
          throw new IOException("Cannot publish " + Path.GetFileName(path), new System.ComponentModel.Win32Exception(lastErr));
        created = false;
      } finally {
        if (created) {
          try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
      }
    }

    private bool HasHeader(Stream stream) {
      int need = HeaderBytes.Length;
      int read = stream.Read(headerReadBuf, 0, need + 2);
      if (read < need) return false;
      for (int i = 0; i < need; i++)
        if (headerReadBuf[i] != HeaderBytes[i]) return false;
      if (read == need) return true;
      byte next = headerReadBuf[need];
      if (next == '\n') return true;
      if (next == '\r') return read == need + 1 || headerReadBuf[need + 1] == '\n';
      return false;
    }

    private void Append(string path, string row) {
      RejectLink(path);
      using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read)) {
        if (stream.Length == 0) {
          row = Header + "\r\n" + row;
        } else {
          if (!HasHeader(stream)) throw new InvalidDataException("Unexpected CSV header: " + path);
          stream.Seek(-1, SeekOrigin.End);
          if (stream.ReadByte() != '\n') row = "\r\n" + row;
        }
        byte[] bytes = Utf8.GetBytes(row + "\r\n");
        stream.Write(bytes, 0, bytes.Length);
      }
    }

    private void Prune(string history, DateTime day) {
      Exception failure = null;
      foreach (string path in Directory.EnumerateFiles(history, "????-??-??.csv")) {
        DateTime date;
        if (!DateTime.TryParseExact(Path.GetFileName(path), DateFormat + "'.csv'", Culture,
            DateTimeStyles.None, out date) || (day - date).Days < 7) continue;
        try {
          if (IsLink(path)) continue;
          using (var stream = File.OpenRead(path)) {
            if (!HasHeader(stream)) continue;
          }
          File.Delete(path);
        } catch (IOException ex) {
          failure = ex;
        } catch (UnauthorizedAccessException ex) {
          failure = ex;
        }
      }
      if (failure != null) throw new IOException("History cleanup failed: " + failure.Message, failure);
    }
  }
}
