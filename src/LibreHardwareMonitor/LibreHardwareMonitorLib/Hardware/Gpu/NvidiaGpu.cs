using System;
using System.Diagnostics;
using System.Globalization;
using LibreHardwareMonitor.Interop;

namespace LibreHardwareMonitor.Hardware.Gpu;

internal sealed class NvidiaGpu : GenericGpu
{
    private const NvApi.NvStatus NvStatusGpuNotPowered = (NvApi.NvStatus)(-220);

    private readonly int _adapterIndex;
    private readonly NvApi.NvPhysicalGpuHandle _handle;
    private NvidiaML.NvmlDevice? _nvmlDevice;
    private bool _nvmlInitAttempted;
    private readonly Sensor _coreClock;
    private readonly Sensor _powerUsage;
    private readonly Sensor _temperature;
    private readonly NvApi.NvDynamicPState[] _pStatesBuf = new NvApi.NvDynamicPState[NvApi.MAX_GPU_UTILIZATIONS];
    private readonly NvApi.NvGpuClockFrequenciesDomain[] _clockDomainsBuf = new NvApi.NvGpuClockFrequenciesDomain[NvApi.MAX_GPU_PUBLIC_CLOCKS];
    private int _workingClockVersion;
    private int _powerStateCode = 1;

    public NvidiaGpu(int adapterIndex, NvApi.NvPhysicalGpuHandle handle, NvApi.NvDisplayHandle? displayHandle, ISettings settings)
        : base(GetName(handle), new Identifier("gpu-nvidia", adapterIndex.ToString(CultureInfo.InvariantCulture)), settings)
    {
        _adapterIndex = adapterIndex;
        _handle = handle;

        // 温度传感器
        _temperature = new Sensor("GPU Core", 0, SensorType.Temperature, this, settings);
        ActivateSensor(_temperature);

        // 频率传感器 (NVAPI)
        if (NvApi.NvAPI_GPU_GetAllClockFrequencies != null)
        {
            _coreClock = new Sensor("GPU Core", 0, SensorType.Clock, this, settings);
            ActivateSensor(_coreClock);
        }

        // 功率传感器 (NVML)：延后至首次确认 GPU 处于 Active 状态再惰性获取句柄，避免构造阶段唤醒休眠独显
        _powerUsage = new Sensor("GPU Package", 0, SensorType.Power, this, settings);
        ActivateSensor(_powerUsage);

        Update();
    }

    private void EnsureNvmlDevice()
    {
        if (_nvmlInitAttempted)
            return;
        _nvmlInitAttempted = true;
        if (NvidiaML.IsAvailable || NvidiaML.Initialize())
        {
            if (NvApi.NvAPI_GPU_GetBusId(_handle, out uint busId) == NvApi.NvStatus.OK)
                _nvmlDevice = NvidiaML.NvmlDeviceGetHandleByPciBusId($" 0000:{busId:X2}:00.0") ?? NvidiaML.NvmlDeviceGetHandleByIndex(_adapterIndex);
            else
                _nvmlDevice = NvidiaML.NvmlDeviceGetHandleByIndex(_adapterIndex);
        }
    }

    public override string DeviceId => null;

    public override HardwareType HardwareType => HardwareType.GpuNvidia;

    public override int PowerStateCode => _powerStateCode;

    /// <summary>
    /// 通过读取 GPU 动态性能状态判断是否通电而不唤醒休眠独显。
    /// 返回 1=Active (OK), 2=Sleeping (NVAPI_GPU_NOT_POWERED = -220), 0=Unknown (其他驱动错误/重载)。
    /// </summary>
    private int ProbeGpuPowerState()
    {
        if (NvApi.NvAPI_GPU_GetDynamicPstatesInfoEx == null)
            return 1; // API 不可用时保守按活跃处理

        Array.Clear(_pStatesBuf, 0, _pStatesBuf.Length);
        var pStatesInfo = new NvApi.NvDynamicPStatesInfo
        {
            Version = (uint)NvApi.MAKE_NVAPI_VERSION<NvApi.NvDynamicPStatesInfo>(1),
            Utilizations = _pStatesBuf
        };

        NvApi.NvStatus status = NvApi.NvAPI_GPU_GetDynamicPstatesInfoEx(_handle, ref pStatesInfo);
        if (status == NvApi.NvStatus.OK)
            return 1;
        if (status == NvStatusGpuNotPowered)
            return 2;
        return 0;
    }

