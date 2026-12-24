using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using HP.Omen.Core.Common.PowerControl.Enum;
using HP.Omen.Core.Common.WMI;
using HP.Omen.Core.Model.Device.Models;
using static HP.Omen.Core.Model.Device.Models.GraphicsSwitcherHelper;

namespace OmenSuperHub {
  internal class OmenHardware {
    private static bool? _isGamingProduct;
    public static string Validation(string displayName) {
      if (IsGamingProduct(displayName)) {
        return Strings.ValidationGamingProduct;
      } else {
        if (DeviceModel.IsOldOmenProduct) {
          return Strings.ValidationOldOmenProduct;
        } else if (DeviceModel.IsHP) {
          return Strings.ValidationUnsupportedHPProduct;
        } else {
          return Strings.ValidationUnsupported;
        }
      }
    }

    public static bool IsGamingProduct(string displayName) {
      if (!_isGamingProduct.HasValue) {
        _isGamingProduct = false;

        if (displayName.Contains("OMEN")) {
          _isGamingProduct = true;
        } else {
          if (DeviceModel.FeatureByte.Contains("7K") && DeviceModel.FeatureByte.Contains("fd")) {
            if (displayName.Contains("PAVILION") || displayName.Contains("VICTUS")) {
              _isGamingProduct = true;
            }
          } else if (displayName.Contains("VICTUS")) {
            _isGamingProduct = true;
          }
        }
      }
      return _isGamingProduct.Value;
    }

    /// <summary>
    /// 判断 PawnIO 驱动是否正在运行
    /// </summary>
    public static bool IsPawnIOInstalled() {
      var result = GpuAppManager.ExecuteCommand("sc query PawnIO");
      if (result.ExitCode != 0)
        return false;
      else return true;
    }

    /// <summary>
    /// 获取 PawnIO 驱动的详细状态（如 RUNNING, STOPPED, 或 Not found）
    /// </summary>
    public static string GetPawnIOState() {
      var result = GpuAppManager.ExecuteCommand("sc query PawnIO");
      if (result.ExitCode != 0)
        return "Not found";

      var lines = result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
      foreach (var line in lines) {
        if (line.IndexOf("STATE", StringComparison.OrdinalIgnoreCase) >= 0) {
          // 典型格式: "STATE              : 4  RUNNING"
          var parts = line.Split(new[] { ':' }, 2);
          if (parts.Length == 2) {
            var statePart = parts[1].Trim();
            // 提取最后一个空格分隔的部分（即状态单词）
            var stateWords = statePart.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (stateWords.Length > 0)
              return stateWords[stateWords.Length - 1]; // 返回 "RUNNING" 或 "STOPPED"
          }
        }
      }
      return "Unknown";
    }

    // 获取系统设计数据（128字节），包含硬件能力、传感器、热策略等
    public static byte[] GetSystemDesignData() {
      return SendOmenBiosWmi(0x28, new byte[] { 0x00, 0x00, 0x00, 0x00 }, 128);
    }

    // 提取适配器功率
    public static int GetAdapterPower() {
      byte[] data = GetSystemDesignData();
      if (data == null || data.Length < 2) {
        return -1;
      }
      return data[0] | (data[1] << 8);
    }

    /// <summary>
    /// 获取当前显卡模式（指BIOS中的设置）
    /// </summary>
    public static GraphicsSwitcherMode GetGfxMode() {
      byte[] result = SendOmenBiosWmi(82, new byte[4] { 0, 0, 0, 0 }, 4, 1);
      if (result != null && result.Length > 0) {
        int modeValue = result[0] & 0x7F; // 忽略最高位（可能是状态位）
        if (modeValue >= 0 && modeValue <= 3)
          return (GraphicsSwitcherMode)modeValue;
      }
      return GraphicsSwitcherMode.Unknown;
    }

    /// <summary>
    /// 设置显卡模式
    /// </summary>
    /// <param name="mode">目标模式</param>
    /// <param name="dynamicSwitch">是否为动态切换（DDS，无需重启）</param>
    /// <returns>true 表示命令发送成功</returns>
    public static bool SetGfxMode(GraphicsSwitcherMode mode, bool dynamicSwitch = false) {
      byte modeByte = (byte)mode;
      // 如果是动态切换且支持 DDS，设置 bit7
      if (dynamicSwitch)
        modeByte |= 0x80;

      byte[] data = new byte[4] { modeByte, 0, 0, 0 };
      byte[] result = SendOmenBiosWmi(82, data, 0, 2);
      return result != null; // 写操作输出为0，成功时不返回数据
    }

