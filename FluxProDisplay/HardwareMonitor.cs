using LibreHardwareMonitor.Hardware;

namespace FluxProDisplay;

public record GpuInfo(string Id, string Name, bool HasTemperatureSensor);

public class HardwareMonitor : IDisposable
{
    private readonly Computer _computer;
    private IHardware? _cpuHardware;
    private ISensor? _cpuSensor;
    private IHardware? _gpuHardware;
    private ISensor? _gpuSensor;
    private string? _preferredGpuId;
    private readonly NvidiaThermal _nvidiaThermal = new();

    public HardwareMonitor()
    {
        _computer = new Computer()
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true
        };

        _computer.Open();
        _computer.Accept(new UpdateVisitor());
    }

    public void Dispose()
    {
        _computer.Close();
        GC.SuppressFinalize(this);
    }
    
    public string? SelectedGpuId => _gpuHardware?.Identifier.ToString();
    
    public IReadOnlyList<GpuInfo> GetGpus()
    {
        var gpus = new List<GpuInfo>();

        foreach (var hardware in _computer.Hardware)
        {
            if (!IsGpu(hardware)) continue;

            gpus.Add(new GpuInfo(
                hardware.Identifier.ToString(),
                hardware.Name,
                FindGpuTemperatureSensor(hardware) != null));
        }

        return gpus;
    }

    /// <summary>
    /// switches the GPU used for temperature readings. if the id is null or no
    /// longer present, the first GPU with a temperature sensor is used instead.
    /// </summary>
    public void SelectGpu(string? gpuId)
    {
        _preferredGpuId = gpuId;
        _gpuHardware = null;
        _gpuSensor = null;
        ResolveGpuSensor();
    }

    public float? GetCpuTemperature()
    {
        if (_cpuSensor == null) ResolveCpuSensor();
        if (_cpuSensor == null) return null;

        _cpuHardware!.Update();
        return _cpuSensor.Value;
    }

    public float? GetGpuTemperature()
    {
        if (_gpuSensor == null) ResolveGpuSensor();
        if (_gpuSensor == null) return null;

        _gpuHardware!.Update();
        var temperature = _gpuSensor.Value;

        // nvidia specific: use nvapi to get the decimals place, if available, otherwise fall back to LHM values
        if (temperature != null && _gpuSensor.Name == "GPU Core")
            temperature = _nvidiaThermal.Refine(_gpuHardware, temperature.Value);

        return temperature;
    }

    private void ResolveCpuSensor()
    {
        foreach (var hardware in _computer.Hardware)
        {
            if (hardware.HardwareType != HardwareType.Cpu) continue;

            hardware.Update();

            ISensor? firstTempSensor = null;
            foreach (var sensor in hardware.Sensors)
            {
                if (sensor.SensorType != SensorType.Temperature) continue;

                if (sensor.Name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                    sensor.Name.Contains("CPU Package", StringComparison.OrdinalIgnoreCase))
                {
                    _cpuHardware = hardware;
                    _cpuSensor = sensor;
                    return;
                }

                firstTempSensor ??= sensor;
            }

            // fall back to any CPU temperature sensor (laptops, Intel E-core
            // parts, and older AMD chips don't always expose the preferred names)
            if (firstTempSensor != null)
            {
                _cpuHardware = hardware;
                _cpuSensor = firstTempSensor;
                return;
            }
        }
    }

    private void ResolveGpuSensor()
    {
        // honor the user's pick first, if that GPU is still present
        if (_preferredGpuId != null)
        {
            foreach (var hardware in _computer.Hardware)
            {
                if (!IsGpu(hardware) || hardware.Identifier.ToString() != _preferredGpuId) continue;

                var sensor = FindGpuTemperatureSensor(hardware);
                if (sensor == null) break;

                _gpuHardware = hardware;
                _gpuSensor = sensor;
                return;
            }
        }

        // otherwise use the first GPU that reports a temperature
        foreach (var hardware in _computer.Hardware)
        {
            if (!IsGpu(hardware)) continue;

            var sensor = FindGpuTemperatureSensor(hardware);
            if (sensor == null) continue;

            _gpuHardware = hardware;
            _gpuSensor = sensor;
            return;
        }
    }

    private static bool IsGpu(IHardware hardware) =>
        hardware.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    private static ISensor? FindGpuTemperatureSensor(IHardware hardware)
    {
        hardware.Update();

        ISensor? firstTempSensor = null;
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType != SensorType.Temperature) continue;

            if (sensor.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase))
                return sensor;

            firstTempSensor ??= sensor;
        }

        // some GPUs (notably integrated/AMD APUs) don't name their sensor "GPU Core"
        return firstTempSensor;
    }
}
