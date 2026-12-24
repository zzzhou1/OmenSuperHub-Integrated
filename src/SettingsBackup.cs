using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace OmenSuperHub {
  // No calls to Program here. A staged build may read the installed configuration,
  // but its only writes are the user's export and a disposable validation directory.
  internal static class SettingsBackup {
    const string KeyPath = @"Software\OmenSuperHub";
    const string Header = "OSH1.";
    const int ArchiveLimit = 4 * 1024 * 1024;
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OmenSuperHub.SettingsBackup.v1");
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly string Home = Path.GetDirectoryName(IntegratedEntry.InstallPath);
    internal static readonly string BackupFolder = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmenSuperHub", "Backups");
    static readonly string[] Files = { "silent.txt", "custom.txt", "cool.txt", CurveLibrary.FileName, PhaseOptions.FileName };
    static readonly string[] Groups = new[] { "Global" }.Concat(CurveLibrary.Slots).ToArray();
    static readonly string[] PresetFields = ("FanTable FanControl TempSensitivity CpuPower TgpPower PpabPower " +
      "DState GpuCoreOverclock GpuMemoryOverclock GpuClock MaxFrameRate TppPower IccMax AcLoadLine " +
      "MonitorCPU MonitorGPU MonitorFan MonitorRefreshRate TempDisplayMode ShowCPUTemp ShowCPUPower " +
      "ShowCPUFrequency ShowGPUTemp ShowGPUPower ShowGPUFrequency").Split(' ');
    static readonly string[] UserFields = PresetFields.Concat(CurveLibrary.Slots.Select(s => s + "Name"))
      .Concat(("CurrentPreset CustomIcon OmenKey OmenKeyPresetCandidates IntegratedFloatingBarSize " +
        "IntegratedFloatingBarLoc IntegratedFloatingBar IntegratedFloatingBarScreen IntegratedFloatingBarBg " +
        "DataLocalize AppLanguage AutoFanProtect TrayScrollSwitch PowerAutoSwitch PowerAcPreset PowerBatteryPreset PowerSwitchDelaySec").Split(' ')).ToArray();

    internal static bool ShowDialog(IWin32Window owner, bool preview) {
      using (var form = new BackupForm(preview || !CanRestore()))
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    static bool CanRestore() {
#if PREVIEW
      return false;
#else
      return IntegratedEntry.IsInstalled(Application.ExecutablePath) && IntegratedEntry.IsInteractiveSession();
#endif
    }

    static bool IsPreset(string s) => CurveLibrary.Slots.Contains(s) ||
      s == "PresetLightUse" || s == "PresetExtreme" || s == "PresetGpuPriority";

    static bool Valid(string name, JToken value) {
      if (value.Type == JTokenType.Integer) {
        int n = (int)value;
        switch (name) {
          case "GpuCoreOverclock": return n >= -1 && n <= 270;
          case "GpuMemoryOverclock": return n >= -1 && n <= 1600;
          case "GpuClock": return n == 0 || n >= 210 && n <= 4000;
          case "MaxFrameRate": return n >= -1 && n <= 1000;
          case "IntegratedFloatingBarSize": return n >= 24 && n <= 72;
          case "PowerSwitchDelaySec": return n >= 0 && n <= 15;
          default: return IsBoolean(name) && (n == 0 || n == 1);
        }
      }
      if (value.Type != JTokenType.String) return false;
      string s = (string)value;
      if (s.Length > 256 || s.Any(char.IsControl)) return false;
      bool Unit(string suffix, int low, int high) =>
        s.EndsWith(suffix, StringComparison.Ordinal) &&
        int.TryParse(s.Substring(0, s.Length - suffix.Length), NumberStyles.None,
          CultureInfo.InvariantCulture, out int v) && v >= low && v <= high;
      switch (name) {
        case "CurrentPreset": return IsPreset(s);
        case "PowerAcPreset": case "PowerBatteryPreset": return CurveLibrary.Slots.Contains(s);
        case "OmenKeyPresetCandidates": return s == "" || s.Split(';').All(IsPreset);
        case "OmenKey": return s == "preset" || s == "custom" || s == "default" || s == "none";
        case "FanTable": return s == "silent" || s == "custom" || s == "cool";
        case "FanControl": return s == "auto" || s == "max" || Unit(" RPM", 0, 6400);
        case "TempSensitivity": return s == "realtime" || s == "high" || s == "medium" || s == "low";
        case "CpuPower": return s == "null" || s == "max" || Unit(" W", 10, 254);
        case "TppPower": return s == "null" || Unit(" W", 20, 254);
        case "IccMax": return s == "null" || Unit(" A", 150, 350);
        case "AcLoadLine": return s == "null" || Unit("", 1, 18);
        case "DState": return s == "normal" || s == "low";
        case "MonitorRefreshRate": return s == "high" || s == "low";
        case "TempDisplayMode": return s == "smoothed" || s == "raw";
        case "CustomIcon": return s == "original" || s == "dynamic" || s == "custom";
        case "IntegratedFloatingBarBg": return MonitorOverlay.NormalizeStyle(s) == s;
        case "IntegratedFloatingBarScreen": return s.Length <= 128;
        case "IntegratedFloatingBarLoc":
          return OverlayPlacement.IsCustom(s) || s == "left" || s == "right" || s == "bottomLeft" || s == "bottomRight";
        case "AppLanguage": return s == "zh-CN" || s == "zh-TW" || s == "en";
        case "IntegratedFloatingBar": case "DataLocalize": case "AutoFanProtect":
        case "TrayScrollSwitch": case "PowerAutoSwitch":
        case "TgpPower": case "PpabPower": return s == "on" || s == "off";
        default: return name.EndsWith("Name", StringComparison.Ordinal)
          ? s.Length <= 64 : IsBoolean(name) && bool.TryParse(s, out _);
      }
    }

    static bool IsBoolean(string name) => name.StartsWith("Show", StringComparison.Ordinal) ||
      name == "MonitorCPU" || name == "MonitorGPU" || name == "MonitorFan";

    static void CheckPath(string path) {
      for (string p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p)) {
        try {
          if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("请使用本机普通文件夹，不能通过链接读写。");
        } catch (FileNotFoundException) { }
          catch (DirectoryNotFoundException) { }
      }
    }

    static int Limit(string name) => name == CurveLibrary.FileName ? 1024 * 1024 :
      name == PhaseOptions.FileName ? 65536 : 65535;

    static string ReadText(string path, int limit) {
      CheckPath(path);
      using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
      using (var reader = new BinaryReader(f)) {
        if (f.Length < 1 || f.Length > limit)
          throw new InvalidDataException(Path.GetFileName(path) + " 为空或超过大小限制。");
        return Utf8.GetString(reader.ReadBytes((int)f.Length));
      }
    }

    static JObject ReadSettings(RegistryKey root) {
      if (root == null) throw new InvalidDataException("未找到 OSH 用户配置。");
      var settings = new JObject();
      foreach (string group in Groups) {
        var values = new JObject();
        using (var sub = group == "Global" ? null : root.OpenSubKey(group)) {
          var key = group == "Global" ? root : sub;
          foreach (string field in group == "Global" ? UserFields : PresetFields) {
            object value = key?.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) continue;
            if (field == "OmenKey" && (value as string == "app" || value as string == "shortcut")) continue;
            if (key.GetValueKind(field) != RegistryValueKind.String && key.GetValueKind(field) != RegistryValueKind.DWord)
              throw new InvalidDataException("无法识别设置类型 " + field);
            values.Add(field, new JValue(value));
          }
        }
        settings.Add(group, values);
      }
      return settings;
    }

    static JObject Capture(string directory, JObject settings) {
      var files = new JObject();
      foreach (string file in Files) {
        try { files.Add(file, ReadText(Path.Combine(directory, file), Limit(file))); }
        catch (FileNotFoundException) when (file.EndsWith(".json", StringComparison.Ordinal)) {
          files.Add(file, JValue.CreateNull());
        }
      }
      return new JObject { ["Version"] = 1, ["Created"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        ["Settings"] = settings, ["Files"] = files };
    }

    static void Require(bool condition, string detail) {
      if (!condition) throw new InvalidDataException("配置校验失败 · " + detail);
    }

    static void Validate(JObject doc) {
      Require(doc.Count == 4 && JToken.DeepEquals(doc["Version"], new JValue(1)) &&
        DateTime.TryParseExact((string)doc["Created"], "o", CultureInfo.InvariantCulture,
          DateTimeStyles.RoundtripKind, out _), "版本或日期");
      var settings = doc["Settings"] as JObject;
      var files = doc["Files"] as JObject;
      Require(settings?.Count == Groups.Length && files?.Count == Files.Length, "配置不完整");
      foreach (string group in Groups) {
        var values = settings[group] as JObject;
        Require(values != null && (group == "Global" ? values["CurrentPreset"] != null :
          values.Count == 0 || values["FanTable"] != null && values["CpuPower"] != null), group);
        var fields = group == "Global" ? UserFields : PresetFields;
        foreach (var pair in values.Properties())
          Require(fields.Contains(pair.Name) && Valid(pair.Name, pair.Value), group + " / " + pair.Name);
      }
      // Use OSH's own parsers, including curve bindings.
      Isolated(temp => {
        foreach (string file in Files) {
          var token = files[file];
          if (token?.Type == JTokenType.Null && file.EndsWith(".json", StringComparison.Ordinal)) continue;
          Require(token?.Type == JTokenType.String, file);
          string text = (string)token;
          Require(text.Length > 0 && Utf8.GetByteCount(text) <= Limit(file), file);
          string path = Path.Combine(temp, file);
          MonitorStorage.WriteTextAtomic(path, text);
          Require(ReadText(path, Limit(file)) == text, file);
          if (file == PhaseOptions.FileName) PhaseOptions.ValidateFile(text.TrimStart('\uFEFF'));
          else if (file.EndsWith(".txt", StringComparison.Ordinal))
            CurveLibrary.Validate(FanCurveProfile.Load(path), 120, 100, 7200, requireHighTempFloor: false);
        }
        new CurveLibrary(temp, true, 120, 100, 7200);
      });
    }

    static void Isolated(Action<string> action) {
      string temp = Path.Combine(Path.GetTempPath(), "OSH-check-" + Guid.NewGuid().ToString("N"));
      CheckPath(temp);
      Directory.CreateDirectory(temp);
      try {
        action(temp);
      } finally {
        CheckPath(temp);
        foreach (string file in Files) File.Delete(Path.Combine(temp, file));
        File.Delete(Path.Combine(temp, "before.oshbackup"));
        Directory.Delete(temp);
      }
    }

    static JObject Parse(string json) {
      using (var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 6, DateParseHandling = DateParseHandling.None }) {
        var result = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        Require(!reader.Read(), "多余内容");
        return result;
      }
    }

    static void CheckArchivePath(string path) {
      Require(path.Length > 3 && path[1] == ':' && path[2] == '\\' && path.IndexOf(':', 2) == -1 &&
        Path.GetExtension(path).Equals(".oshbackup", StringComparison.OrdinalIgnoreCase), "请选择本地 .oshbackup 文件");
      CheckPath(path);
    }

    static JObject Decode(string path) {
      CheckArchivePath(path);
      string archive = ReadText(path, ArchiveLimit);
      Require(archive.StartsWith(Header, StringComparison.Ordinal), "文件格式或版本不支持");
      byte[] bytes = Convert.FromBase64String(archive.Substring(Header.Length));
      byte[] raw;
      try { raw = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser); }
      catch (CryptographicException ex) {
        throw new InvalidDataException("备份已损坏或不是由本机当前 Windows 账户导出。", ex);
      }
      Require(raw.Length <= ArchiveLimit, "数据超限");
      return Parse(Utf8.GetString(raw));
    }

    internal static JObject Open(string path) {
      var doc = Decode(path);
      Validate(doc);
      return doc;
    }

    static void Save(string path, JObject doc) {
      CheckArchivePath(path);
      var bytes = Utf8.GetBytes(doc.ToString(Formatting.None));
      string archive = Header + Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser));
      Require(archive.Length <= ArchiveLimit, "备份超过 4 MiB");
      MonitorStorage.WriteTextAtomic(path, archive);
      Require(JToken.DeepEquals(Decode(path), doc), "写入后复核失败");
    }

    internal static void Export(string path) {
      string full = Path.GetFullPath(path);
      foreach (string dir in new[] { Home, IntegratedEntry.ExistingData })
        Require(!full.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase), "请将备份保存在 OSH 目录以外");
      using (var key = Registry.CurrentUser.OpenSubKey(KeyPath)) {
        var doc = Capture(Home, ReadSettings(key));
        Validate(doc);
        Save(full, doc);
      }
    }

    internal static void Rehearse(JObject doc) {
      Validate(doc);
      Isolated(temp => {
        var settings = new JObject();
        foreach (string group in Groups) settings.Add(group, new JObject());
        settings["Global"]["CurrentPreset"] = "PresetExtreme";
        foreach (string file in Files.Take(3))
          Replace(Path.Combine(temp, file), "CPU,RPM,,GPU,RPM,\r\n30,900,,30,900,\r\n90,5600,,87,5600,");
        Apply(temp, null, settings, doc, Path.Combine(temp, "before.oshbackup"));
      });
    }

    internal static string Restore(JObject doc) {
      if (!CanRestore()) throw new InvalidOperationException("预览模式不能写入当前配置。");
      CheckPath(BackupFolder);
      Directory.CreateDirectory(BackupFolder);
      string copy = Path.Combine(BackupFolder, "OSH-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".oshbackup");
      using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, true)) {
        if (key == null) throw new InvalidDataException("未找到 OSH 用户配置。");
        Apply(Home, key, null, doc, copy);
      }
      return copy;
    }

    static void Apply(string directory, RegistryKey root, JObject memory, JObject doc, string copy) {
      Validate(doc);
      JObject Snapshot() => Capture(directory, root != null ? ReadSettings(root) : (JObject)memory.DeepClone());
      void Write(string group, string field, JToken value) {
        if (root != null) Set(root, group, field, value);
        else if (value != null) memory[group][field] = value.DeepClone();
        else ((JObject)memory[group]).Remove(field);
      }
      JObject before = Snapshot();
      // Back up even a malformed local file so a valid archive can repair it.
      // Open() always validates contents before allowing any restore.
      Save(copy, before);
      var target = (JObject)doc["Settings"].DeepClone();
      var global = (JObject)target["Global"];
      string rawOmenKey = root?.GetValue("OmenKey", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
      bool preserveLocalOmenKey = rawOmenKey == "app" || rawOmenKey == "shortcut";
      var localAction = before["Settings"]["Global"]["OmenKey"];
      if (preserveLocalOmenKey) global.Remove("OmenKey");
      else if (global["OmenKey"] == null && localAction != null) global["OmenKey"] = localAction.DeepClone();
      // Preserve local v1.2 optional settings when restoring an older v1.1 backup that predates them.
      foreach (string optField in new[] { "TrayScrollSwitch", "PowerAutoSwitch", "PowerAcPreset", "PowerBatteryPreset", "PowerSwitchDelaySec" }) {
        if (global[optField] == null && before["Settings"]["Global"][optField] != null)
          global[optField] = before["Settings"]["Global"][optField].DeepClone();
      }
      foreach (string slot in CurveLibrary.Slots)
        if (!target[slot].HasValues) target[slot] = before["Settings"][slot].DeepClone();
      var undo = new Stack<Action>();
      try {
        foreach (string file in Files) {
          string oldText = (string)before["Files"][file], text = (string)doc["Files"][file];
          if (text == oldText) continue;
          string path = Path.Combine(directory, file);
          Replace(path, text);
          undo.Push(() => Replace(path, oldText));
        }
        foreach (string group in Groups) {
          var values = (JObject)target[group];
          var oldValues = (JObject)before["Settings"][group];
          foreach (string field in group == "Global" ? UserFields : PresetFields) {
            var value = values[field];
            var old = oldValues[field];
            if (JToken.DeepEquals(value, old)) continue;
            Write(group, field, value);
            undo.Push(() => Write(group, field, old));
          }
        }
        root?.Flush();
        var after = Snapshot();
        Require(JToken.DeepEquals(after["Files"], doc["Files"]) &&
          JToken.DeepEquals(after["Settings"], target), "恢复后复核失败");
      } catch (Exception ex) {
        bool complete = true;
        while (undo.Count != 0) {
          try { undo.Pop()(); }
          catch { complete = false; }
        }
        throw new IOException((complete ? "恢复失败，已回滚。" : "回滚未完成，请使用恢复前备份。") +
          "\r\n" + ex.Message + "\r\n" + copy, ex);
      }
    }

    static void Replace(string path, string text) {
      CheckPath(path);
      if (text == null) File.Delete(path);
      else MonitorStorage.WriteTextAtomic(path, text);
    }

    static void Set(RegistryKey root, string group, string field, JToken value) {
      using (var sub = group == "Global" ? null : root.CreateSubKey(group)) {
        var key = group == "Global" ? root : sub;
        if (key == null) throw new IOException("找不到配置项 " + group);
        if (value == null) key.DeleteValue(field, false);
        else if (value.Type == JTokenType.Integer) key.SetValue(field, (int)value, RegistryValueKind.DWord);
        else key.SetValue(field, (string)value, RegistryValueKind.String);
      }
    }
  }
}