    /// <summary>
    /// 检查支持的模式（若需要）
    /// 优先从系统设计数据字节[7]获取，失败时回退到旧版检测
    /// </summary>
    public static byte GetSupportedGfxModes() {
      // 尝试从系统设计数据获取
      byte[] designData = GetSystemDesignData();
      if (designData != null && designData.Length > 7 && designData[7] != 0)
        return designData[7];

      // 回退到旧版检测：读取命令1, 82的返回码
      byte[] result = SendOmenBiosWmi(82, null, 4, 1);
      if (result != null && result.Length > 0) {
        int code = result[0];
        if (code != 3 && code != 4) // 3=无效命令, 4=无效命令类型
          return 6; // 6 = 支持 legacy 模式
      }
      return 0; // 不支持
    }

    public static bool IsLoadLineSupported() {
      byte[] data = GetSystemDesignData();
      if (data == null || data.Length < 10)
        return false;

      byte b9 = data[9];
      int levels = b9 & 0x0F;           // 低 4 位：支持的级别数
      int defaultLL = (b9 >> 4) & 0x0F; // 高 4 位：默认级别

      return levels > 0 && defaultLL > 0;
    }

    public static int GetLoadLineSupportLevels() {
      byte[] data = GetSystemDesignData();
      if (data == null || data.Length < 10)
        return 0;

      return data[9] & 0x0F;
    }

    // 设置 LoadLine（负载线校准）级别,level 取值范围取决于平台，通常为 1 ~ LoadLineSupportLevels
    public static void SetLoadLine(int level) {
      byte[] inputData = new byte[128];
      inputData[0] = 0;
      inputData[1] = 13;        // 子命令：LoadLine 操作
      inputData[2] = (byte)level;
      SendOmenBiosWmi(0x37, inputData, 0); // 0x37 = commandType 55
    }

    // 通过 WMI 设置 IccMax（CPU 电流限制，单位安培）
    public static void SetIccMaxByWmi(decimal iccMaxAmpere) {
      byte[] inputData = new byte[128];
      inputData[0] = 0;
      inputData[1] = 15;        // 子命令：IccMax 操作
      inputData[2] = (byte)((int)iccMaxAmpere & 0xFF);
      inputData[3] = (byte)(((int)iccMaxAmpere >> 8) & 0xFF);
      SendOmenBiosWmi(0x37, inputData, 0);
    }

    /// <summary>
    /// 根据传感器索引获取温度（摄氏度）
    /// </summary>
    /// <param name="sensorIndex">
    /// 传感器索引：
    /// 0 - IR 传感器（主板/系统内部温度，部分新机型会映射为环境传感器）
    /// 1 - 环境传感器（机箱内空气温度）
    /// 2 - PCH 芯片温度
    /// 3 - VR（电压调节模块）温度
    /// </param>
    /// <returns>温度值（℃），失败或传感器无效时返回 -1</returns>
    public static int GetSensorTemperature(byte sensorIndex) {
      byte[] input = new byte[4];
      input[0] = sensorIndex;   // 其余字节自动为 0

      // commandType = 35 (0x23), 返回 4 字节
      byte[] result = SendOmenBiosWmi(0x23, input, 4);

      if (result != null && result.Length > 0) {
        return result[0];
      }

      return -1;
    }

    // 通过环境传感器温度来预估CPU温度
    public static float GetFittingTemperature() {
      float temp = GetSensorTemperature(1);
      if (temp < 25) return temp;
      else return temp * 1.2f - 5;
    }

