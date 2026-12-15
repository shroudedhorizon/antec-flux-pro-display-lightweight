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
    private NvmlGpu? _nvmlGpu;
    private string? _preferredGpuId;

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
        _nvmlGpu?.Dispose();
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
        _nvmlGpu?.Dispose();
        _nvmlGpu = null;
        ResolveGpuSensor();
    }

    /// <summary>
    /// true when GPU temperatures come straight from NVML rather than an LHM sensor sweep.
    /// </summary>
    public bool UsingNvml => _nvmlGpu != null;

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

        // NVIDIA: one NVML call instead of LHM refreshing every sensor on the card
        if (_nvmlGpu != null)
        {
            var temperature = _nvmlGpu.GetTemperature();
            if (temperature != null) return temperature;
        }

        _gpuHardware!.Update();
        return _gpuSensor.Value;
    }

    private void AttachNvml(IHardware hardware)
    {
        if (hardware.HardwareType != HardwareType.GpuNvidia) return;

        // several identical cards: pick the same position among them as LHM lists them
        var ordinal = 0;
        foreach (var other in _computer.Hardware)
        {
            if (ReferenceEquals(other, hardware)) break;
            if (other.HardwareType == HardwareType.GpuNvidia && other.Name == hardware.Name) ordinal++;
        }

        _nvmlGpu = NvmlGpu.Open(hardware.Name, ordinal);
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
                AttachNvml(hardware);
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
            AttachNvml(hardware);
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
