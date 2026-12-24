using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace OmenSuperHub {
  // User labels are never paths. A rename cannot break an existing preset binding.
  internal sealed class CurveEntry {
    public string Id { get; }
    public string Name { get; }
    public bool BuiltIn { get; }
    readonly FanCurveProfile source;
    internal FanCurveProfile RawProfile => source;
    public FanCurveProfile Profile => new FanCurveProfile(
      source.CpuPoints.Select(p => new FanCurvePoint(p.Temperature, p.FanSpeed)),
      source.GpuPoints.Select(p => new FanCurvePoint(p.Temperature, p.FanSpeed)));

    internal CurveEntry(string id, string name, FanCurveProfile profile, bool builtIn = false, bool ownProfile = false) {
      Id = id;
      Name = name;
      BuiltIn = builtIn;
      source = profile;
      if (!builtIn && !ownProfile) source = Profile;
    }
  }

  internal sealed class CurveLibrary {
    internal const string FileName = "FanCurves.json";
    internal static readonly string[] Slots = { "PresetCustom1", "PresetCustom2", "PresetCustom3", "PresetCustom4", "PresetCustom5" };
    static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings {
      MaxDepth = 10, MissingMemberHandling = MissingMemberHandling.Error
    };
    static readonly object writeLock = new object();
    readonly string path;
    readonly bool preview;
    readonly int cpuMax, gpuMax, fanMax;
    string lastFile;
    List<CurveEntry> entries = new List<CurveEntry>();
    Dictionary<string,string> bindings = new Dictionary<string,string>();
    internal List<CurveEntry> Entries => entries.ToList();
    internal CurveEntry Find(string id) => entries.FirstOrDefault(e => e.Id == id);
    internal string Binding(string slot) => slot != null && bindings.TryGetValue(slot, out string id) ? id : null;

    sealed class StoredCurve {
      public string Id { get; set; }
      public string Name { get; set; }
      public int[][] Cpu { get; set; }
      public int[][] Gpu { get; set; }
    }
    sealed class Document {
      public int Version { get; set; }
      public List<StoredCurve> Curves { get; set; }
      public Dictionary<string,string> Bindings { get; set; }
    }

    internal CurveLibrary(string directory, bool preview, int cpuMax, int gpuMax, int fanMax) {
      path = Path.Combine(Path.GetFullPath(directory), FileName);
      this.preview = preview;
      this.cpuMax = cpuMax;
      this.gpuMax = gpuMax;
      this.fanMax = fanMax;
      AddTemplate("silent", "静音");
      AddTemplate("custom", "原自定义");
      AddTemplate("cool", "降温");
      LoadFromRaw(ReadDocument());
    }

    private CurveLibrary(string fullPath, string rawJson, int cpuMax, int gpuMax, int fanMax) {
      path = fullPath;
      preview = false;
      this.cpuMax = cpuMax;
      this.gpuMax = gpuMax;
      this.fanMax = fanMax;
      LoadFromRaw(rawJson);
    }

    internal static int ReadRawBytes(string directory, ref byte[] buffer) {
      string fullPath = Path.Combine(Path.GetFullPath(directory), FileName);
      try {
        var info = new FileInfo(fullPath);
        if (!info.Exists) return -1;
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
          throw new InvalidDataException("曲线库不能使用链接文件。");
        long len = info.Length;
        if (len > 1024 * 1024) throw new InvalidDataException("曲线库超过 1 MiB。");
        int cap = (int)Math.Max(256, len + 16);
        if (buffer == null || buffer.Length < cap) buffer = new byte[cap];
        using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096)) {
          int total = 0;
          while (true) {
            if (total == buffer.Length) {
              if (buffer.Length > 1024 * 1024) throw new InvalidDataException("曲线库超过 1 MiB。");
              Array.Resize(ref buffer, Math.Min(1024 * 1024 + 1, buffer.Length * 2));
            }
            int n = fs.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
            if (total > 1024 * 1024) throw new InvalidDataException("曲线库超过 1 MiB。");
          }
          return total;
        }
      } catch (FileNotFoundException) { return -1; }
        catch (DirectoryNotFoundException) { return -1; }
    }

    internal static CurveLibrary ParseCustomOnly(string directory, byte[] rawBytes, int rawLen, int cpuMax, int gpuMax, int fanMax) {
      int offset = rawLen >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF ? 3 : 0;
      string rawJson = Encoding.UTF8.GetString(rawBytes, offset, rawLen - offset);
      return new CurveLibrary(Path.Combine(Path.GetFullPath(directory), FileName), rawJson, cpuMax, gpuMax, fanMax);
    }

    void LoadFromRaw(string raw) {
      lastFile = raw;
      if (lastFile == null) return;
      Document doc;
      try {
        doc = JsonConvert.DeserializeObject<Document>(lastFile, JsonSettings);
      } catch (JsonException ex) {
        throw new InvalidDataException("曲线库格式损坏，未覆盖原文件。", ex);
      }
      if (doc == null || doc.Version != 1 || doc.Curves == null || doc.Bindings == null)
        throw new InvalidDataException("无法识别曲线库版本或内容。");
      var seenIds = new HashSet<string>(StringComparer.Ordinal);
      foreach (var e in entries) seenIds.Add(e.Id);
      foreach (var row in doc.Curves) {
        if (row == null || !Guid.TryParseExact(row.Id, "N", out _) || !seenIds.Add(row.Id))
          throw new InvalidDataException("曲线编号无效或重复。");
        var profile = new FanCurveProfile(Points(row.Cpu), Points(row.Gpu));
        Validate(profile, cpuMax, gpuMax, fanMax, requireHighTempFloor: false);
        entries.Add(new CurveEntry(row.Id, CheckName(row.Name), profile, false, true));
      }
      foreach (var pair in doc.Bindings) {
        RequireSlot(pair.Key);
        RequireCustom(pair.Value);
      }
      bindings = doc.Bindings;
    }

    void AddTemplate(string id, string name) {
      string file = Path.Combine(Path.GetDirectoryName(path), id + ".txt");
      try {
        var info = new FileInfo(file);
        if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 && info.Length < 65536)
          entries.Add(new CurveEntry(id, name, FanCurveProfile.Load(file), true));
      } catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException) {
        // One unreadable template must not disable independent curves.
      }
    }
    string ReadDocument() => ReadDocumentFrom(path);

    static string ReadDocumentFrom(string filePath) {
      try {
        var info = new FileInfo(filePath);
        if (!info.Exists) return null;
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
          throw new InvalidDataException("曲线库不能使用链接文件。");
        if (info.Length > 1024 * 1024) throw new InvalidDataException("曲线库超过 1 MiB。");
        return File.ReadAllText(filePath, Encoding.UTF8);
      } catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    static IEnumerable<FanCurvePoint> Points(int[][] rows) {
      if (rows == null || rows.Any(r => r == null || r.Length != 2))
        throw new InvalidDataException("曲线点格式有误。");
      return rows.Select(r => new FanCurvePoint(r[0], r[1]));
    }
    static int[][] Pairs(List<FanCurvePoint> points) =>
      points.Select(p => new[] { p.Temperature, p.FanSpeed }).ToArray();

    internal static void Validate(FanCurveProfile profile, int cpuMax, int gpuMax, int fanMax, bool requireHighTempFloor = true) {
      if (profile == null) throw new InvalidDataException("缺少曲线数据。");
      void Check(List<FanCurvePoint> points, int limit, string device) {
        if (points.Count < 2 || points.Count > 128)
          throw new InvalidDataException(device + " 需要 2 至 128 个控制点。");
        int lastTemp = -1, lastSpeed = 0;
        foreach (var p in points) {
          if (p.Temperature <= lastTemp || p.Temperature > limit)
            throw new InvalidDataException($"{device} 温度须递增且在 0–{limit} °C 内。");
          if (p.FanSpeed < lastSpeed || p.FanSpeed > fanMax)
            throw new InvalidDataException($"{device} 转速应在 0–{fanMax} RPM 内，且不能随温度升高而降低。");
          lastTemp = p.Temperature;
          lastSpeed = p.FanSpeed;
        }
        if (requireHighTempFloor) {
          if (lastSpeed < FanCurveProfile.MinHighTempFanRpm)
            throw new InvalidDataException($"{device} 最高温度节点转速不能低于 {FanCurveProfile.MinHighTempFanRpm} RPM（当前 {lastSpeed} RPM），以确保高负载散热安全。");
        } else if (lastSpeed < 100) {
          throw new InvalidDataException(device + " 最高温度的转速不能为零。");
        }
      }
      Check(profile.CpuPoints, cpuMax, "CPU");
      Check(profile.GpuPoints, gpuMax, "GPU");
    }

    string CheckName(string name, string except = null) {
      name = (name ?? "").Trim();
      if (name.Length == 0 || name.Length > 32 || name.Any(char.IsControl))
        throw new InvalidDataException("请输入 1–32 个字符的曲线名称。");
      if (entries.Any(e => e.Id != except && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
        throw new InvalidDataException("名称已存在，请换一个名称。");
      return name;
    }
    static void RequireSlot(string slot) {
      if (!Slots.Contains(slot)) throw new InvalidDataException("只能分配给自定义预设。");
    }
    CurveEntry RequireCustom(string id) {
      var e = Find(id);
      if (e == null || e.BuiltIn) throw new InvalidDataException("请选择一条已保存的自定义曲线。");
      return e;
    }

    internal CurveEntry Create(string name, FanCurveProfile profile) {
      Validate(profile, cpuMax, gpuMax, fanMax);
      var added = new CurveEntry(Guid.NewGuid().ToString("N"), CheckName(name), profile);
      var next = Entries;
      next.Add(added);
      Commit(next, bindings);
      return added;
    }
    internal void Rename(string id, string name) {
      var old = RequireCustom(id);
      Replace(new CurveEntry(id, CheckName(name, id), old.Profile));
    }
    internal void Update(string id, FanCurveProfile profile) {
      var old = RequireCustom(id);
      Validate(profile, cpuMax, gpuMax, fanMax);
      Replace(new CurveEntry(id, old.Name, profile));
    }
    void Replace(CurveEntry entry) {
      Commit(entries.Select(e => e.Id == entry.Id ? entry : e).ToList(), bindings);
    }
    internal void Delete(string id) {
      RequireCustom(id);
      if (bindings.ContainsValue(id)) throw new InvalidDataException("请先解除使用这条曲线的预设绑定。");
      Commit(entries.Where(e => e.Id != id).ToList(), bindings);
    }
    internal void Bind(string slot, string id) {
      RequireSlot(slot);
      if (id != null) {
        var entry = RequireCustom(id);
        Validate(entry.RawProfile, cpuMax, gpuMax, fanMax, requireHighTempFloor: true);
      }
      if (Binding(slot) == id) return;
      var next = new Dictionary<string,string>(bindings);
      if (id == null) next.Remove(slot);
      else next[slot] = id;
      Commit(entries, next);
    }

    // Compensation-only rollback for persisted bindings (including legacy <1200 RPM curves):
    // preserves storage compatibility without activating unsafe curves, and never overwrites a concurrent new binding.
    internal bool RestoreBindingRaw(string slot, string id) {
      RequireSlot(slot);
      if (string.IsNullOrEmpty(id)) return false;
      RequireCustom(id);
      string current = Binding(slot);
      if (string.Equals(current, id, StringComparison.Ordinal)) return true;
      if (!string.IsNullOrEmpty(current)) return false;
      var next = new Dictionary<string,string>(bindings);
      next[slot] = id;
      Commit(entries, next);
      return true;
    }

    // Commit the names, points and assignments together. A failed write never
    // changes the in-memory selection. Preview can only change its own copy.
    void Commit(List<CurveEntry> next, Dictionary<string,string> assignments) {
      if (!preview) {
        var doc = new Document { Version = 1, Bindings = assignments, Curves = new List<StoredCurve>() };
        foreach (var e in next.Where(c => !c.BuiltIn)) {
          var profile = e.Profile;
          doc.Curves.Add(new StoredCurve { Id = e.Id, Name = e.Name,
            Cpu = Pairs(profile.CpuPoints), Gpu = Pairs(profile.GpuPoints) });
        }
        string json = JsonConvert.SerializeObject(doc);
        if (Encoding.UTF8.GetByteCount(json) > 1024 * 1024) throw new InvalidDataException("曲线库超过 1 MiB。");
        lock (writeLock) {
          if (ReadDocument() != lastFile) throw new IOException("曲线库已被其他程序修改，请关闭窗口后重新打开。");
          MonitorStorage.WriteTextAtomic(path, json);
          lastFile = json;
        }
      }
      entries = next;
      bindings = assignments;
    }
  }
}