    /// <param name="ocp">输出：是否触发过流保护 (Bit 0)</param>
    /// <param name="otp">输出：是否触发过温保护 (Bit 1)</param>
    /// <returns>true：成功读取并解析；false：WMI 通信失败</returns>
    public static bool GetFanCount(out bool ocp, out bool otp) {
      ocp = false;
      otp = false;

      byte[] result = SendOmenBiosWmi(0x10, new byte[] { 0x00, 0x00, 0x00, 0x00 }, 4);

      if (result == null || result.Length < 2)
        return false;   // 通信失败或返回数据不足

      byte protectionByte = result[1];
      ocp = (protectionByte & 0x01) != 0;    // Bit 0 : OCP
      otp = (protectionByte & 0x02) != 0;    // Bit 1 : OTP

      return true;
    }

    public static List<int> GetFanLevel(out bool valid) {
      valid = false;
      // Send command to retrieve fan speed
      List<int> fanSpeedNow = new List<int> { 0, 0, 0 };
      byte[] fanLevel = SendOmenBiosWmi(0x2D, new byte[] { 0x00, 0x00, 0x00, 0x00 }, 128);
      if (fanLevel != null) {
        if (fanLevel.Length >= 3) {
          valid = true;
          fanSpeedNow[0] = fanLevel[0];
          fanSpeedNow[1] = fanLevel[1];
          fanSpeedNow[2] = fanLevel[2];
        }
        else {
          Logger.Error($": GetFanLevel:- Failed: Error  length={fanLevel.Length}");
        }
      }
      return fanSpeedNow;
    }

    /// <summary>
    /// 风扇类型枚举（参考 OG H 中的定义，实际值由 BIOS 返回）
    /// </summary>
    public enum FanType {
      Unsupported = 0,
      Cpu = 1,
      Gpu = 2,
      Exhaust = 3,          // 排气风扇
      Pump = 4,             // 水冷泵
      Intake = 5,           // 进风风扇
      Vrm = 6,              // VRM 风扇
      LightingBoard = 100,  // 灯控板风扇，0x00000064
    }

    /// <summary>
    /// 获取风扇类型列表和能力位列表（与 OG H 源码逻辑完全一致）
    /// </summary>
    /// <param name="types">输出：风扇类型列表，按索引顺序对应物理风扇</param>
    /// <param name="capabilities">输出：能力位列表，例如是否支持逆转除尘（CleanCreek）</param>
    public static void GetFanType(out List<FanType> types, out List<bool> capabilities) {
      // 初始化列表
      types = new List<FanType>();
      capabilities = new List<bool>();

      // 输入 4 字节（全是 0）
      byte[] inputData = new byte[4] { 0, 0, 0, 0 };

      // 调用 WMI: command=0x20008, commandType=44, 输出 128 字节
      byte[] sync = SendOmenBiosWmi(44, inputData, 128, 0x20008);
      if (sync == null || sync.Length == 0)
        return;

      // 解析风扇类型：前 4 个字节，每字节拆分为两个 4-bit 值
      for (int i = 0; i < 4; i++) {
        int low = sync[i] & 0x0F;          // 低 4 位
        int high = (sync[i] & 0xF0) >> 4;  // 高 4 位
        types.Add((FanType)low);
        types.Add((FanType)high);
      }
      // 移除最后一个多余项
      if (types.Count > 0)
        types.RemoveAt(types.Count - 1);

      // 解析能力位：从 sync[8] 和 sync[9] 读取 16 位，依次对应每个风扇的能力
      // 注：能力位数量可能多于风扇数量，但通常只取前几个
      for (int bit = 0; bit < 16; bit++) {
        int byteIndex = 8 + (bit / 8);
        if (byteIndex >= sync.Length) break;
        bool hasCapability = ((sync[byteIndex] >> (bit % 8)) & 1) != 0;
        capabilities.Add(hasCapability);
      }
    }

    /// <summary>
    /// 判断设备是否支持三个风扇（即第三个风扇类型不为 Unsupported）
    /// </summary>
    public static bool IsThreeFanSupported() {
      GetFanType(out var types, out _);
      return types.Count > 2 && types[2] != FanType.Unsupported;
    }

    /// <summary>
    /// 判断是否支持新版 BIOS 清洁功能（逆转除尘）
    /// </summary>
    /// <returns>true 表示支持新版清洁</returns>
    public static bool IsCleanCreekSupported() {
      GetFanType(out var fanTypes, out var capabilities);
      // 获取每个风扇是否支持清洁（逆转除尘）的布尔列表，索引顺序与风扇物理顺序一致，true 表示支持清洁。
      // capabilities 列表可能包含多于风扇数量的位，但通常我们只关心前 fanTypes.Count 个
      if (capabilities.Count > fanTypes.Count)
        capabilities = capabilities.Take(fanTypes.Count).ToList();
      
      return capabilities.Any(supported => supported);
    }

