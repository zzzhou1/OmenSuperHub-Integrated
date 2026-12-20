using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Hp.Bridge.Client.SDKs.PerformanceControl.DataStructure;
using HP.Omen.Core.Common.NVidiaApi;
using HP.Omen.Core.Model.Device.Enums;
using HP.Omen.Core.Model.Device.Models;
using Microsoft.Win32;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;
using static HP.Omen.Core.Model.Device.Models.GraphicsSwitcherHelper;
using static OmenSuperHub.GpuAppManager;
using static OmenSuperHub.OmenHardware;
using static OmenSuperHub.OmenLighting;
using LibreComputer = LibreHardwareMonitor.Hardware.Computer;
using LibreHardwareType = LibreHardwareMonitor.Hardware.HardwareType;
using LibreIHardware = LibreHardwareMonitor.Hardware.IHardware;
using LibreISensor = LibreHardwareMonitor.Hardware.ISensor;
using LibreSensorType = LibreHardwareMonitor.Hardware.SensorType;

namespace OmenSuperHub {
  static partial class Program {
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    // ── 低级鼠标钩子（用于托盘图标滚轮切换预设）──────────────────────────
    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    static extern IntPtr GetModuleHandle(string lpModuleName);

    // Shell_NotifyIconGetRect：获取托盘图标的屏幕矩形
    [StructLayout(LayoutKind.Sequential)]
    struct NOTIFYICONIDENTIFIER {
      public uint cbSize;
      public IntPtr hWnd;
      public uint uID;
      public Guid guidItem;
    }

    [DllImport("shell32.dll", SetLastError = true)]
    static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconRect);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT {
      public Point pt;
      public int mouseData;
      public int flags;
      public int time;
      public IntPtr dwExtraInfo;
    }

    const int WH_MOUSE_LL = 14;
    const int WM_MOUSEWHEEL = 0x020A;

    static IntPtr _mouseHook = IntPtr.Zero;
    static LowLevelMouseProc _mouseHookProc; // 防止 GC 回收委托
    static Control _invokeTarget;            // 专用 marshal 控件（句柄在安装钩子前已创建）

    static byte currentAnimSpeed = 1, currentAnimDirection = 0, currentAnimTheme = 0, currentAnimEffect = 2;
    // 单键RGB当前选中状态（用于菜单勾选，null/-1 表示未选择）
    static string perKeyStaticColorSel = null;
    static string perKeyAnimationSel = null;
    static int perKeyBrightnessSel = -1;
    // 四分区/灯条颜色选择状态（key = device tag, value = 颜色名称；null 表示自定义或未选）
    static string zoneGlobalColorSel_Keyboard = null;
    static string zoneGlobalColorSel_LightBar = null;
    static string[] zoneColorSel_Keyboard = new string[4];
    static string[] zoneColorSel_LightBar = new string[4];
    // 四分区/灯条 WMI 协议选择（默认 BasicFourZone；用户可在菜单中切换并持久化）
    static LightingControlInterface kbControlInterface = LightingControlInterface.BasicFourZone;
    static LightingControlInterface lbControlInterface = LightingControlInterface.Dojo;
    static int DBVersion = 2, countDB = 0, countDBInit = 10, tryTimes = 0, maxRetry = 5, CPULimitDB = 20;
    static ToolStripMenuItem performanceControlMenu, fanControlMenu;
    static int textSize = 40;
    static int countRestore = 0, gpuClock = 0, gpuCoreOverclock = -1, gpuMemoryOverclock = -1, maxFrameRate = -1, graphicsBoostClock = 0;
    static int alreadyRead = 0, alreadyReadCode = 1000;
    static readonly string[] CustomPresetKeys = CurveLibrary.Slots;
    static readonly string[] PresetOrder = { "PresetExtreme", "PresetGpuPriority", "PresetLightUse", "PresetCustom1", "PresetCustom2", "PresetCustom3", "PresetCustom4", "PresetCustom5" };
    static string currentPreset = "PresetCustom1";
    static readonly Dictionary<string, string> customPresetNames = new Dictionary<string, string> {
      { "PresetCustom1", Strings.PresetCustom1 },
      { "PresetCustom2", Strings.PresetCustom2 },
      { "PresetCustom3", Strings.PresetCustom3 },
      { "PresetCustom4", Strings.PresetCustom4 },
      { "PresetCustom5", Strings.PresetCustom5 }
    };
    static string fanTable = "cool", fanControl = "auto", tempSensitivity = "high", tppPower = "null", iccMax = "null", acLoadline = "null", cpuPower = "null", tgpPower = "on", ppabPower = "on", dState = "normal", autoStart = "off", customIcon = "original", floatingBar = "off", floatingBarLoc = "left", floatingBarScreen = "", floatingBarBg = "none", omenKey = OmenKeyActions.Default, omenKeyAppPath = "", omenKeyAppName = "", omenKeyShortcut = "", omenKeyPresetCandidates = "", dataLocalize = "off", appLanguage = "zh-CN", autoFanProtect = "on";
    static volatile bool monitorFan = false;
    static bool skipCheckedUpdate = false; // action 内拦截时置 true，阻止 CreateMenuItem 覆盖勾选
    static bool showCPUTemp = true, showCPUPower = true, showCPUFrequency = false, showGPUTemp = true, showGPUPower = true, showGPUFrequency = false;
    static bool powerOnline = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online;
    static bool monitorCPU = true, monitorGPU = true, omenKeyTriggered = false;
    static bool hasNVIDIAGpu; // 启动时一次性检测，硬件状态不会改变
    static string monitorRefreshRate = "low"; // 刷新频率：low=1s, high=0.25s
    static List<int> fanSpeedNow = new List<int> { 20, 20, 0 };
    static float respondSpeed = 0.4f;

    static int? maxCPUTemp = null;
    static int? maxGPUTemp = null;
    static float CPUTemp = 50, GPUTemp = 40, rawTempCPU = 50f, rawTempGPU = 40f;
    static float CPUPower = 0, GPUPower = 0, CPUFrequency = 0f, GPUFrequency = 0f, rawPowerCPU = 0f, rawPowerGPU = 0f, rawFrequencyCPU = 0f, rawFrequencyGPU = 0f;
    static bool rawGotGPU = false;
    static volatile bool tempReady = false;   // 子进程首次输出有效温度后置 true
    static volatile bool cpuTempReady = false; // CPU 温度已初始化给平滑值，允许参与风扇控制
    static volatile bool gpuTempReady = false; // GPU 温度已初始化给平滑值，允许参与风扇控制
    static volatile bool hwMonitorStopping = false; // 主动停止时置 true，阻止 Exited 自动重启
    static Process hwMonitorProcess;
    static StreamWriter hwMonitorIn;

    // Cache last written values to avoid unnecessary disk reads/writes
    static string lastCpuText = null, lastGpuText = null, lastFanText = null, pawnIOState = "";
    static string tempDisplayMode = "smoothed"; // 温度显示方式：smoothed=平滑值, raw=原始值
    static int? platformMaxFanSpeed = null; // 平台最大转速（RPM），由LoadDefaultFanConfig获取后缓存
    static SortedDictionary<float, int> CPUTempFanMap = new SortedDictionary<float, int>();
    static SortedDictionary<float, int> GPUTempFanMap = new SortedDictionary<float, int>();
    static System.Threading.Timer fanControlTimer;
    static System.Timers.Timer tooltipUpdateTimer; // Timer for updating tooltip
    static System.Windows.Forms.Timer checkFloatingTimer, optimiseTimer;
    static NotifyIcon trayIcon;
    static ToolStripMenuItem irSensorMenu;
    static ToolStripMenuItem ambientSensorMenu;
    static ToolStripMenuItem pchSensorMenu;
    static ToolStripMenuItem vrSensorMenu;
    static ToolStripTrackBar fanTrackBar, cpuPowerTrackBar, tppTrackBar, gpuCoreOverclockTrackBar, gpuMemoryOverclockTrackBar, gpuClockTrackBar, maxFrameRateTrackBar, textSizeTrackBar;
    static ToolStripMenuItem fanValueLabel, cpuPowerValueLabel, tppValueLabel, gpuCoreOverclockValueLabel, gpuMemoryOverclockValueLabel, gpuClockValueLabel, maxFrameRateValueLabel, textSizeLabel;

