// Compile with Framework64\v4.0.30319\csc.exe /platform:x64 /target:exe.
// Pass the full staged executable path. This probe never opens a registry key.
using System;
using System.IO;
using System.Reflection;
using System.Text;

class PhaseBackupChecks {
  static Type service;
  static readonly string[] Templates = { "silent.txt", "custom.txt", "cool.txt" };
  const string Template = "Fan_Table_CPU_Temperature_List=30,95\r\nFan_Table_CPU_Fan_Speed_List=900,5600\r\n" +
    "Fan_Table_GPU_Temperature_List=30,87\r\nFan_Table_GPU_Fan_Speed_List=800,5500\r\n";
  const string Library = "{\"Version\":1,\"Curves\":[{\"Id\":\"eea9a827dc8844429173a8e9347343c4\"," +
    "\"Name\":\"Office\",\"Cpu\":[[30,900],[95,5600]],\"Gpu\":[[30,800],[87,5500]]}]," +
    "\"Bindings\":{\"PresetCustom5\":\"eea9a827dc8844429173a8e9347343c4\"}}";
  static object Call(string name, params object[] args) {
    return service.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
  }
  static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
  static void Reject(Action act, string message) {
    try { act(); } catch (TargetInvocationException e) {
      if (e.InnerException is InvalidDataException || e.InnerException is IOException) return;
      throw;
    }
    throw new Exception("Unexpected success: " + message);
  }
  static object Settings(int power) {
    var s = new StringBuilder("{\"Global\":{\"CurrentPreset\":\"PresetCustom1\",\"OmenKey\":\"preset\"," +
      "\"IntegratedFloatingBarBg\":\"wire\",\"IntegratedFloatingBarSize\":40,\"OmenKeyPresetCandidates\":\"PresetCustom2;PresetCustom3\"}");
    for (int i = 1; i <= 5; i++)
      s.Append(",\"PresetCustom").Append(i).Append("\":{\"FanTable\":\"cool\",\"MonitorCPU\":\"True\",\"CpuPower\":\"")
        .Append(power).Append(" W\",\"GpuCoreOverclock\":210}");
    return Call("Parse", s.Append("}").ToString());
  }
  static void Run(string temp) {
    Check(!(bool)Call("CanRestore"), "only test staged executables");
    string archive = Path.Combine(temp, "test.oshbackup"), backup = Path.Combine(temp, "before.oshbackup");
    string phase = Path.Combine(temp, "PhaseOne.json"), curves = Path.Combine(temp, "FanCurves.json");
    string first = Path.Combine(temp, Templates[0]), second = Path.Combine(temp, Templates[1]);
    foreach (string name in Templates) File.WriteAllText(Path.Combine(temp, name), Template);
    File.WriteAllText(phase, "{\"Version\":1,\"ShowPreset\":false}");
    File.WriteAllText(curves, Library);
    object original = Call("Capture", temp, Settings(45));
    Call("Save", archive, original);
    object doc = Call("Open", archive);
    Check(doc.ToString() == original.ToString(), "archive round trip");
    Call("Rehearse", doc);
    string raw = File.ReadAllText(archive);
    int middle = raw.Length / 2;
    File.WriteAllText(archive, raw.Remove(middle, 1).Insert(middle, raw[middle] == 'A' ? "B" : "A"));
    Reject(() => Call("Open", archive), "tampered ciphertext");
    File.WriteAllText(archive, new string('a', 4194305));
    Reject(() => Call("Open", archive), "archive limit");
    string json = doc.ToString();
    foreach (string invalid in new[] {
      json.Replace("OmenKeyPresetCandidates", "OmenKeyAppPath"),
      json.Replace("\"preset\"", "\"app\""),
      json.Replace("silent.txt", "../other.txt"),
      json.Replace("45 W", "999 W"),
      json.Replace("5600", "9700"),
      json.Replace("ShowPreset", "StartProgram"),
      json.Replace("FanCurves.json", "OmenSuperHub.exe"),
      json.Replace("\"Version\": 1", "\"Version\": 2")
    }) Reject(() => Call("Validate", Call("Parse", invalid)), "invalid document");

    File.Delete(phase);
    File.Delete(curves);
    foreach (string name in Templates) File.WriteAllText(Path.Combine(temp, name), Template.Replace("5600", "5400"));
    var memory = Settings(70);
    using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.Read)) {
      Reject(() => Call("Apply", temp, null, memory, doc, backup), "locked destination");
    }
    Check(File.ReadAllText(first).Contains("5400") && memory.ToString().Contains("70 W"), "rollback");
    object prior = Call("Open", backup);
    Call("Apply", temp, null, memory, doc, backup);
    Check(File.ReadAllText(first) == Template && File.ReadAllText(curves) == Library &&
      File.Exists(phase) && memory.ToString().Contains("45 W"), "apply files and memory settings");
    Call("Apply", temp, null, memory, prior, backup);
    Check(!File.Exists(phase) && !File.Exists(curves) && File.ReadAllText(first).Contains("5400") &&
      memory.ToString().Contains("70 W"), "restore automatic backup and missing files");
  }
  [STAThread] static int Main(string[] args) {
    string temp = Path.Combine(Path.GetTempPath(), "OSH-BackupChecks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temp);
    try {
      service = Assembly.LoadFrom(Path.GetFullPath(args[0])).GetType("OmenSuperHub.SettingsBackup", true);
      Run(temp);
      if (Array.IndexOf(args,"--read-current") >= 0) {
        string path = Path.Combine(temp, "snapshot.oshbackup");
        Call("Export", path);
        Call("Rehearse", Call("Open", path));
        Console.WriteLine("PASS read-only installed settings export / isolated restore rehearsal");
      }
      Console.WriteLine("PASS backup: five presets, templates, library, phase, DPAPI, validation, rehearsal, rollback");
      return 0;
    } catch (Exception ex) {
      Console.Error.WriteLine(ex);
      return 1;
    } finally {
      foreach (string file in Directory.GetFiles(temp)) File.Delete(file);
      Directory.Delete(temp);
    }
  }
}