    /// <summary>
    /// 判断是否支持旧版 WMI 清洁功能
    /// </summary>
    /// <returns>true 表示支持旧版清洁</returns>
    public static bool IsLegacyCleanCreekSupported() {
      // 1. 判断是否为旧版平台（IsLegacyV2Support）
      //    简化方法：检查是否不支持新版清洁且系统设计数据中无新版温度阈值
      //    或者根据平台特征（如 Pavilion Gaming 或特定 SSID）判断
      if (IsCleanCreekSupported()) // 新版支持时通常旧版不可用
        return false;

      byte[] result = SendOmenBiosWmi(44, null, 4, 1);
      if (result == null || result.Length < 1)
        return false;

      // 3. 检查第 0 字节的第 5 位 (0x20)
      return (result[0] & 0x20) != 0;
    }

    /// <summary>
    /// 旧版清洁：触发反转除尘（仅支持单风扇或双风扇，取决于BIOS）
    /// </summary>
    /// <param name="enable">true: 启动反转；false: 停止反转</param>
    /// <returns>是否成功</returns>
    public static bool SetLegacyCleanCreek(bool enable) {
      // 1. 读取当前状态（command=1, commandType=44，无输入，输出4字节）
      byte[] state = SendOmenBiosWmi(44, null, 4, 1);
      if (state == null || state.Length < 4)
        return false;

      // 2. 修改第3字节（索引3）的第7位（0x80）
      if (enable)
        state[3] |= 0x80;
      else
        state[3] &= 0x7F;

      // 3. 写回状态（command=2, commandType=44）
      byte[] result = SendOmenBiosWmi(44, state, 0, 2);
      return result != null;
    }

    public static bool TrySetCleanCreekFanLevel(int fanSpeed1, int fanSpeed2, bool fan3 = false) {
      int need = fan3 ? 3 : 2;
      GetFanType(out var types, out var capabilities);
      int count = Math.Min(types.Count, capabilities.Count);
      if (count < need) return false;
      byte[] data = new byte[need];
      data[0] = (byte)(capabilities[0] ? fanSpeed1 + 128 : fanSpeed1);
      data[1] = (byte)(capabilities[1] ? fanSpeed2 + 128 : fanSpeed2);
      if (fan3) {
        int fan3Speed = (fanSpeed1 + fanSpeed2) / 2;
        data[2] = (byte)(capabilities[2] ? fan3Speed + 128 : fan3Speed);
      }
      return SendOmenBiosWmi(0x2E, data, 0) != null;
    }

    public static bool TrySetFanLevel(int fanSpeed1, int fanSpeed2, bool fan3 = false, bool fanClean = false) {
      if (fanClean) {
        return TrySetCleanCreekFanLevel(fanSpeed1, fanSpeed2, fan3);
      }
      byte[] data = new byte[fan3 ? 3 : 2];
      data[0] = (byte)fanSpeed1;
      data[1] = (byte)fanSpeed2;
      if (fan3) data[2] = (byte)((fanSpeed1 + fanSpeed2) / 2);
      return SendOmenBiosWmi(0x2E, data, 0) != null;
    }

    public static void SetFanLevel(int fanSpeed1, int fanSpeed2, bool fan3 = false, bool fanClean = false) {
      TrySetFanLevel(fanSpeed1, fanSpeed2, fan3, fanClean);
    }

    public enum PerformanceMode {
      Default = 0,
      Performance = 1,
      Cool = 2,
      Quiet = 3,
      Extreme = 4,
      L8 = 4,
      L0 = 16, // 0x00000010
      L5 = 17, // 0x00000011
      L1 = 32, // 0x00000020
      L6 = 33, // 0x00000021
      L2 = 48, // 0x00000030
      L7 = 49, // 0x00000031
      L3 = 64, // 0x00000040
      L4 = 80, // 0x00000050
      Eco = 256, // 0x00000100
    }

