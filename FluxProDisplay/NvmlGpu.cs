using System.Runtime.InteropServices;

namespace FluxProDisplay;

/// <summary>
/// minimal NVML binding for reading an NVIDIA GPU's core temperature.
/// LHM's NvidiaGpu.Update() refreshes every sensor on the card each tick (clocks, fans, power,
/// D3D usage and two PCIe throughput samples that block for ~20 ms each), which is most of this
/// app's CPU cost. nvmlDeviceGetTemperature is a single cheap call.
/// nvml.dll ships with every NVIDIA driver; if it can't be loaded we fall back to LHM.
/// </summary>
internal sealed unsafe class NvmlGpu : IDisposable
{
    private const int NvmlSuccess = 0;
    private const int NvmlTemperatureGpu = 0;

    private static readonly object InitLock = new();
    private static nint _library;
    private static int _refCount;
    private static delegate* unmanaged<int> _shutdown;
    private static delegate* unmanaged<uint*, int> _getCount;
    private static delegate* unmanaged<uint, nint*, int> _getHandleByIndex;
    private static delegate* unmanaged<nint, byte*, uint, int> _getName;
    private static delegate* unmanaged<nint, int, uint*, int> _getTemperature;
    private static delegate* unmanaged<nint, int, FieldValue*, int> _getFieldValues;

    private readonly nint _device;
    private bool _disposed;

    private NvmlGpu(nint device) => _device = device;

    /// <summary>
    /// finds the NVML device matching an LHM GPU by name; <paramref name="ordinal"/> picks
    /// between several identical cards. returns null if NVML is unavailable or nothing matches.
    /// </summary>
    public static NvmlGpu? Open(string name, int ordinal)
    {
        if (!Acquire()) return null;

        try
        {
            uint count;
            if (_getCount(&count) != NvmlSuccess) { Release(); return null; }

            var seen = 0;
            var buffer = stackalloc byte[96];
            for (uint i = 0; i < count; i++)
            {
                nint device;
                if (_getHandleByIndex(i, &device) != NvmlSuccess) continue;
                if (_getName(device, buffer, 96) != NvmlSuccess) continue;

                var deviceName = Marshal.PtrToStringUTF8((nint)buffer) ?? "";
                if (!NamesMatch(deviceName, name)) continue;
                if (seen++ != ordinal) continue;

                return new NvmlGpu(device);
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "NVML device lookup failed");
        }

        Release();
        return null;
    }

    public float? GetTemperature()
    {
        uint whole;
        if (_getTemperature(_device, NvmlTemperatureGpu, &whole) != NvmlSuccess) return null;

        // recent drivers report the core temperature with 1/32 °C resolution as field 308
        // (this is what nvidia-smi prints, e.g. 23.59). use it when present and consistent
        // with the whole-degree reading; otherwise fall back to whole degrees.
        if (_getFieldValues != null)
        {
            var field = new FieldValue { FieldId = FractionalTemperatureField };
            if (_getFieldValues(_device, 1, &field) == NvmlSuccess &&
                field.NvmlReturn == NvmlSuccess &&
                field.ValueType == ValueTypeDouble)
            {
                var precise = BitConverter.Int64BitsToDouble(field.Value);
                if (Math.Abs(precise - whole) <= 2) return (float)precise;
            }
        }

        return whole;
    }

    private const uint FractionalTemperatureField = 308;
    private const int ValueTypeDouble = 0;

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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
    }

    // LHM names cards "NVIDIA GeForce RTX 5070 Ti"; older drivers report NVML names without the vendor prefix
    private static bool NamesMatch(string nvmlName, string lhmName) =>
        string.Equals(Strip(nvmlName), Strip(lhmName), StringComparison.OrdinalIgnoreCase);

    private static string Strip(string name) =>
        name.StartsWith("NVIDIA ", StringComparison.OrdinalIgnoreCase) ? name[7..].Trim() : name.Trim();

    private static bool Acquire()
    {
        lock (InitLock)
        {
            if (_refCount > 0) { _refCount++; return true; }

            if (_library == 0 && !NativeLibrary.TryLoad("nvml.dll", typeof(NvmlGpu).Assembly,
                    DllImportSearchPath.System32, out _library))
            {
                return false;
            }

            try
            {
                var init = (delegate* unmanaged<int>)NativeLibrary.GetExport(_library, "nvmlInit_v2");
                _shutdown = (delegate* unmanaged<int>)NativeLibrary.GetExport(_library, "nvmlShutdown");
                _getCount = (delegate* unmanaged<uint*, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetCount_v2");
                _getHandleByIndex = (delegate* unmanaged<uint, nint*, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetHandleByIndex_v2");
                _getName = (delegate* unmanaged<nint, byte*, uint, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetName");
                _getTemperature = (delegate* unmanaged<nint, int, uint*, int>)NativeLibrary.GetExport(_library, "nvmlDeviceGetTemperature");
                _getFieldValues = NativeLibrary.TryGetExport(_library, "nvmlDeviceGetFieldValues", out var fieldValues)
                    ? (delegate* unmanaged<nint, int, FieldValue*, int>)fieldValues
                    : null;

                var result = init();
                if (result != NvmlSuccess)
                {
                    Logger.LogError(new Exception($"nvmlInit_v2 returned {result}"), "NVML unavailable, using LHM for GPU");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "NVML unavailable, using LHM for GPU");
                return false;
            }

            _refCount = 1;
            return true;
        }
    }

    private static void Release()
    {
        lock (InitLock)
        {
            if (_refCount == 0) return;
            if (--_refCount == 0) _shutdown();
        }
    }
}