    public override void Update()
    {
        try
        {
            int state = ProbeGpuPowerState();
            _powerStateCode = state;
            if (state != 1)
            {
                _temperature.Value = null;
                if (_powerUsage != null)
                    _powerUsage.Value = null;
                if (_coreClock != null)
                    _coreClock.Value = null;
                return;
            }

            // 温度
            var thermalSettings = new NvApi.NvThermalSettings
            {
                Version = (uint)NvApi.MAKE_NVAPI_VERSION<NvApi.NvThermalSettings>(2),
                Count = NvApi.MAX_THERMAL_SENSORS_PER_GPU
            };
            if (NvApi.NvAPI_GPU_GetThermalSettings(_handle, (int)NvApi.NvThermalTarget.All, ref thermalSettings) == NvApi.NvStatus.OK
                && thermalSettings.Count > 0)
            {
                _temperature.Value = thermalSettings.Sensor[0].CurrentTemp;
            }
            else
            {
                _temperature.Value = null;
            }

            // 频率
            if (_coreClock != null)
            {
                if (TryGetCoreClock(out float coreClock))
                    _coreClock.Value = coreClock;
                else
                    _coreClock.Value = null;
            }

            // 功率
            if (_powerUsage != null)
            {
                EnsureNvmlDevice();
                if (_nvmlDevice.HasValue)
                {
                    int? power = NvidiaML.NvmlDeviceGetPowerUsage(_nvmlDevice.Value);
                    if (power.HasValue)
                    {
                        _powerUsage.Value = power.Value / 1000f;
                    }
                    else
                    {
                        _powerUsage.Value = null;
                    }
                }
                else
                {
                    _powerUsage.Value = null;
                }
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine($"{nameof(NvidiaGpu)}.{nameof(Update)} failed for {Name} ({Identifier}): {e}");
        }
    }

    private bool TryGetCoreClock(out float coreClock)
    {
        coreClock = 0f;
        if (NvApi.NvAPI_GPU_GetAllClockFrequencies == null)
            return false;

        if (_workingClockVersion > 0 && TryGetCoreClockVersion(_workingClockVersion, out coreClock))
            return true;

        _workingClockVersion = 0;
        for (int version = 1; version <= 3; version++)
        {
            if (TryGetCoreClockVersion(version, out coreClock))
            {
                _workingClockVersion = version;
                return true;
            }
        }

        return false;
    }

    private bool TryGetCoreClockVersion(int version, out float coreClock)
    {
        coreClock = 0f;
        Array.Clear(_clockDomainsBuf, 0, _clockDomainsBuf.Length);
        var clockFrequencies = new NvApi.NvGpuClockFrequencies
        {
            Version = (uint)NvApi.MAKE_NVAPI_VERSION<NvApi.NvGpuClockFrequencies>(version),
            Clocks = _clockDomainsBuf
        };

        if (NvApi.NvAPI_GPU_GetAllClockFrequencies(_handle, ref clockFrequencies) != NvApi.NvStatus.OK)
            return false;

        int graphicsClockIndex = (int)NvApi.NvGpuPublicClockId.Graphics;
        if (clockFrequencies.Clocks == null || clockFrequencies.Clocks.Length <= graphicsClockIndex)
            return false;

        var graphicsClock = clockFrequencies.Clocks[graphicsClockIndex];
        if (!graphicsClock.IsPresent || graphicsClock.Frequency == 0)
            return false;

        coreClock = graphicsClock.Frequency / 1000f;
        return true;
    }

    private static string GetName(NvApi.NvPhysicalGpuHandle handle)
    {
        if (NvApi.NvAPI_GPU_GetFullName(handle, out string name) == NvApi.NvStatus.OK)
        {
            name = name.Trim();
            return name.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase) ? name : "NVIDIA " + name;
        }
        return "NVIDIA";
    }
}
