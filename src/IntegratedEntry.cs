using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using Newtonsoft.Json.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace OmenSuperHub {
  // Never initialize Program (hardware, registry, tasks) in a staging or build directory.
  internal static class IntegratedEntry {
    internal static string InstallDir => ResolveInstallDir();
    internal static string InstallPath => Path.Combine(InstallDir, "OmenSuperHub.exe");
    internal static string ExistingData => ResolveMonitorDir();
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    static readonly string[] StagingMarkers = {
      @"\src\bin\", @"\src\obj\", @"\artifacts\", @"\tests\"
    };

    internal static bool IsInstalled(string path) {
      if (string.IsNullOrWhiteSpace(path)) return false;
      try {
        string full = Path.GetFullPath(path);
        string fileName = Path.GetFileName(full);
        if (!string.Equals(fileName, "OmenSuperHub.exe", StringComparison.OrdinalIgnoreCase)) {
          return false;
        }
        foreach (string marker in StagingMarkers) {
          if (full.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) return false;
        }
        string dir = Path.GetDirectoryName(full);
        if (string.IsNullOrEmpty(dir)) return false;
        if (File.Exists(Path.Combine(dir, "OmenSuperHub.csproj")) ||
            File.Exists(Path.Combine(dir, "build.ps1")) ||
            File.Exists(Path.Combine(dir, "preview.manifest"))) {
          return false;
        }
        return true;
      } catch {
        return false;
      }
    }

    static string ResolveInstallDir() {
      string exePath = Application.ExecutablePath;
      string exeDir = Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? AppDomain.CurrentDomain.BaseDirectory;
      if (IsInstalled(exePath)) return exeDir;

      string envDir = Environment.GetEnvironmentVariable("OSH_INSTALL_DIR");
      if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir)) return Path.GetFullPath(envDir);

      // In preview/staging builds inside a workspace, look for a sibling OmenSuperHub install folder.
      try {
        var cur = new DirectoryInfo(exeDir);
        for (int i = 0; i < 6 && cur != null; i++, cur = cur.Parent) {
          if (File.Exists(Path.Combine(cur.FullName, "build.ps1")) && cur.Parent != null) {
            string sibling = Path.Combine(cur.Parent.FullName, "OmenSuperHub");
            if (Directory.Exists(sibling)) return sibling;
            break;
          }
        }
      } catch { }
      return exeDir;
    }

    static string ResolveMonitorDir() {
      string envDir = Environment.GetEnvironmentVariable("OSH_MONITOR_DIR");
      if (!string.IsNullOrWhiteSpace(envDir)) return Path.GetFullPath(envDir);
      string dir = InstallDir;
      try {
        var parent = Directory.GetParent(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (parent != null) return Path.Combine(parent.FullName, "OmenMonitor");
      } catch { }
      return Path.Combine(dir, "OmenMonitor");
    }

    static int cachedInteractiveSession = -1;

    internal static bool IsInteractiveSession() {
      int cached = System.Threading.Volatile.Read(ref cachedInteractiveSession);
      if (cached >= 0) return cached == 1;
      bool result = false;
      if (Environment.UserInteractive) {
        try {
          using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
            result = id != null && !id.IsSystem;
        } catch { result = false; }
      }
      System.Threading.Volatile.Write(ref cachedInteractiveSession, result ? 1 : 0);
      return result;
    }

    [STAThread]
    static int Main(string[] args) {
      if (args.Length == 1 && args[0] == "--check") return CheckFeed();
      // Must run before any WinForms/GDI+ call (including Program's static constructor)
      // so Graphics/Font never latch onto 96 DPI on high-DPI displays.
      if (Environment.OSVersion.Version.Major >= 6) SetProcessDPIAware();
#if !PREVIEW
      if (IsInstalled(Application.ExecutablePath)) {
        if (args.Length > 0 && args[0] == "--hwmonitor") return StartController(args);
        if (IsInteractiveSession() && LegacyReaderRunning()) {
          MessageBox.Show("独立版 OmenMonitor 仍在运行。请先停止独立版再启动合并版，避免同时写入壁纸和历史记录。",
                          "OMEN 监控", MessageBoxButtons.OK, MessageBoxIcon.Information);
          return 3;
        }
        return StartController(args);
      }
#endif
      // Command-line switches cannot activate a staged controller, even --relaunch.
      if (args.Length > 0) return 64;
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
      using (var center = new ControlCenter(true))
      using (var features = new FeaturePreview(center))
        Application.Run(center);
      return 0;
    }

    internal static JObject ReadMetrics(string root) {
      using (var file = new FileStream(Path.Combine(root, "metrics.json"), FileMode.Open,
          FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
        if (file.Length < 1 || file.Length > 4096) throw new InvalidDataException("Invalid metrics size");
        using (var reader = new BinaryReader(file))
          return JObject.Parse(System.Text.Encoding.UTF8.GetString(reader.ReadBytes((int)file.Length)));
      }
    }

    // A check never starts a reader or wakes the GPU. Inspect only existing outputs.
    static int CheckFeed() {
      var info = new JObject { ["ram"] = MonitorSample.MemoryLoad() };
      bool fresh = false;
      try {
        var data = ReadMetrics(ExistingData);
        double age = MonitorSample.Now - (double)data["ts"];
        fresh = Math.Abs(age) < 5;
        info["osh_power"] = data;
        info["age_seconds"] = Math.Round(age, 2);
      } catch (Exception ex) { info["error"] = ex.Message; }
      info["fresh"] = fresh;
      try {
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\OmenSuperHub"))
          info["preset"] = key?.GetValue("CurrentPreset") as string;
      } catch (Exception ex) { info["preset_error"] = ex.Message; }
      try {
        using (var query = new System.Management.ManagementObjectSearcher(
            "SELECT ProcessId, ParentProcessId FROM Win32_Process WHERE Name='OmenSuperHub.exe'"))
        using (var results = query.Get()) {
          var ids = new HashSet<uint>();
          var parents = new HashSet<uint>();
          foreach (System.Management.ManagementObject item in results) {
            using (item) {
              ids.Add((uint)item["ProcessId"]);
              parents.Add((uint)item["ParentProcessId"]);
            }
          }
          info["controller"] = ids.Overlaps(parents);
          info["process_count"] = ids.Count;
        }
      } catch (Exception ex) { info["controller_error"] = ex.Message; }
      var temps = new JObject();
      foreach (string device in new[] { "cpu", "gpu" }) {
        try {
          var path = Path.Combine(Path.GetDirectoryName(InstallPath), device + "_temp.txt");
          using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
          using (var reader = new StreamReader(stream)) {
            int n;
            if (stream.Length <= 32 && int.TryParse(reader.ReadToEnd(), out n))
              temps[device] = MonitorSample.Positive(n, 125);
          }
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
      }
      info["osh_txt"] = temps;
      Console.WriteLine(info.ToString(Newtonsoft.Json.Formatting.None));
      return fresh ? 0 : 2;
    }

    // Show the current single-line rendering inside the preview. Never create a
    // second desktop overlay or open a sensor. Allow the existing writer to replace its file.
    internal static Timer AttachPreview(Form history, string root) {
      float scale;
      using (var g = history.CreateGraphics()) scale = g.DpiX / 96f;
      var image = new PictureBox { SizeMode = PictureBoxSizeMode.AutoSize,
        Location = new Point((int)(265 * scale), (int)(18 * scale)) };
      history.Controls.Add(image);
      Action refresh = () => {
        bool wideEnough = history.ClientSize.Width >= 960 * scale;
        image.Visible = wideEnough;
        if (!wideEnough || history.WindowState == FormWindowState.Minimized) return;
        var s = new MonitorSample { Ram = MonitorSample.MemoryLoad() };
        try {
          var json = ReadMetrics(root);
          if (Math.Abs(MonitorSample.Now - (double)json["ts"]) < 5) {
            s.CpuTemp = (double?)json["cpu_temp"]; s.GpuTemp = (double?)json["gpu_temp"];
            s.CpuPower = (double?)json["cpu_power"]; s.GpuPower = (double?)json["gpu_power"];
          }
        } catch (Exception) { /* no live feed: render missing values */ }
        var old = image.Image;
        image.Image = MonitorOverlay.Render(s, scale);
        old?.Dispose();
      };
      var timer = new Timer { Interval = 1000 };
      timer.Tick += (sender, args) => refresh();
      image.Disposed += (sender, args) => image.Image?.Dispose();
      image.BringToFront();
      refresh();
      timer.Start();
      return timer;
    }

    // Same path as QLockFile in monitor.py. FileMode.CreateNew avoids following
    // a pre-existing link. If an orphaned lock file was left behind by a crashed
    // QLockFile (no active OS handle), reclaim it exclusively with DeleteOnClose.
    internal static FileStream AcquireWriter(string root) {
      const int ErrorFileExists = 80;
      try {
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return null;
        string lockPath = Path.Combine(root, "monitor.lock");
        for (int attempt = 0; attempt < 2; attempt++) {
          try {
            return new FileStream(lockPath, FileMode.CreateNew,
              FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
          } catch (IOException ex) when ((Marshal.GetHRForException(ex) & 0xFFFF) == ErrorFileExists) {
            try {
              var attr = File.GetAttributes(lockPath);
              if ((attr & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return null;
              return new FileStream(lockPath, FileMode.Open,
                FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
            } catch (FileNotFoundException) {
              continue;
            } catch (IOException) {
              return null;
            }
          }
        }
        return null;
      } catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static FileStream AcquireWriterWithRetry(string root, int timeoutMs) {
      var sw = Stopwatch.StartNew();
      while (true) {
        var lease = AcquireWriter(root);
        if (lease != null || sw.ElapsedMilliseconds >= timeoutMs) return lease;
        System.Threading.Thread.Sleep(200);
      }
    }

    static bool LegacyReaderRunning() {
      try {
        int id;
        if (!int.TryParse(File.ReadAllText(Path.Combine(ExistingData, "monitor.pid")).Trim(), out id)) return false;
        using (var p = Process.GetProcessById(id)) {
          return p.ProcessName.StartsWith("python", StringComparison.OrdinalIgnoreCase);
        }
      } catch (ArgumentException) { return false; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception) { return true; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int StartController(string[] args) {
      Program.RunController(args);
      return 0;
    }
  }
}
