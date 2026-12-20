using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace OmenSuperHub {
  internal sealed class MonitorSample {
    internal double? CpuTemp, GpuTemp, CpuPower, GpuPower, FanRpm, CpuClock, GpuClock;
    internal double? RawCpuTemp, RawGpuTemp;
    internal int? Ram;
    internal double Ts;
    internal string Preset;
  }

  internal static class StorageTests {
    private const string Header = "ts,preset,cpu_temp,gpu_temp,cpu_power,gpu_power,fan_rpm," +
      "cpu_clock,gpu_clock,raw_cpu_temp,raw_gpu_temp";

    private static void Check(bool valid, string message) {
      if (!valid) throw new Exception(message);
    }

    private static string Publish(string root, params MonitorSample[] samples) {
      var storage = new MonitorStorage(root);
      using (storage) {
        foreach (var sample in samples) storage.Publish(sample);
      }
      return storage.LastError;
    }

    public static void Main() {
      Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
      string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
      string history = Path.Combine(root, "history");
      string metrics = Path.Combine(root, "metrics.json");
      Directory.CreateDirectory(history);
      var day = new DateTime(2026, 12, 17, 0, 0, 1, DateTimeKind.Local);
      long ts = new DateTimeOffset(day).ToUnixTimeSeconds();
      string today = Path.Combine(history, "2026-12-17.csv");
      string old = Path.Combine(history, "2026-12-10.csv");
      string recent = Path.Combine(history, "2026-12-11.csv");
      string foreign = Path.Combine(history, "2026-12-09.csv");
      File.WriteAllText(old, Header + "\n");
      File.WriteAllText(recent, Header + "\n");
      File.WriteAllText(foreign, "other");
      var sample = new MonitorSample {
        Ts = ts + 0.1234, CpuTemp = 64.36, CpuPower = 24.5, GpuTemp = double.NaN,
        GpuPower = double.PositiveInfinity, FanRpm = 0, CpuClock = 3210.7, GpuClock = -1,
        Ram = 92, RawCpuTemp = 77.123, RawGpuTemp = 130, Preset = "PresetCustom1"
      };
      string error = Publish(root, sample);
      Check(error == null, error);
      Check(!File.Exists(old) && File.Exists(recent) && File.ReadAllText(foreign) == "other",
        "retention or foreign file protection");
      string json = File.ReadAllText(metrics);
      Check(File.ReadAllBytes(metrics)[0] == '{' && json == "{\"ts\":" + ts +
        ".123,\"cpu_temp\":64.4,\"cpu_power\":24.5,\"gpu_temp\":null,\"gpu_power\":null," +
        "\"cpu_clock\":3211,\"gpu_clock\":null,\"fan_rpm\":0}", json);
      Check(File.ReadAllText(today) == Header + "\r\n" + ts +
        ".123,PresetCustom1,64.4,,24.5,,0,3211,,77.123,\r\n", File.ReadAllText(today));

      error = Publish(root, new MonitorSample { Ts = ts + 1, Preset = "Preset,\n" },
        new MonitorSample { Ts = ts + 5 }, new MonitorSample { Ts = ts + 6 },
        new MonitorSample { Ts = ts + 7 });
      Check(error == null, error);
      string[] lines = File.ReadAllLines(today);
      Check(lines.Length == 4 && lines[2].Contains(",Unknown,") && lines[3].StartsWith((ts + 6) + ","),
        "CSV rate or preset sanitization");
      Check(File.ReadAllText(metrics).StartsWith("{\"ts\":" + (ts + 7) + ","), "last publish");
      using (File.OpenRead(metrics)) {
        Check(Publish(root, sample) != null, "locked output");
      }
      Check(File.ReadAllLines(today).Length == 5 && Directory.GetFiles(root).Length == 1,
        "independent history or temp cleanup");
      File.WriteAllText(today, "other");
      Check(Publish(root, sample) != null && File.ReadAllText(today) == "other", "CSV conflict");
      Check(File.ReadAllText(metrics) == json, "metrics recovery");
      Check(Publish(root, new MonitorSample { Ts = double.NaN }) != null &&
        File.ReadAllText(metrics) == json, "invalid timestamp");
      string rollover = Path.Combine(root, "rollover");
      error = Publish(rollover, new MonitorSample { Ts = ts - 6 }, sample);
      Check(error == null && File.Exists(Path.Combine(rollover, "history", "2026-12-16.csv")) &&
        File.Exists(Path.Combine(rollover, "history", "2026-12-17.csv")), "local date rollover");
      string linked = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "linked");
      Check(Publish(linked, sample) != null && File.Exists(Path.Combine(linked, "metrics.json")) &&
        Directory.GetFiles(Path.Combine(linked, "history")).Length == 0, "linked directory");
      using (var storage = new MonitorStorage(root)) {
        for (int i = 0; i < 10000; i++) storage.Publish(new MonitorSample { Ts = ts + i });
      }
      Check(File.ReadAllText(metrics).StartsWith("{\"ts\":" + (ts + 9999) + ","), "burst flush");
      Console.WriteLine("Storage tests passed.");
    }
  }
}
