namespace FluxProDisplay;

public record GpuInfo(string Id, string Name, bool HasTemperatureSensor);

/// <summary>
/// CPU temperature from PawnIO (AMD Zen) and GPU temperature from NVML (NVIDIA), with no
/// LibreHardwareMonitor. built for one PC (Ryzen + GeForce); other CPUs and GPUs read as blank.
/// </summary>
public sealed class HardwareMonitor : IDisposable
{
    private readonly AmdCpuTemperature? _cpu;
    private readonly IReadOnlyList<NvmlGpu> _gpus;
    private NvmlGpu? _selectedGpu;

    public HardwareMonitor()
    {
        _cpu = AmdCpuTemperature.TryOpen();
        _gpus = NvmlGpu.OpenAll();
        _selectedGpu = _gpus.FirstOrDefault();
    }

    public void Dispose()
    {
        _cpu?.Dispose();
        NvmlGpu.Shutdown();
    }

    public string? SelectedGpuId => _selectedGpu?.Uuid;

    public IReadOnlyList<GpuInfo> GetGpus() =>
        _gpus.Select(gpu => new GpuInfo(gpu.Uuid, gpu.Name, true)).ToList();

    /// <summary>
    /// switches the GPU used for temperature readings. if the id is null or no
    /// longer present, the first GPU is used instead.
    /// </summary>
    public void SelectGpu(string? gpuId)
    {
        _selectedGpu = _gpus.FirstOrDefault(gpu => gpu.Uuid == gpuId) ?? _gpus.FirstOrDefault();
    }

    public float? GetCpuTemperature() => _cpu?.Read();

    public float? GetGpuTemperature() => _selectedGpu?.GetTemperature();
}
