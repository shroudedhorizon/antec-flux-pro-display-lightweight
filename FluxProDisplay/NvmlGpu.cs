using System.Runtime.InteropServices;

namespace FluxProDisplay;

/// <summary>
/// an NVIDIA GPU read through NVML (nvml.dll, installed with every NVIDIA driver).
/// one cheap call per tick, instead of LHM refreshing every sensor on the card.
/// </summary>
internal sealed unsafe class NvmlGpu
{
    private const int NvmlSuccess = 0;
    private const int NvmlTemperatureGpu = 0;

    // recent drivers report the core temperature with 1/32 °C resolution as field 308
    // (what nvidia-smi prints, e.g. 23.59)
    private const uint FractionalTemperatureField = 308;
    private const int ValueTypeDouble = 0;

    private static nint _library;
    private static bool _initialized;
    private static delegate* unmanaged<int> _shutdown;
    private static delegate* unmanaged<nint, int, uint*, int> _getTemperature;
    private static delegate* unmanaged<nint, int, FieldValue*, int> _getFieldValues;

    private readonly nint _device;

    public string Name { get; }

    /// <summary>
    /// stable across reboots and driver updates, used to remember the user's GPU choice.
    /// </summary>
    public string Uuid { get; }

    private NvmlGpu(nint device, string name, string uuid)
    {
        _device = device;
        Name = name;
        Uuid = uuid;
    }

    /// <summary>
    /// initializes NVML and lists the NVIDIA GPUs. empty if there is no NVIDIA driver.
    /// </summary>
    public static IReadOnlyList<NvmlGpu> OpenAll()
    {
        var gpus = new List<NvmlGpu>();
        if (_initialized) return gpus;

        if (!NativeLibrary.TryLoad("nvml.dll", typeof(NvmlGpu).Assembly, DllImportSearchPath.System32, out _library))
        {
            Logger.LogError(new DllNotFoundException("nvml.dll not found: no NVIDIA driver, GPU temperature unavailable"));
            return gpus;
        }

        try
        {
            var init = (delegate* unmanaged<int>)NativeLibrary.GetExport(_library, "nvmlInit_v2");
            var getCount = (delegate* unmanaged<uint*, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetCount_v2");
            var getHandle = (delegate* unmanaged<uint, nint*, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetHandleByIndex_v2");
            var getName = (delegate* unmanaged<nint, byte*, uint, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetName");
            var getUuid = (delegate* unmanaged<nint, byte*, uint, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetUUID");
            _shutdown = (delegate* unmanaged<int>)NativeLibrary.GetExport(_library, "nvmlShutdown");
            _getTemperature = (delegate* unmanaged<nint, int, uint*, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetTemperature");
            _getFieldValues = NativeLibrary.TryGetExport(_library, "nvmlDeviceGetFieldValues", out var fieldValues)
                ? (delegate* unmanaged<nint, int, FieldValue*, int>)fieldValues
                : null;

            var result = init();
            if (result != NvmlSuccess)
            {
                Logger.LogError(new Exception($"nvmlInit_v2 returned {result}"), "GPU temperature unavailable");
                return gpus;
            }
            _initialized = true;

            uint count;
            if (getCount(&count) != NvmlSuccess) return gpus;

            var buffer = stackalloc byte[96];
            for (uint i = 0; i < count; i++)
            {
                nint device;
                if (getHandle(i, &device) != NvmlSuccess) continue;

                var name = getName(device, buffer, 96) == NvmlSuccess ? Marshal.PtrToStringUTF8((nint)buffer) : null;
                var uuid = getUuid(device, buffer, 96) == NvmlSuccess ? Marshal.PtrToStringUTF8((nint)buffer) : null;

                gpus.Add(new NvmlGpu(device, name ?? $"NVIDIA GPU {i}", uuid ?? $"nvml-index-{i}"));
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "GPU temperature unavailable");
        }

        return gpus;
    }

    public static void Shutdown()
    {
        if (!_initialized) return;
        _initialized = false;
        _shutdown();
    }

    /// <summary>
    /// the GPU core temperature in °C: fractional when the driver offers it, else whole degrees.
    /// </summary>
    public float? GetTemperature()
    {
        uint whole;
        if (_getTemperature(_device, NvmlTemperatureGpu, &whole) != NvmlSuccess) return null;

        if (_getFieldValues != null)
        {
            var field = new FieldValue { FieldId = FractionalTemperatureField };
            if (_getFieldValues(_device, 1, &field) == NvmlSuccess &&
                field.NvmlReturn == NvmlSuccess &&
                field.ValueType == ValueTypeDouble)
            {
                // guard against the field ever meaning something else
                var precise = BitConverter.Int64BitsToDouble(field.Value);
                if (Math.Abs(precise - whole) <= 2) return (float)precise;
            }
        }

        return whole;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FieldValue
    {
        public uint FieldId;
        public uint ScopeId;
        public long Timestamp;
        public long LatencyUsec;
        public int ValueType;
        public int NvmlReturn;
        public long Value;
    }
}
