using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OmenSuperHub {
  internal sealed class FanCurvePoint {
    public FanCurvePoint(int temperature, int fanSpeed) {
      Temperature = temperature;
      FanSpeed = fanSpeed;
    }

    public int Temperature { get; set; }
    public int FanSpeed { get; set; }
  }

  internal sealed class FanCurveProfile {
    public FanCurveProfile(IEnumerable<FanCurvePoint> cpuPoints, IEnumerable<FanCurvePoint> gpuPoints) {
      CpuPoints = cpuPoints.OrderBy(point => point.Temperature).ToList();
      GpuPoints = gpuPoints.OrderBy(point => point.Temperature).ToList();
    }

    internal const int MinHighTempFanRpm = 1200;

    internal static bool IsSafeCurvePoints(IList<FanCurvePoint> points, out string reason) {
      reason = null;
      if (points == null || points.Count < 2) {
        reason = "至少需要 2 个控制点。";
        return false;
      }
      var seen = new HashSet<int>();
      int maxTemp = int.MinValue, speedAtMaxTemp = 0;
      for (int i = 0; i < points.Count; i++) {
        var p = points[i];
        if (p == null || p.Temperature < 0 || p.Temperature > 130 || p.FanSpeed < 0 || p.FanSpeed > 12000) {
          reason = "温度或转速超出安全有效范围（0–130 °C，0–12000 RPM）。";
          return false;
        }
        if (!seen.Add(p.Temperature)) {
          reason = "存在重复的温度控制点。";
          return false;
        }
        if (p.Temperature > maxTemp) {
          maxTemp = p.Temperature;
          speedAtMaxTemp = p.FanSpeed;
        }
      }
      if (seen.Count < 2) {
        reason = "至少需要 2 个不同温度的控制点。";
        return false;
      }
      if (speedAtMaxTemp < MinHighTempFanRpm) {
        reason = $"最高温度节点转速不能低于 {MinHighTempFanRpm} RPM（当前 {speedAtMaxTemp} RPM），以确保高负载散热安全。";
        return false;
      }
      return true;
    }

    internal static void ValidateSafeCurve(FanCurveProfile profile) {
      if (profile == null) throw new InvalidDataException(Strings.FanCurveInvalidFile);
      if (!IsSafeCurvePoints(profile.CpuPoints, out string cpuErr))
        throw new InvalidDataException("CPU 曲线不合规：" + cpuErr);
      if (!IsSafeCurvePoints(profile.GpuPoints, out string gpuErr))
        throw new InvalidDataException("GPU 曲线不合规：" + gpuErr);
    }

    public List<FanCurvePoint> CpuPoints { get; }
    public List<FanCurvePoint> GpuPoints { get; }

    public static FanCurveProfile Load(string filePath) {
      return ParseLines(File.ReadAllLines(filePath), out _);
    }

    internal static FanCurveProfile ParseText(string text, out bool isNewFormat) {
      if (string.IsNullOrEmpty(text))
        throw new InvalidDataException(Strings.FanCurveInvalidFile);
      string cleaned = text.TrimStart('\uFEFF');
      string[] lines = cleaned.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
      return ParseLines(lines, out isNewFormat);
    }

    internal static FanCurveProfile ParseLines(string[] lines, out bool isNewFormat) {
      if (lines == null || lines.Length == 0)
        throw new InvalidDataException(Strings.FanCurveInvalidFile);
      if (lines[0] != null && lines[0].Length > 0 && lines[0][0] == '\uFEFF') {
        lines = (string[])lines.Clone();
        lines[0] = lines[0].TrimStart('\uFEFF');
      }

      isNewFormat = lines.Any(line => line != null && line.Contains("="));
      if (isNewFormat)
        return LoadKeyValueFormat(lines);

      return LoadLegacyCsvFormat(lines);
    }

    public void Save(string filePath) {
      ValidatePoints(CpuPoints);
      ValidatePoints(GpuPoints);

      string[] lines = {
        "Fan_Table_CPU_Temperature_List=" + string.Join(",", CpuPoints.Select(point => point.Temperature)),
        "Fan_Table_CPU_Fan_Speed_List=" + string.Join(",", CpuPoints.Select(point => point.FanSpeed)),
        "Fan_Table_GPU_Temperature_List=" + string.Join(",", GpuPoints.Select(point => point.Temperature)),
        "Fan_Table_GPU_Fan_Speed_List=" + string.Join(",", GpuPoints.Select(point => point.FanSpeed))
      };
      File.WriteAllLines(filePath, lines);
    }

    private static FanCurveProfile LoadKeyValueFormat(IEnumerable<string> lines) {
      var valuesByKey = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
      foreach (string rawLine in lines) {
        if (string.IsNullOrWhiteSpace(rawLine)) continue;
        int separatorIndex = rawLine.IndexOf('=');
        if (separatorIndex < 0) continue;

        string key = rawLine.Substring(0, separatorIndex).Trim();
        string value = rawLine.Substring(separatorIndex + 1).Trim();
        valuesByKey[key] = ParseIntegerList(value);
      }

      List<int> cpuTemperatures;
      List<int> cpuSpeeds;
      List<int> gpuTemperatures;
      List<int> gpuSpeeds;
      if (!valuesByKey.TryGetValue("Fan_Table_CPU_Temperature_List", out cpuTemperatures) ||
          !valuesByKey.TryGetValue("Fan_Table_CPU_Fan_Speed_List", out cpuSpeeds) ||
          !valuesByKey.TryGetValue("Fan_Table_GPU_Temperature_List", out gpuTemperatures) ||
          !valuesByKey.TryGetValue("Fan_Table_GPU_Fan_Speed_List", out gpuSpeeds))
        throw new InvalidDataException(Strings.FanCurveInvalidFile);

      return Create(cpuTemperatures, cpuSpeeds, gpuTemperatures, gpuSpeeds);
    }

    private static FanCurveProfile LoadLegacyCsvFormat(string[] lines) {
      var cpuTemperatures = new List<int>();
      var cpuSpeeds = new List<int>();
      var gpuTemperatures = new List<int>();
      var gpuSpeeds = new List<int>();

      for (int index = 1; index < lines.Length; index++) {
        if (string.IsNullOrWhiteSpace(lines[index])) continue;
        string[] parts = lines[index].Split(',');
        if (parts.Length < 6) throw new InvalidDataException(Strings.FanCurveInvalidFile);

        cpuTemperatures.Add(ParseInteger(parts[0]));
        cpuSpeeds.Add(ParseInteger(parts[1]));
        gpuTemperatures.Add(ParseInteger(parts[3]));
        gpuSpeeds.Add(ParseInteger(parts[4]));
      }

      return Create(cpuTemperatures, cpuSpeeds, gpuTemperatures, gpuSpeeds);
    }

    private static FanCurveProfile Create(
        IList<int> cpuTemperatures,
        IList<int> cpuSpeeds,
        IList<int> gpuTemperatures,
        IList<int> gpuSpeeds) {
      if (cpuTemperatures.Count != cpuSpeeds.Count ||
          gpuTemperatures.Count != gpuSpeeds.Count ||
          cpuTemperatures.Count < 2 ||
          gpuTemperatures.Count < 2)
        throw new InvalidDataException(Strings.FanCurveInvalidFile);

      var cpuPoints = cpuTemperatures
          .Select((temperature, index) => new FanCurvePoint(temperature, cpuSpeeds[index]))
          .ToList();
      var gpuPoints = gpuTemperatures
          .Select((temperature, index) => new FanCurvePoint(temperature, gpuSpeeds[index]))
          .ToList();

      ValidatePoints(cpuPoints);
      ValidatePoints(gpuPoints);
      return new FanCurveProfile(cpuPoints, gpuPoints);
    }

    private static List<int> ParseIntegerList(string value) {
      var result = value
          .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
          .Select(ParseInteger)
          .ToList();
      if (result.Count == 0)
        throw new InvalidDataException(Strings.FanCurveInvalidFile);
      return result;
    }

    private static int ParseInteger(string value) {
      int result;
      if (!int.TryParse(value.Trim(), out result))
        throw new InvalidDataException(Strings.FanCurveInvalidFile);
      return result;
    }

    private static void ValidatePoints(IList<FanCurvePoint> points) {
      if (points.Count < 2 ||
          points.Any(point => point.Temperature < 0 || point.FanSpeed < 0) ||
          points.GroupBy(point => point.Temperature).Any(group => group.Count() > 1))
        throw new InvalidDataException(Strings.FanCurveInvalidFile);
    }
  }
}