    static bool Is3FanNb = false, isFanCleanSupported = false, isFanLegacyCleanSupported = false;
    static bool isSysInfoMenuOpen = false;
    static string systemSSID, sku, biosVersion;
    static bool supportAni = false, supportDojo = false, supportLightbar = false, supportHotSwitch = false;
    static bool isCPUPowerControlSupported = false, isAmbientSensorSupported = false;
    static DeviceEnums.DeviceType deviceType;
    static string deviceDisplayName;
    static int cycleNumber;
    static PlatformSettings platformSettings;
    static GraphicsSwitcherMode NvGraphicsMode;
    static NbKeyboardLightingType kbType;
    static SynchronizationContext uiContext;
    //static Stopwatch sw = Stopwatch.StartNew();

    [STAThread]
    internal static void RunController(string[] args) {
      //Console.WriteLine($"0.1: {sw.ElapsedMilliseconds}ms");
      if (args.Length > 0 && args[0] == "--hwmonitor") {
        RunHardwareMonitor();
        return;
      }

      // ── 静默重启模式：由任务计划登录触发器调用
      if (args.Length > 0 && args[0] == "--relaunch") {
        // 终止其他已有实例
        var currentId = Process.GetCurrentProcess().Id;
        foreach (var proc in Process.GetProcessesByName("OmenSuperHub")) {
          using (proc) {
            if (proc.Id == currentId) continue;
            string procPath = TryGetProcessImagePath(proc);
            if (!string.Equals(procPath, Application.ExecutablePath,
                               StringComparison.OrdinalIgnoreCase)) continue;
            try { proc.Kill(); proc.WaitForExit(3000); } catch { }
          }
        }
        // 启动新实例（不带参数，走正常流程）
        Process.Start(new ProcessStartInfo {
          FileName = Application.ExecutablePath,
          WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
          UseShellExecute = true
        });
        return; // 本实例立即退出，不做任何初始化
      }

      bool isNewInstance;
      using (Mutex mutex = new Mutex(true, "MyUniqueAppMutex", out isNewInstance)) {
        if (!isNewInstance) {
          try { isNewInstance = mutex.WaitOne(3000, false); }
          catch (AbandonedMutexException) { isNewInstance = true; }
          if (!isNewInstance) return;
        }

        bool interactive = IntegratedEntry.IsInteractiveSession();
        try {
          if (interactive) {
            using (var lease = IntegratedEntry.AcquireWriterWithRetry(MonitorRoot, 5000)) {
              if (lease == null) {
                Logger.Error("监控目录正被占用或无法写入。为避免两个程序同时采集，已取消启动。");
                MessageBox.Show("监控目录正被占用或无法写入。为避免两个程序同时采集，已取消启动。", "OMEN");
                return;
              }
              RunSession(true);
            }
          } else {
            // Session 0 / SYSTEM boot task: avoid holding user monitor.lock or
            // writing history with SYSTEM's empty HKCU profile before logon.
            RunSession(false);
          }
        } finally {
          try { mutex.ReleaseMutex(); } catch { }
        }
      }
      RestartRestoredSession();
    }

    static string TryGetProcessImagePath(Process proc) {
      try { return proc.MainModule.FileName; } catch { }
      const uint ProcessQueryLimitedInformation = 0x1000;
      IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
      if (handle == IntPtr.Zero) return null;
      try {
        int cap = 1024;
        var sb = new System.Text.StringBuilder(cap);
        return QueryFullProcessImageName(handle, 0, sb, ref cap) ? sb.ToString() : null;
      } finally {
        CloseHandle(handle);
      }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    static void RunSession(bool interactive) {
        if (Environment.OSVersion.Version.Major >= 6) {
          SetProcessDPIAware();
        }

        AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler(CurrentDomain_UnhandledException);
        Application.ThreadException += new ThreadExceptionEventHandler(Application_ThreadException);

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;

        Version version = Assembly.GetExecutingAssembly().GetName().Version;
        string versionString = version.ToString().Replace(".", "");
        alreadyReadCode = new Random(int.Parse(versionString)).Next(1000, 10000);

        // 读取 deviceDisplayName / cycleNumber / deviceType / supportDojo / systemSSID / alreadyRead
        LoadDeviceInfoFromRegistry();
        //Console.WriteLine($"0.2: {sw.ElapsedMilliseconds}ms");
        // 每版本仅显示一次
        if (interactive && alreadyRead != alreadyReadCode) {
          string validationResult = Validation(deviceDisplayName);
          if (validationResult == Strings.ValidationUnsupported) {
            var result = MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.ProductUnsupported, Strings.Warning, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (result != DialogResult.OK)
              return; // 退出程序
          } else if (validationResult == Strings.ValidationUnsupportedHPProduct) {
            var result = MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.ProductUnsupportedHP, Strings.Warning, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (result != DialogResult.OK)
              return; // 退出程序
          } else if (validationResult == Strings.ValidationOldOmenProduct) {
            var result = MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.ProductOldOmen, Strings.Warning, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (result != DialogResult.OK)
              return; // 退出程序
          }
        }

        var t1 = Task.Run(() => {
          //Console.WriteLine($"1.1: {sw.ElapsedMilliseconds}ms");
          platformSettings = PerformanceControlHelper.GetPlatformSettings(deviceType.ToString(), sku);
          //Console.WriteLine($"1.2: {sw.ElapsedMilliseconds}ms");

          if (platformSettings != null) {
            currentPreset = "PresetExtreme";
            isCPUPowerControlSupported = true;
          }
          //isCPUPowerControlSupported = IsPowerControlSupported(deviceType); // 似乎不准确
          InitPlatformMaxFanSpeed();
          InitMaxTemp();
        });
        var t2 = Task.Run(() => {
          biosVersion = GetBiosVersion();
        });
        var t3 = Task.Run(() => {
          hasNVIDIAGpu = HasNvidiaGpu();
          if (hasNVIDIAGpu) {
            ExtractAndPreloadNativeDll("NvidiaApi.dll");
            maxFrameRate = NvApiWrapper.NVAPI_GetMaxFrameRate();
            graphicsBoostClock = GetGraphicsBoostClock();
          }
        });
        var t4 = Task.Run(() => kbType = GetKeyboardType());
        var t5 = Task.Run(() => NvGraphicsMode = GetGfxMode());
        var t6 = Task.Run(() => {
          SetUnleashMode(); // 固定为释放全部性能模式
          Is3FanNb = IsThreeFanSupported();
        });
        var t7 = Task.Run(() => {
          isFanCleanSupported = IsCleanCreekSupported();
          isFanLegacyCleanSupported = IsLegacyCleanCreekSupported();
        });
        var t8 = Task.Run(() => {
          getOmenKeyTask();
          if (supportDojo && IsLightBarPlatform())
            supportLightbar = true;
        });
        var t9 = Task.Run(() => {
          SetBrowserEmulationForWebBrowser();
          int irTemp = GetSensorTemperature(0);
          int ambientTemp = GetSensorTemperature(1);
          isAmbientSensorSupported = ambientTemp > 1 && irTemp != ambientTemp;
        });

        Task.WaitAll(t1, t2, t3, t4, t5, t6, t7, t8, t9);

        if (FourZoneSupportHelper.IsAnimationSupported(kbType, deviceType, cycleNumber)) {
          supportAni = true;
        }

        LoadLanguageSetting();  // 必须在 InitTrayIcon 之前，使菜单使用正确语言
        InitTrayIcon();
        uiContext = SynchronizationContext.Current;

        optimiseTimer = new System.Windows.Forms.Timer();
        optimiseTimer.Interval = 30000;
        optimiseTimer.Tick += (s, e) => optimiseSchedule();
        optimiseTimer.Start();

        // 立即执行一次
        optimiseSchedule();

        // Main loop to query CPU and GPU temperature every second
        fanControlTimer = new System.Threading.Timer((e) => {
          if (fanControl != "auto" || IsFanCleaning) return;
          int fanSpeed = GetFanSpeedForTemperature() / 100;
          if (fanSpeed < 0) return;
          lock (fanCommandLock) {
            if (fanControl != "auto" || IsFanCleaning) return;
            int s0, s1;
            lock (fanSpeedNow) { s0 = fanSpeedNow[0]; s1 = fanSpeedNow[1]; }
            if (Math.Abs(fanSpeed - s0) > 1 || Math.Abs(fanSpeed - s1) > 1) {
              SetFanLevel(fanSpeed, fanSpeed, Is3FanNb);
              if (!monitorFan) {
                lock (fanSpeedNow) { fanSpeedNow[0] = fanSpeed; fanSpeedNow[1] = fanSpeed; }
              }
            }
          }
        }, null, 100, 1000);

        checkFloatingTimer = new System.Windows.Forms.Timer();
        checkFloatingTimer.Interval = 100;
        checkFloatingTimer.Tick += (s, e) => HandleOmenKeyAction();
        checkFloatingTimer.Start();

        RestoreConfig();

        if (interactive && alreadyRead != alreadyReadCode) {
          HelpForm.Instance.Show();
          alreadyRead = alreadyReadCode;
          SaveConfig("AlreadyRead");
        }

        SystemEvents.PowerModeChanged += new PowerModeChangedEventHandler(OnPowerChange);

        Logger.Info($"version: {version}");
        if (interactive) { StartIntegratedMonitor(); StartPhaseOne(); }
        try { Application.Run(); }
        finally { StopIntegratedMonitor(); }
    }

    static HelpForm DialogOwner => Application.OpenForms.OfType<HelpForm>().FirstOrDefault();

    private static void SetBrowserEmulationForWebBrowser() {
      string appName = Process.GetCurrentProcess().ProcessName + ".exe";
      using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION")) {
        key?.SetValue(appName, 11001, RegistryValueKind.DWord);
      }
    }