    public static byte[] SetFanMode(PerformanceMode mode) {
      return SendOmenBiosWmi(0x1A, new byte[] { 0xFF, (byte)mode }, 0);
    }

    public static void SetUnleashMode() {
      SetFanMode(PerformanceMode.L7);
    }

    /// <summary>
    /// 设置 GPU 实时功耗状态（对应 commandType=34）
    /// </summary>
    /// <param name="enableTgp">是否启用可配置 TGP</param>
    /// <param name="enablePpab">是否启用 PPAB</param>
    /// <param name="dState">功耗状态（1=正常, 2=低功耗）</param>
    /// <param name="gps">图形性能级别（取决于平台配置的 GpsMin/MaxTemperature）</param>
    public static void SetGpuPowerState(bool enableTgp, bool enablePpab, int dState = 1, int gps = 0) {
      byte[] data = new byte[4]
      {
        Convert.ToByte(enableTgp),
        Convert.ToByte(enablePpab),
        Convert.ToByte(dState),
        Convert.ToByte(gps)
      };
      SendOmenBiosWmi(0x22, data, 0, 0x20008); // commandType=34, command=131080
    }

    // Tpp设置
    public static void SetConcurrentTdp(byte value) {
      SendOmenBiosWmi(0x29, new byte[] { 0xFF, 0xFF, 0xFF, value }, 0);
    }

    // PL2和PL1，立即生效，狂暴平衡都生效，直接对应功率W，1-254，需关闭ts，再点击狂暴模式失效
    public static void SetCpuPowerLimit(byte value) {
      SendOmenBiosWmi(0x29, new byte[] { value, value, 0xFF, 0xFF }, 0);
    }

    public static void SetMaxFanSpeedOn() {
      SendOmenBiosWmi(0x27, new byte[] { 0x01 }, 0);
    }

    public static void SetMaxFanSpeedOff() {
      SendOmenBiosWmi(0x27, new byte[] { 0x00 }, 0);
    }

    private static readonly object wmiLock = new object();
    private static readonly byte[] WmiSign = { 0x53, 0x45, 0x43, 0x55 };
    private static ManagementScope wmiScope;
    private static ManagementClass wmiDataInClass;
    private static ManagementObject wmiBiosObj;

    private static void ResetWmiCache() {
      try { wmiBiosObj?.Dispose(); } catch { }
      try { wmiDataInClass?.Dispose(); } catch { }
      wmiBiosObj = null;
      wmiDataInClass = null;
      wmiScope = null;
    }

    private static bool EnsureWmiConnected() {
      if (wmiBiosObj != null && wmiDataInClass != null) return true;
      ResetWmiCache();
      var scope = new ManagementScope(@"root\wmi");
      scope.Connect();
      var dataInClass = new ManagementClass(scope, new ManagementPath("hpqBDataIn"), null);
      ManagementObject found = null;
      using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM hpqBIntM")))
      using (var collection = searcher.Get()) {
        foreach (ManagementObject obj in collection) {
          if (found == null) found = obj;
          else obj.Dispose();
        }
      }
      if (found == null) {
        dataInClass.Dispose();
        return false;
      }
      wmiScope = scope;
      wmiDataInClass = dataInClass;
      wmiBiosObj = found;
      return true;
    }

    public static byte[] SendOmenBiosWmi(uint commandType, byte[] data, int outputSize, uint command = 0x20008) {
      string methodName = "hpqBIOSInt" + outputSize.ToString();
      lock (wmiLock) {
        for (int attempt = 0; attempt < 2; attempt++) {
          try {
            if (!EnsureWmiConnected()) return null;
            using (var biosDataIn = wmiDataInClass.CreateInstance()) {
              biosDataIn["Command"] = command;
              biosDataIn["CommandType"] = commandType;
              biosDataIn["Sign"] = WmiSign;
              if (data != null) {
                biosDataIn["hpqBData"] = data;
                biosDataIn["Size"] = (uint)data.Length;
              } else {
                biosDataIn["Size"] = (uint)0;
              }
              using (var inParams = wmiBiosObj.GetMethodParameters(methodName)) {
                inParams["InData"] = biosDataIn;
                using (var result = wmiBiosObj.InvokeMethod(methodName, inParams, null))
                using (var outData = result["OutData"] as ManagementBaseObject) {
                  uint returnCode = (uint)outData["rwReturnCode"];
                  if (returnCode == 0)
                    return outputSize != 0 ? (byte[])outData["Data"] : Array.Empty<byte>();
                  string errorMessage = returnCode == 0x03 ? " - Command Not Available"
                    : returnCode == 0x05 ? " - Input or Output Size Too Small" : "";
                  Logger.Error(": SendOmenBiosWmi: " + $"(CommandType=0x{commandType:X2})" + " - Failed: Error " + errorMessage);
                  return null;
                }
              }
            }
          } catch (ManagementException ex) {
            ResetWmiCache();
            if (attempt == 0) continue;
            Logger.Error(": SendOmenBiosWmi:- Failed: Error " + $"- WMI Exception (CommandType=0x{commandType:X2}): {ex.ErrorCode} - {ex.Message}");
          } catch (System.Runtime.InteropServices.COMException ex) {
            ResetWmiCache();
            if (attempt == 0) continue;
            Logger.Error(": SendOmenBiosWmi:- Failed: Error " + $"- COM Exception (CommandType=0x{commandType:X2}): {ex.Message}");
          } catch (Exception ex) {
            ResetWmiCache();
            Logger.Error(": SendOmenBiosWmi:- Failed: Error " + $"- Unexpected Exception (CommandType=0x{commandType:X2}): {ex.Message}");
            break;
          }
        }
      }
      return null;
    }

    public static void OmenKeyOff() {
      var scope = new ManagementScope(@"root\subscription");
      string[] queries = {
        "SELECT * FROM __EventFilter WHERE Name='OmenKeyFilter'",
        "SELECT * FROM CommandLineEventConsumer WHERE Name='OmenKeyConsumer'",
        "SELECT * FROM __FilterToConsumerBinding WHERE Filter='__EventFilter.Name=\"OmenKeyFilter\"'"
      };
      try {
        scope.Connect();
        foreach (string q in queries) {
          using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(q)))
          using (var results = searcher.Get()) {
            foreach (ManagementObject mo in results) using (mo) mo.Delete();
          }
        }
      } catch (Exception ex) {
        Logger.Error("Error: " + ex.Message);
      }
    }

    public static void OmenKeyOn(string method) {
      const string namespaceName = @"root\subscription";
      var scope = new ManagementScope(namespaceName);

      try {
        scope.Connect();

        // Create CommandLineEventConsumer
        var consumerClass = new ManagementClass(scope, new ManagementPath("CommandLineEventConsumer"), null);
        var consumer = consumerClass.CreateInstance();
        string currentPath = AppDomain.CurrentDomain.BaseDirectory;
        if (OmenKeyActions.UsesPipe(method)) {
          consumer["CommandLineTemplate"] = @"cmd /c echo OmenKeyTriggered > \\.\pipe\OmenSuperHubPipe";
        } else {
          consumer["CommandLineTemplate"] = @"C:\Windows\System32\schtasks.exe /run /tn ""Omen Key""";
        }
        consumer["Name"] = "OmenKeyConsumer";
        consumer.Put();

        // Create EventFilter
        var filterClass = new ManagementClass(scope, new ManagementPath("__EventFilter"), null);
        var filter = filterClass.CreateInstance();
        filter["EventNameSpace"] = @"root\wmi";
        filter["Name"] = "OmenKeyFilter";
        filter["Query"] = "SELECT * FROM hpqBEvnt WHERE eventData = 8613 AND eventId = 29";
        filter["QueryLanguage"] = "WQL";
        filter.Put();

        // Create FilterToConsumerBinding
        var bindingClass = new ManagementClass(scope, new ManagementPath("__FilterToConsumerBinding"), null);
        var binding = bindingClass.CreateInstance();
        binding["Consumer"] = new ManagementPath(@"root\subscription:CommandLineEventConsumer.Name='OmenKeyConsumer'");
        binding["Filter"] = new ManagementPath(@"root\subscription:__EventFilter.Name='OmenKeyFilter'");
        binding.Put();

        //Console.WriteLine("Omen Key On completed successfully.");
      } catch (Exception ex) {
        Logger.Error("Error: " + ex.Message);
      }
    }
  }
}