    static string QueryWmiString(string wql, string prop, bool trim = false) {
      using (var searcher = new ManagementObjectSearcher(wql))
      using (var collection = searcher.Get())
        foreach (ManagementObject obj in collection) {
          string val = obj[prop]?.ToString();
          return val == null ? "未知" : (trim ? val.Trim() : val);
        }
      return "未知";
    }

    static string GetBiosVersion() => QueryWmiString("SELECT SMBIOSBIOSVersion FROM Win32_BIOS", "SMBIOSBIOSVersion");
    static string GetCpuModel() => QueryWmiString("SELECT Name FROM Win32_Processor", "Name", true);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    private static void ExtractAndPreloadNativeDll(string dllName) {
      var currentAssembly = Assembly.GetExecutingAssembly();

      // 在嵌入资源中查找（资源名通常是 "命名空间.文件名"）
      var resourceName = currentAssembly
          .GetManifestResourceNames()
          .FirstOrDefault(r => r.EndsWith(dllName, StringComparison.OrdinalIgnoreCase));

      if (resourceName == null) {
        throw new FileNotFoundException($"嵌入资源中找不到 {dllName}");
      }

      // 释放到程序目录（或 Temp 目录）
      string outputPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, dllName);

      if (!File.Exists(outputPath)) {
        using (var stream = currentAssembly.GetManifestResourceStream(resourceName))
        using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write)) {
          stream.CopyTo(fs);
        }
      }

      // 提前加载，之后 DllImport 会自动复用
      IntPtr handle = LoadLibrary(outputPath);
      if (handle == IntPtr.Zero) {
        Logger.Error($"LoadLibrary 失败，错误码: {Marshal.GetLastWin32Error()}");
      } else {
        supportHotSwitch = true;
      }
    }

    private static Assembly ResolveEmbeddedAssembly(object sender, ResolveEventArgs args) {
      var assemblyName = new AssemblyName(args.Name).Name + ".dll";

      var currentAssembly = Assembly.GetExecutingAssembly();

      var resourceName = currentAssembly
          .GetManifestResourceNames()
          .FirstOrDefault(r => r.EndsWith(assemblyName, StringComparison.OrdinalIgnoreCase));

      if (resourceName == null)
        return null;

      using (var stream = currentAssembly.GetManifestResourceStream(resourceName)) {
        if (stream == null)
          return null;

        var buffer = new byte[stream.Length];
        stream.Read(buffer, 0, buffer.Length);

        return Assembly.Load(buffer);
      }
    }

    [HandleProcessCorruptedStateExceptions]
    static void RunHardwareMonitor() {
      bool isEnabled = false;
      int topologyVersion = 1;
      var computer = new LibreComputer();
      try {
        computer.Open();
      } catch (Exception ex) {
        Console.Error.WriteLine("CRASH: Open failed - " + ex.Message);
        Environment.Exit(1);
      }
      int sleepMs = 1000;

      var readThread = new Thread(() => {
        while (true) {
          string line = Console.ReadLine();
          if (line == null) Environment.Exit(0);
          if (line == "GPU:ON") {
            isEnabled = false;
            computer.IsGpuEnabled = true;
            Interlocked.Increment(ref topologyVersion);
            isEnabled = true;
          } else if (line == "GPU:OFF") {
            computer.IsGpuEnabled = false;
            Interlocked.Increment(ref topologyVersion);
          } else if (line == "CPU:ON") {
            isEnabled = false;
            computer.IsCpuEnabled = true;
            Interlocked.Increment(ref topologyVersion);
            isEnabled = true;
          } else if (line == "CPU:OFF") {
            computer.IsCpuEnabled = false;
            Interlocked.Increment(ref topologyVersion);
          } else if (line.StartsWith("INTERVAL:") && int.TryParse(line.Substring(9), out int ms) && ms > 0) {
            sleepMs = ms;
          }
        }
      });
      readThread.IsBackground = true;
      readThread.Start();

      float tCpu = 50, pCpu = 0, tGpu = 40, pGpu = 0;

      while (!isEnabled) Thread.Sleep(1);
      Thread.Sleep(1);
      while (!isEnabled) Thread.Sleep(1);

      int cachedVer = -1;
      var activeHw = new List<LibreIHardware>(4);
      LibreISensor sCpuTemp = null, sCpuPower = null, sCpuClock = null;
      LibreISensor sGpuTemp = null, sGpuPower = null, sGpuClock = null;
      var lineBuf = new System.Text.StringBuilder(96);

      while (true) {
        bool gGpu = false;
        float fCpu = 0, fGpu = 0;
        try {
          int curVer = Volatile.Read(ref topologyVersion);
          if (curVer != cachedVer) {
            cachedVer = curVer;
            activeHw.Clear();
            sCpuTemp = sCpuPower = sCpuClock = sGpuTemp = sGpuPower = sGpuClock = null;
            bool exactCpuClockFound = false;
            foreach (LibreIHardware hw in computer.Hardware) {
              if (hw.HardwareType != LibreHardwareType.Cpu && hw.HardwareType != LibreHardwareType.GpuNvidia && hw.HardwareType != LibreHardwareType.GpuAmd) continue;
              activeHw.Add(hw);
              foreach (LibreISensor sensor in hw.Sensors) {
                if (hw.HardwareType == LibreHardwareType.Cpu) {
                  if (sensor.SensorType == LibreSensorType.Temperature && (sensor.Name.Contains("Package") || sensor.Name.Contains("Tctl/Tdie")))
                    sCpuTemp = sensor;
                  else if (sensor.SensorType == LibreSensorType.Power && sensor.Name.Contains("Package"))
                    sCpuPower = sensor;
                  else if (sensor.SensorType == LibreSensorType.Clock) {
                    if (sensor.Name == "CPU Core" || sensor.Name == "CPU Core #1") {
                      sCpuClock = sensor;
                      exactCpuClockFound = true;
                    } else if (!exactCpuClockFound && sCpuClock == null && sensor.Name != "Bus Speed") {
                      sCpuClock = sensor;
                    }
                  }
                } else {
                  if (sensor.SensorType == LibreSensorType.Temperature && sensor.Name == "GPU Core")
                    sGpuTemp = sensor;
                  else if (sensor.SensorType == LibreSensorType.Power && sensor.Name == "GPU Package")
                    sGpuPower = sensor;
                  else if (sensor.SensorType == LibreSensorType.Clock && sensor.Name == "GPU Core")
                    sGpuClock = sensor;
                }
              }
            }
          }

          for (int i = 0; i < activeHw.Count; i++) {
            try {
              activeHw[i].Update();
            } catch (Exception ex) {
              Console.Error.WriteLine("CRASH: Update failed - " + ex.Message);
              Environment.Exit(1);
            }
          }
          try {
            if (sCpuTemp != null) tCpu = sCpuTemp.Value.GetValueOrDefault();
            if (sCpuPower != null) pCpu = sCpuPower.Value.GetValueOrDefault();
            if (sCpuClock != null && sCpuClock.Value.HasValue) fCpu = sCpuClock.Value.GetValueOrDefault();
            if (sGpuTemp != null) tGpu = sGpuTemp.Value.GetValueOrDefault();
            if (sGpuPower != null) {
              if (sGpuPower.Value.HasValue) { pGpu = sGpuPower.Value.GetValueOrDefault(); gGpu = true; }
              else { pGpu = -1; gGpu = false; }
            }
            if (sGpuClock != null && sGpuClock.Value.HasValue) fGpu = sGpuClock.Value.GetValueOrDefault();
          } catch { }

          lineBuf.Clear();
          lineBuf.Append(tCpu.ToString("F2", CultureInfo.InvariantCulture)).Append(';')
            .Append(pCpu.ToString("F2", CultureInfo.InvariantCulture)).Append(';')
            .Append(tGpu.ToString("F2", CultureInfo.InvariantCulture)).Append(';')
            .Append(pGpu.ToString("F2", CultureInfo.InvariantCulture)).Append(';')
            .Append(gGpu ? '1' : '0').Append(';')
            .Append(fCpu.ToString("F2", CultureInfo.InvariantCulture)).Append(';')
            .Append(fGpu.ToString("F2", CultureInfo.InvariantCulture));
          Console.WriteLine(lineBuf.ToString());
        } catch (Exception ex) {
          Console.Error.WriteLine("CRASH: " + ex.Message);
          Environment.Exit(1);
        }
        Thread.Sleep(sleepMs);
      }
    }

    static void StartHardwareMonitor() {
      if (monitorClosing || monitorSleeping) return;
      if (hwMonitorProcess != null && !hwMonitorProcess.HasExited) return;

      hwMonitorStopping = false;
      InvalidateReadings();
      hwMonitorProcess?.Dispose();
      Interlocked.Exchange(ref childStarted, monitorClock.ElapsedMilliseconds);
      hwMonitorProcess = new Process {
        StartInfo = new ProcessStartInfo {
          FileName = Application.ExecutablePath,
          Arguments = "--hwmonitor",
          UseShellExecute = false,
          RedirectStandardInput = true,
          RedirectStandardOutput = true,
          RedirectStandardError = true,
          CreateNoWindow = true,
          WindowStyle = ProcessWindowStyle.Hidden
        }
      };

      hwMonitorProcess.OutputDataReceived += (s, e) => {
        int epoch = Volatile.Read(ref powerEpoch);
        if (hwMonitorStopping || !ReferenceEquals(s, hwMonitorProcess) || string.IsNullOrEmpty(e.Data)) return;
        if (e.Data.StartsWith("CRASH:", StringComparison.Ordinal)) return;
        lock (powerGate) {
          if (monitorClosing || monitorSleeping || epoch != powerEpoch || hwMonitorStopping
              || !ReferenceEquals(s, hwMonitorProcess)) return;
          var frame = RecordMonitorFrameLine(e.Data);
          if (frame == null) return;
          // Reuse the validated sample. A single NaN would otherwise permanently
          // poison the moving average, even when the next readings are valid.
          if (frame.Cpu.HasValue) rawTempCPU = (float)frame.Cpu.Value;
          if (frame.Gpu.HasValue) rawTempGPU = (float)frame.Gpu.Value;
          rawPowerCPU = (float)frame.CpuW.GetValueOrDefault();
          rawPowerGPU = (float)frame.GpuW.GetValueOrDefault();
          rawGotGPU = frame.GotGpu;
          rawFrequencyCPU = (float)frame.CpuMHz.GetValueOrDefault();
          rawFrequencyGPU = (float)frame.GpuMHz.GetValueOrDefault();
          // 首次收到数据时，初始化对应传感器的平滑温度
          if (!cpuTempReady && monitorCPU && frame.Cpu.HasValue) {
            smoothedCPUTemp = rawTempCPU;
            cpuTempReady = true;
          }
          if (!gpuTempReady && monitorGPU && rawGotGPU && frame.Gpu.HasValue) {
            smoothedGPUTemp = rawTempGPU;
            gpuTempReady = true;
          }
          if (!rawGotGPU) {
            gpuTempReady = false;
            GPUTemp = 40;
            GPUPower = 0;
            rawFrequencyGPU = 0f;
            GPUFrequency = 0f;
          }

          if (tempReady) return;
          tempReady = true;
        }
        // 首次获取到数据立即刷新
        if (monitorSleeping || epoch != Volatile.Read(ref powerEpoch)) return;
        try {
          QueryHardware();
        } catch (Exception ex) {
          Logger.Error($"[UpdateTooltip] QueryHardware 异常: {ex.Message}");
        }
        UpdateTrayIconText();
        if (customIcon == "dynamic") UpdateDynamicIcon();
      };

      hwMonitorProcess.ErrorDataReceived += (s, e) => {
        if (hwMonitorStopping || !ReferenceEquals(s, hwMonitorProcess) || string.IsNullOrEmpty(e.Data)) return;
        Logger.Error("HardwareMonitor [HWMonitor ERR] " + e.Data);
      };

      hwMonitorProcess.EnableRaisingEvents = true;
      hwMonitorProcess.Exited += (s, e) => {
        if (hwMonitorStopping || !ReferenceEquals(s, hwMonitorProcess)) return;
        InvalidateReadings();
        //Logger.Info("StartHardwareMonitor [HWMonitor] 进程退出，准备重启...");
        System.Threading.Tasks.Task.Delay(3000).ContinueWith(_ => {
          if (monitorClosing || hwMonitorStopping || !ReferenceEquals(s, hwMonitorProcess)) return;
          uiContext?.Post(state => {
            if (!monitorClosing && !hwMonitorStopping && (monitorCPU || monitorGPU)
                && ReferenceEquals(s, hwMonitorProcess)) StartHardwareMonitor();
          }, null);
        });
      };

      try {
        hwMonitorProcess.Start();
        hwMonitorIn = hwMonitorProcess.StandardInput;
        hwMonitorProcess.BeginOutputReadLine();
        hwMonitorProcess.BeginErrorReadLine(); // 必须读取错误流避免死锁
        SetGpuMonitorState(monitorGPU);
        SetCpuMonitorState(monitorCPU);
        SetMonitorInterval(monitorRefreshRate == "high" ? 250 : 1000);
      } catch (Exception ex) {
        Logger.Error("Sensor reader failed to start: " + ex.Message);
        var failed = hwMonitorProcess;
        try { if (!failed.HasExited) failed.Kill(); } catch { }
        hwMonitorProcess = null;
        hwMonitorIn = null;
        InvalidateReadings();
        ScheduleReaderRetry();
        failed?.Dispose();
      }
    }

    static void SendMonitorCommand(string cmd) {
      if (hwMonitorIn != null && hwMonitorProcess != null && !hwMonitorProcess.HasExited) {
        try { hwMonitorIn.WriteLine(cmd); } catch { }
      }
    }

    static void SetGpuMonitorState(bool enable) => SendMonitorCommand(enable ? "GPU:ON" : "GPU:OFF");
    static void SetCpuMonitorState(bool enable) => SendMonitorCommand(enable ? "CPU:ON" : "CPU:OFF");
    static void SetMonitorInterval(int ms) => SendMonitorCommand($"INTERVAL:{ms}");

    static void StopHardwareMonitor() {
      hwMonitorStopping = true;
      InvalidateReadings();
      if (hwMonitorProcess != null && !hwMonitorProcess.HasExited) {
        try { hwMonitorProcess.Kill(); } catch { hwMonitorStopping = false; }
      }
    }

    static int flagStart = 0;
    static void optimiseSchedule() {
      // 延时等待风扇恢复响应
      if (flagStart < 5) {
        flagStart++;
        lock (fanCommandLock) {
          if (!IsFanCleaning) {
            if (fanControl.Contains("max")) {
              SetMaxFanSpeedOn();
            } else if (fanControl.Contains(" RPM")) {
              SetMaxFanSpeedOff();
              if (TryParseSuffixedInt(fanControl, " RPM", 0, 12000, out int rpmValue))
                SetFanLevel(rpmValue / 100, rpmValue / 100, Is3FanNb);
            }
          }
        }
      }

      //定时通信避免功耗锁定
      if (GetFanCount(out bool ocp, out bool otp)) {
        if (ocp || otp) {
          Logger.Info($"BIOS 保护状态 - 过流: {ocp}, 过温: {otp}");
        }
      } else {
        Logger.Error("无法读取 BIOS 保护状态");
      }
    }

    static void OnPowerChange(object s, PowerModeChangedEventArgs e) {
      MonitorPowerChanged(e.Mode);
      // 休眠重新启动
      if (e.Mode == PowerModes.Resume) {
        Logger.Info("系统已恢复启动。");
        GetFanCount(out bool ocp, out bool otp);

        tooltipUpdateTimer.Start();
      }

      // 检查电源模式是否发生变化
      if (e.Mode == PowerModes.StatusChange) {
        // 获取当前电源连接状态
        var powerLineStatus = SystemInformation.PowerStatus.PowerLineStatus;
        if (powerOnline != (powerLineStatus == PowerLineStatus.Online)) {
          powerOnline = powerLineStatus == PowerLineStatus.Online;
          if (powerOnline) {
            Logger.Info("笔记本已连接到电源。");
            RestorePowerConfig();
          } else {
            Logger.Info("笔记本已断开电源。");
          }
        }
      }
    }

    // ── 托盘图标滚轮钩子 ─────────────────────────────────────────────────
    static void InstallTrayScrollHook() {
      if (_mouseHook != IntPtr.Zero) return;

      // 创建专用 marshal 控件并强制创建窗口句柄，确保 BeginInvoke 可用
      _invokeTarget = new Control();
      _invokeTarget.CreateControl(); // 强制创建 HWND

      _mouseHookProc = TrayScrollHookProc;
      _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, GetModuleHandle(null), 0);
    }

    static void UninstallTrayScrollHook() {
      if (_mouseHook == IntPtr.Zero) return;
      UnhookWindowsHookEx(_mouseHook);
      _mouseHook = IntPtr.Zero;
      _invokeTarget?.Dispose();
      _invokeTarget = null;
    }

    static readonly FieldInfo NotifyIconWindowField = typeof(NotifyIcon).GetField("window", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly FieldInfo NotifyIconIdField = typeof(NotifyIcon).GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);
    static readonly uint NotifyIconIdSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER));

    // 获取托盘图标屏幕矩形；失败时返回 Rectangle.Empty
    static Rectangle GetTrayIconRect() {
      try {
        var icon = trayIcon;
        if (icon == null || NotifyIconWindowField == null) return Rectangle.Empty;
        var nativeWindow = NotifyIconWindowField.GetValue(icon) as System.Windows.Forms.NativeWindow;
        if (nativeWindow == null) return Rectangle.Empty;
        uint id = NotifyIconIdField != null ? (uint)(int)NotifyIconIdField.GetValue(icon) : 1u;

        var nid = new NOTIFYICONIDENTIFIER {
          cbSize = NotifyIconIdSize,
          hWnd = nativeWindow.Handle,
          uID = id
        };
        RECT rc;
        if (Shell_NotifyIconGetRect(ref nid, out rc) == 0)
          return Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom);
      } catch { }
      return Rectangle.Empty;
    }

    static bool IsPointNearTaskbar(Point pt) {
      var screen = Screen.FromPoint(pt);
      var work = screen.WorkingArea;
      var bounds = screen.Bounds;
      if (work != bounds) return !work.Contains(pt);
      // Auto-hide taskbar: only query Shell when cursor is within 80px of a screen edge.
      const int margin = 80;
      return pt.X < bounds.Left + margin || pt.X > bounds.Right - margin ||
             pt.Y < bounds.Top + margin || pt.Y > bounds.Bottom - margin;
    }

    static IntPtr TrayScrollHookProc(int nCode, IntPtr wParam, IntPtr lParam) {
      if (nCode >= 0 && (int)wParam == WM_MOUSEWHEEL) {
        var info = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
        if (IsPointNearTaskbar(info.pt)) {
          Rectangle iconRect = GetTrayIconRect();
          if (!iconRect.IsEmpty && iconRect.Contains(info.pt)) {
            int delta = (short)((info.mouseData >> 16) & 0xFFFF);
            bool up = delta > 0;
            _invokeTarget?.BeginInvoke(new Action(() => CyclePresetByScroll(up)));
          }
        }
      }
      return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    // scrollUp=true 向上滚（候选列表向前）；false 向下滚（向后）
    static void CyclePresetByScroll(bool scrollUp) {
      if (trayIcon?.ContextMenuStrip != null && trayIcon.ContextMenuStrip.Visible) return;
      CyclePresetCandidate(scrollUp ? -1 : 1);
    }

    static void TrayIcon_MouseClick(object sender, MouseEventArgs e) {
      if (e.Button == MouseButtons.Left) {
        OpenControlCenter();
      } else if (e.Button == MouseButtons.Middle) {
        ToggleFloatingBar();
      }
    }

    static bool CheckCustomIcon() {
      string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "custom.ico");
      if (File.Exists(iconPath)) return true;
      MessageBox.Show(DialogOwner, Strings.NoCustomIcon, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
      return false;
    }

    static void SetCustomIcon() {
      lastDynamicTemp = int.MinValue;
      if (CheckCustomIcon()) {
        trayIcon.Icon = new Icon(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "custom.ico"));
      }
    }

    static int lastDynamicTemp = int.MinValue;
    static Font dynamicIconFont;
    static Font DynamicIconFont => dynamicIconFont ?? (dynamicIconFont = new Font("Arial", 45.5f, FontStyle.Bold));

    // 根据当前监控状态决定动态图标显示内容：
    // CPU监控开 → CPU温度；CPU关GPU开 → GPU温度；均关 → 原版图标（不改 customIcon 设置）
    static void UpdateDynamicIcon() {
      if (customIcon != "dynamic") return;
      if (trayIcon?.ContextMenuStrip != null && trayIcon.ContextMenuStrip.Visible) return;
      if (monitorCPU || monitorGPU) {
        int temp = monitorCPU ? (int)CPUTemp : (int)GPUTemp;
        if (temp == lastDynamicTemp) return;
        lastDynamicTemp = temp;
        GenerateDynamicIcon(temp);
      } else if (lastDynamicTemp != int.MinValue + 1) {
        lastDynamicTemp = int.MinValue + 1;
        trayIcon.Icon = Properties.Resources.smallfan;
      }
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    extern static bool DestroyIcon(IntPtr handle);
    static void GenerateDynamicIcon(int number) {
      Size iconSize = SystemInformation.IconSize;
      int width = iconSize.Width * 2;
      int height = iconSize.Height * 2;

      using (Bitmap bitmap = new Bitmap(width, height))
      using (Graphics graphics = Graphics.FromImage(bitmap)) {
        graphics.Clear(Color.Transparent);
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        string text = number.ToString("00");
        SizeF textSize = graphics.MeasureString(text, DynamicIconFont);
        float x = (width - textSize.Width) / 2;
        float y = (height - textSize.Height) / 8;
        graphics.DrawString(text, DynamicIconFont, Brushes.Tan, x, y);

        IntPtr hIcon = bitmap.GetHicon();
        Icon newIcon = Icon.FromHandle(hIcon);
        Icon oldIcon = trayIcon.Icon;
        trayIcon.Icon = newIcon;
        if (oldIcon != null && oldIcon != Properties.Resources.smallfan) oldIcon.Dispose();
        DestroyIcon(hIcon);
      }
    }


    // 状态栏定时更新任务+硬件查询+DB解锁
    static void UpdateTooltip() {
      int epoch = Volatile.Read(ref powerEpoch);
      if (monitorSleeping || monitorClosing) return;
      try {
        QueryHardware();
      } catch (Exception ex) {
        Logger.Error($"[UpdateTooltip] QueryHardware 异常: {ex.Message}");
      }

      if (monitorFan) {
        var fans = GetFanLevel(out bool validFanRead);
        lock (powerGate) {
          if (monitorSleeping || epoch != powerEpoch) return;
          fanSpeedNow = fans;
          Interlocked.Exchange(ref lastFanRead, validFanRead ? monitorClock.ElapsedMilliseconds : -10000);
        }
      }

      UpdateTrayIconText();
      //Console.WriteLine("UpdateTooltip");

      // 同步数据到本地txt
      SyncDataToTxt();


      if (customIcon == "dynamic")
        UpdateDynamicIcon();

      ToolStrip parentStrip = irSensorMenu?.GetCurrentParent();
      if (isSysInfoMenuOpen && parentStrip != null) {
        int irTemp = GetSensorTemperature(0);
        int ambientTemp = GetSensorTemperature(1);
        int pchTemp = GetSensorTemperature(2);
        int vrTemp = GetSensorTemperature(3);
        Action updateSensors = () => UpdateSensorMenuTexts(irTemp, ambientTemp, pchTemp, vrTemp);
        if (parentStrip.InvokeRequired) parentStrip.Invoke(updateSensors);
        else updateSensors();
      }

      // 启用再禁用DB驱动
      if (countDB > 0) {
        countDB--;
        // 提前判断是否符合条件
        if (CPUPower > 0 && CPUPower < CPULimitDB) {
          float[] limits = GetGpuPowerLimits();   // limits[0] = Current, limits[1] = Max
          if (!powerOnline || Math.Abs(limits[1] - limits[0]) < 1f)
            countDB = 0;
        }
        if (tryTimes == 0)
          performanceControlMenu.ToolTipText = Strings.UnavailableReasonTip(countDB + 1);
        else
          performanceControlMenu.ToolTipText = Strings.UnavailableRetryTip(countDB + 1, tryTimes, maxRetry);
        if (countDB == 0) {
          ChangeDBState(false);

          float[] limits = GetGpuPowerLimits();   // limits[0] = Current, limits[1] = Max
          // 检查显卡当前功耗限制，离电时当作解锁成功
          if (powerOnline && Math.Abs(limits[1] - limits[0]) > 1f) {
            tryTimes++;
            // 失败时重试maxRetry次
            if (tryTimes > maxRetry) {
              tryTimes = 0;
              if (CPUPower > CPULimitDB + 10)
                MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.DbUnlockCpuHighWarning, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
              else
                MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.DbUnlockFailed(limits[0]), Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
              ResetDBToNormal(enableDriver: true);
            } else {
              countDB = countDBInit;
              // 启用DB驱动
              ChangeDBState(true);
              SetGpuPowerState(true, true);
            }
          } else {
            tryTimes = 0;
            performanceControlMenu.Enabled = true;
            performanceControlMenu.ToolTipText = "";
            if (autoStart == "off") {
              MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.DbUnlockSuccessNoAutoStart, Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            //MessageBox.Show($"解锁成功！\n当前最大显卡功耗锁定为：{-powerLimits:F2} W ！", Strings.Hint, MessageBoxButtons.OK, MessageBoxIcon.Information);
          }
          if (tryTimes == 0) {
            // 恢复CPU功耗设定
            RestoreCPUPower();
            // 恢复GPU功耗设定
            SetGpuPowerState(tgpPower == "on", ppabPower == "on", dState == "normal" ? 1 : 2);
          }
        } else if (countDB == countDBInit - 1) {
          if (isCPUPowerControlSupported) SetCpuPowerLimit((byte)CPULimitDB);
        }
      }

      // 从休眠中启动后恢复配置
      if (Volatile.Read(ref countRestore) > 0) AdvanceResumeRestore(epoch, RestoreConfig);
    }

    static readonly object txtSyncLock = new object();
    static int lastCpuSyncVal = int.MinValue, lastGpuSyncVal = int.MinValue, lastFanSyncVal = int.MinValue;

    static void SyncDataToTxt() {
      if (dataLocalize != "on" || monitorSleeping || monitorClosing) return;
      bool cpuOk = cpuTempReady && CPUTemp > 0;
      bool gpuOk = gpuTempReady && GPUTemp > 0;
      bool fanOk = !monitorFan || (monitorClock.ElapsedMilliseconds - Interlocked.Read(ref lastFanRead) <= 5000);
      int cpuVal = cpuOk ? (int)Math.Round(CPUTemp) : int.MinValue;
      int gpuVal = gpuOk ? (int)Math.Round(GPUTemp) : int.MinValue;
      int fanVal = int.MinValue;
      if (fanOk) {
        var fans = fanSpeedNow;
        if (fans != null && fans.Count >= 2) fanVal = (fans[0] + fans[1]) * 50;
      }
      bool writeCpu = cpuVal != int.MinValue && cpuVal != Volatile.Read(ref lastCpuSyncVal);
      bool writeGpu = gpuVal != int.MinValue && gpuVal != Volatile.Read(ref lastGpuSyncVal);
      bool writeFan = fanVal != int.MinValue && fanVal != Volatile.Read(ref lastFanSyncVal);
      if (!writeCpu && !writeGpu && !writeFan) return;

      Task.Run(() => {
        lock (txtSyncLock) {
          string basePath = AppDomain.CurrentDomain.BaseDirectory;
          if (writeCpu) WriteSyncInt(basePath, "cpu_temp.txt", cpuVal, ref lastCpuSyncVal, ref lastCpuText);
          if (writeGpu) WriteSyncInt(basePath, "gpu_temp.txt", gpuVal, ref lastGpuSyncVal, ref lastGpuText);
          if (writeFan) WriteSyncInt(basePath, "fan_rpm.txt", fanVal, ref lastFanSyncVal, ref lastFanText);
        }
      });
    }

    static void WriteSyncInt(string basePath, string fileName, int value, ref int lastVal, ref string lastText) {
      if (value == lastVal) return;
      try {
        string text = value.ToString(CultureInfo.InvariantCulture);
        MonitorStorage.WriteTextAtomic(Path.Combine(basePath, fileName), text);
        lastVal = value;
        lastText = text;
      } catch (Exception ex) {
        Logger.Error($"Sync error when writing {fileName}: {ex.Message}");
      }
    }

    // 硬件传感器查询
    private static int _isQuerying = 0; // 防重入标志，支持 Interlocked 原子操作
    // 用于风扇查表的平滑温度（受高中低档影响）
    static float smoothedCPUTemp = 50f;
    static float smoothedGPUTemp = 40f;

    static void QueryHardware() {
      // 防止定时器重入：上次查询未完成时直接跳过本次
      if (Interlocked.CompareExchange(ref _isQuerying, 1, 0) != 0)
        return;

      try {
      float tempCPU = rawTempCPU;
      bool getGPU = false;

      if (monitorCPU && cpuTempReady) {
        CPUPower = rawPowerCPU;
        CPUFrequency = rawFrequencyCPU;
      }
      if (monitorGPU) {
        getGPU = rawGotGPU;
        if (getGPU) {
          if ((int)(rawPowerGPU * 10) == 5900)
            GPUPower = 0;
          else
            GPUPower = rawPowerGPU;
          GPUFrequency = rawFrequencyGPU;
        } else {
          GPUFrequency = 0f;
        }
      }

      // 每次调用都直接平滑（不再做1s均值），风扇响应速度由respondSpeed本身控制
      if (monitorCPU && cpuTempReady) {
        smoothedCPUTemp = tempCPU * respondSpeed + smoothedCPUTemp * (1.0f - respondSpeed);
      }
      if (monitorGPU && gpuTempReady) {
        smoothedGPUTemp = rawTempGPU * respondSpeed + smoothedGPUTemp * (1.0f - respondSpeed);
      }

      // 根据显示方式决定展示原始值或平滑值
      if (monitorCPU && cpuTempReady)
        CPUTemp = (tempDisplayMode == "raw") ? tempCPU : smoothedCPUTemp;
      if (monitorGPU && gpuTempReady)
        GPUTemp = (tempDisplayMode == "raw") ? rawTempGPU : smoothedGPUTemp;

      int currentMaxCPUTemp = maxCPUTemp ?? 97;
      bool cleaningOverheat = IsFanCleaning && smoothedCPUTemp > currentMaxCPUTemp - 2;
      if (autoFanProtect == "on" && platformMaxFanSpeed.HasValue && (monitorCPU || monitorGPU) && smoothedCPUTemp > currentMaxCPUTemp - 2 && (fanControl.Contains(" RPM") || cleaningOverheat)) {
        // 检查是否满足转速低于平台最大转速80%的条件（除尘期间过热直接接管）
        bool fanSpeedCondition = cleaningOverheat;
        if (!fanSpeedCondition && platformMaxFanSpeed.Value > 0) {
          int currentFanSpeed;
          lock (fanSpeedNow) { currentFanSpeed = (fanSpeedNow[0] + fanSpeedNow[1]) * 50; }
          fanSpeedCondition = currentFanSpeed < platformMaxFanSpeed.Value * 0.8;
        }

        if (fanSpeedCondition) {
          // Forced cooling always takes precedence over CleanCreek and custom library curves.
          var protectedSlot = currentPreset;
          var previousCurve = activeCurve;
          activeCurve = null;

          // Synchronously stop CleanCreek hardware & switch to Auto + Cool under fanCommandLock (zero gap!).
          lock (fanCommandLock) {
            if (cleaningOverheat) StopCleanCreekHardwareForProtectionLocked();
            fanTable = "cool";
            LoadFanConfig("cool.txt");
            fanControl = "auto";
            SetMaxFanSpeedOff();
            fanControlTimer.Change(0, 1000);
          }

          SaveConfig("FanTable");
          SaveConfig("FanControl");
          ReleaseProtectedCurve(protectedSlot, previousCurve);
          NotifyControlStateChanged();

          Action updateUi = () => {
            if (monitorClosing) return;
            if (cleaningOverheat) CloseFanCleanIfOpen();
            UpdateCheckedState("fanTableGroup", Strings.FanCoolMode);
            UpdateCheckedState("fanControlGroup", Strings.FanAuto);
            if (trayIcon != null) {
              trayIcon.BalloonTipTitle = Strings.HighTempBalloonTitle;
              trayIcon.BalloonTipText = Strings.HighTempBalloonText(currentMaxCPUTemp, smoothedCPUTemp);
              trayIcon.BalloonTipIcon = ToolTipIcon.Warning;
              trayIcon.ShowBalloonTip(3000);
            }
          };
          if (uiContext != null) uiContext.Post(_ => updateUi(), null);
          else updateUi();
        }
      }
      } finally {
        // 释放防重入标志
        Interlocked.Exchange(ref _isQuerying, 0);
      }
    }

    // Zero-allocation array lookup for temperature->RPM interpolation.
    static int InterpolateFanCurve(float temperature, float[] temps, int[] rpms) {
      int n = temps.Length;
      if (temperature <= temps[0]) return rpms[0];
      if (temperature >= temps[n - 1]) return rpms[n - 1];
      for (int i = 1; i < n; i++) {
        float upperKey = temps[i];
        if (temperature <= upperKey) {
          float lowerKey = temps[i - 1];
          int lowerSpeed = rpms[i - 1];
          int upperSpeed = rpms[i];
          return (int)(lowerSpeed + (upperSpeed - lowerSpeed) * (temperature - lowerKey) / (upperKey - lowerKey));
        }
      }
      return rpms[n - 1];
    }

    // Fallback when a caller mutates CPUTempFanMap/GPUTempFanMap directly (0 boxing, 0 extra lookups).
    static int GetFanSpeedForSpecificTemperature(float temperature, SortedDictionary<float, int> tempFanMap) {
      float lowerKey = 0, upperKey = 0;
      int lowerSpeed = 0, upperSpeed = 0;
      bool hasFirst = false;
      foreach (var kv in tempFanMap) {
        if (!hasFirst) {
          lowerKey = upperKey = kv.Key;
          lowerSpeed = upperSpeed = kv.Value;
          hasFirst = true;
        }
        if (kv.Key <= temperature) {
          lowerKey = upperKey = kv.Key;
          lowerSpeed = upperSpeed = kv.Value;
        } else {
          upperKey = kv.Key;
          upperSpeed = kv.Value;
          break;
        }
      }
      if (lowerKey == upperKey) return lowerSpeed;
      return (int)(lowerSpeed + (upperSpeed - lowerSpeed) * (temperature - lowerKey) / (upperKey - lowerKey));
    }

    // 根据 floatingBarScreen 获取目标显示器，找不到时回退主屏幕
    static Screen GetFloatingScreen() {
      if (!string.IsNullOrEmpty(floatingBarScreen)) {
        foreach (var s in Screen.AllScreens) {
          if (s.DeviceName == floatingBarScreen) return s;
        }
      }
      return Screen.PrimaryScreen;
    }

    static void RefreshMonitorDisplay() {
      UpdateTrayIconText();
      QueueRedraw();
    }

    static bool IsCustomPreset(string presetKey) {
      return Array.IndexOf(CustomPresetKeys, presetKey) >= 0;
    }

    static string GetDefaultCustomPresetName(string presetKey) {
      switch (presetKey) {
        case "PresetCustom1": return Strings.PresetCustom1;
        case "PresetCustom2": return Strings.PresetCustom2;
        case "PresetCustom3": return Strings.PresetCustom3;
        case "PresetCustom4": return Strings.PresetCustom4;
        case "PresetCustom5": return Strings.PresetCustom5;
        default: return presetKey;
      }
    }

    static string GetCustomPresetName(string presetKey) {
      return customPresetNames.TryGetValue(presetKey, out string name) && !string.IsNullOrWhiteSpace(name)
        ? name
        : GetDefaultCustomPresetName(presetKey);
    }

    static string GetPresetDisplayName(string presetKey) {
      switch (presetKey) {
        case "PresetExtreme": return Strings.PresetExtreme;
        case "PresetGpuPriority": return Strings.PresetGpuPriority;
        case "PresetLightUse": return Strings.PresetLightUse;
        default:
          return IsCustomPreset(presetKey) ? GetCustomPresetName(presetKey) : presetKey;
      }
    }

    static string GetCurrentPresetDisplayName() {
      return GetPresetDisplayName(currentPreset);
    }

    const int NotifyIconTextLimit = 63;

    static List<string> BuildTrayMonitorLines() {
      var lines = new List<string>();

      if (monitorCPU && (showCPUTemp || showCPUPower || showCPUFrequency)) {
        if (cpuTempReady || CPUPower > 0 || CPUFrequency > 0) {
          var cpuParts = new List<string>();
          if (showCPUTemp && cpuTempReady) cpuParts.Add($"{CPUTemp:F0}°C");
          if (showCPUPower && CPUPower > 0) cpuParts.Add($"{CPUPower:F0}W");
          if (showCPUFrequency && CPUFrequency > 0) cpuParts.Add($"{CPUFrequency / 1000f:F1}G");
          if (cpuParts.Count > 0) lines.Add($"CPU {string.Join(" ", cpuParts)}");
          else if (pawnIOState == "RUNNING") lines.Add($"CPU {Strings.MonitorPrepareLabel}");
        } else if (pawnIOState == "RUNNING") {
          lines.Add($"CPU {Strings.MonitorPrepareLabel}");
        } else if (pawnIOState.Length > 0) {
          lines.Add($"CPU PawnIO {pawnIOState}");
        }
      }

      if (monitorGPU && (showGPUTemp || showGPUPower || showGPUFrequency)) {
        if (pawnIOState == "RUNNING" && !gpuTempReady) {
          lines.Add(rawPowerGPU < 0
            ? $"GPU {Strings.GpuPoweredOff}"
            : $"GPU {Strings.MonitorPrepareLabel}");
        } else if (pawnIOState.Length > 0) {
          var gpuParts = new List<string>();
          if (showGPUTemp && gpuTempReady) gpuParts.Add($"{GPUTemp:F0}°C");
          if (showGPUPower) gpuParts.Add($"{GPUPower:F0}W");
          if (showGPUFrequency && GPUFrequency > 0) gpuParts.Add($"{GPUFrequency / 1000f:F1}G");
          if (gpuParts.Count > 0) lines.Add($"GPU {string.Join(" ", gpuParts)}");
          else if (pawnIOState == "RUNNING") lines.Add($"GPU {Strings.MonitorPrepareLabel}");
        }
      }

      if (monitorFan) {
        int fanCount = Is3FanNb ? 3 : 2;
        var fanParts = new List<string>();
        for (int i = 0; i < fanCount; i++)
          fanParts.Add((fanSpeedNow[i] * 100).ToString(CultureInfo.CurrentCulture));
        lines.Add($"Fan {string.Join(" ", fanParts)}");
      }

      if (lines.Count == 0) lines.Add(Strings.MonitorClosed);
      return lines;
    }

    static string EllipsizeUnicode(string value, int maxLength) {
      if (string.IsNullOrEmpty(value) || value.Length <= maxLength) return value ?? "";
      if (maxLength <= 0) return "";
      if (maxLength == 1) return "…";

      int safeEnd = 0;
      int[] elementIndexes = StringInfo.ParseCombiningCharacters(value);
      for (int i = 0; i < elementIndexes.Length; i++) {
        int elementEnd = i + 1 < elementIndexes.Length ? elementIndexes[i + 1] : value.Length;
        if (elementEnd > maxLength - 1) break;
        safeEnd = elementEnd;
      }
      return value.Substring(0, safeEnd) + "…";
    }

    static string FormatTrayIconText(string activePresetLabel, string presetName,
        IList<string> monitorLines, int maxLength) {
      string monitor = string.Join("\n", monitorLines ?? new List<string>());
      if (monitor.Length > maxLength)
        return EllipsizeUnicode(monitor, maxLength);

      string presetLabel = activePresetLabel ?? "";
      string name = presetName ?? "";
      int firstLineMaxLength = maxLength - monitor.Length - 1;

      // 至少需要容纳标签和省略号；否则整行预设信息都省略。
      if (firstLineMaxLength < presetLabel.Length + 1)
        return monitor;

      string fullPresetLine = presetLabel + name;
      if (fullPresetLine.Length <= firstLineMaxLength)
        return fullPresetLine + "\n" + monitor;

      int availableNameLength = firstLineMaxLength - presetLabel.Length;
      string shortenedName = EllipsizeUnicode(name, availableNameLength);
      return presetLabel + shortenedName + "\n" + monitor;
    }

    static string lastTrayPresetName, lastTrayPawnIo, lastTrayLang;
    static int lastTrayFlags, lastTrayCpuT, lastTrayCpuW, lastTrayCpuF, lastTrayGpuT, lastTrayGpuW, lastTrayGpuF, lastTrayF0, lastTrayF1, lastTrayF2;

    static void UpdateTrayIconText() {
      var icon = trayIcon;
      if (icon == null || monitorClosing) return;

      string presetName = GetCurrentPresetDisplayName();
      int flags = (monitorCPU ? 1 : 0) | (monitorGPU ? 2 : 0) | (monitorFan ? 4 : 0) |
        (cpuTempReady ? 8 : 0) | (gpuTempReady ? 16 : 0) | (showCPUTemp ? 32 : 0) |
        (showCPUPower ? 64 : 0) | (showCPUFrequency ? 128 : 0) | (showGPUTemp ? 256 : 0) |
        (showGPUPower ? 512 : 0) | (showGPUFrequency ? 1024 : 0) | (rawPowerGPU < 0 ? 2048 : 0) |
        (Is3FanNb ? 4096 : 0);
      int cT = (int)Math.Round(CPUTemp), cW = (int)Math.Round(CPUPower), cF = (int)Math.Round(CPUFrequency / 100f);
      int gT = (int)Math.Round(GPUTemp), gW = (int)Math.Round(GPUPower), gF = (int)Math.Round(GPUFrequency / 100f);
      var fans = fanSpeedNow;
      int f0 = fans != null && fans.Count > 0 ? fans[0] : 0;
      int f1 = fans != null && fans.Count > 1 ? fans[1] : 0;
      int f2 = fans != null && fans.Count > 2 ? fans[2] : 0;

      if (flags == lastTrayFlags && cT == lastTrayCpuT && cW == lastTrayCpuW && cF == lastTrayCpuF &&
          gT == lastTrayGpuT && gW == lastTrayGpuW && gF == lastTrayGpuF &&
          f0 == lastTrayF0 && f1 == lastTrayF1 && f2 == lastTrayF2 &&
          presetName == lastTrayPresetName && pawnIOState == lastTrayPawnIo && appLanguage == lastTrayLang) {
        return;
      }

      string text = FormatTrayIconText(
        Strings.ActivePreset, presetName, BuildTrayMonitorLines(), NotifyIconTextLimit);
      text = EllipsizeUnicode(text, NotifyIconTextLimit);
      try {
        icon.Text = text;
        lastTrayFlags = flags; lastTrayCpuT = cT; lastTrayCpuW = cW; lastTrayCpuF = cF;
        lastTrayGpuT = gT; lastTrayGpuW = gW; lastTrayGpuF = gF;
        lastTrayF0 = f0; lastTrayF1 = f1; lastTrayF2 = f2;
        lastTrayPresetName = presetName; lastTrayPawnIo = pawnIOState; lastTrayLang = appLanguage;
      } catch { }
    }

    static void Exit() {
      monitorClosing = true;
      SystemEvents.PowerModeChanged -= OnPowerChange;
      _pipeCts?.Cancel();
      if (OmenKeyActions.UsesPipe(omenKey)) {
        OmenKeyOff();
      }
      UninstallTrayScrollHook(); // 卸载鼠标钩子
      fanControlTimer?.Dispose();
      checkFloatingTimer?.Stop();
      checkFloatingTimer?.Dispose();
      optimiseTimer?.Stop();
      optimiseTimer?.Dispose();
      tooltipUpdateTimer?.Stop(); // 停止定时器
      tooltipUpdateTimer?.Dispose();

      //openComputer.Close();
      StopHardwareMonitor();
      Application.Exit();
    }

    static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e) {
      Logger.Error($"CurrentDomain_UnhandledException: {e.ExceptionObject}");
      MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.CrashMessage);
    }

    static void Application_ThreadException(object sender, ThreadExceptionEventArgs e) {
      Logger.Error($"Application_ThreadException: {e.Exception}");
      MessageBox.Show(Application.OpenForms.OfType<HelpForm>().FirstOrDefault(), Strings.CrashMessage);
    }
  }
}
