using System.Globalization;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace FluxProDisplay;

/// <summary>
/// the purpose of this class is to get specific tenths place decimal values from nvapi64.dll
/// we will fall back to LHM's values if these calls don't work or if this dll ever gets deprecated
/// </summary>
public class NvidiaThermal
{
    private const float MaxDifference = 3f;
    private const string IdPrefix = "/gpu-nvidia/";
    private const int MaxGpus = 64;

    private const int SensorDataLength = 42;
    private const int SensorDataVersion = (SensorDataLength * sizeof(int)) | (2 << 16);
    private const int CoreTemperatureIndex = 10;

    private readonly EnumPhysicalGpus? _enumGpus;
    private readonly GetThermalSensors? _getSensors;
    private readonly IntPtr[] _handles = new IntPtr[MaxGpus];
    private readonly int[] _sensorData = new int[SensorDataLength];

    public NvidiaThermal()
    {
        try
        {
            // full path, as this process is elevated and shouldn't search other folders for the dll
            var path = Path.Combine(Environment.SystemDirectory, "nvapi64.dll");
            if (!NativeLibrary.TryLoad(path, out var library)) return;
            if (!NativeLibrary.TryGetExport(library, "nvapi_QueryInterface", out var export)) return;

            var query = Marshal.GetDelegateForFunctionPointer<QueryInterface>(export);
            var initialize = GetFunction<Initialize>(query, 0x0150E828);
            if (initialize == null || initialize() != 0) return;

            _enumGpus = GetFunction<EnumPhysicalGpus>(query, 0xE5AC921F);
            _getSensors = GetFunction<GetThermalSensors>(query, 0x65FE3AAD);
        }
        catch (Exception ex)
        {
            // not worth refusing to start over, LHM's reading still works
            Logger.LogError(ex);
        }
    }

    public float Refine(IHardware hardware, float lhmTemperature)
    {
        if (hardware.HardwareType != HardwareType.GpuNvidia || HasFineLhmReading(hardware.Name))
            return lhmTemperature;

        var fine = ReadCoreTemperature(hardware.Identifier.ToString());
        return fine != null && Math.Abs(fine.Value - lhmTemperature) <= MaxDifference
            ? fine.Value
            : lhmTemperature;
    }

    // LHM already reads the finer value on these, and their core isn't the first sensor
    private static bool HasFineLhmReading(string name) =>
        name.StartsWith("NVIDIA GeForce RTX 50", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Blackwell", StringComparison.OrdinalIgnoreCase);

    private float? ReadCoreTemperature(string hardwareId)
    {
        if (_enumGpus == null || _getSensors == null) return null;

        // LHM numbers its NVIDIA GPUs by their position in this same list
        if (!hardwareId.StartsWith(IdPrefix, StringComparison.Ordinal) ||
            !int.TryParse(hardwareId.AsSpan(IdPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            return null;

        // list the GPUs every time, as the handles change when the driver restarts
        if (_enumGpus(_handles, out var count) != 0 || index >= Math.Min(count, MaxGpus)) return null;

        Array.Clear(_sensorData);
        _sensorData[0] = SensorDataVersion;
        _sensorData[1] = 1; // only the first sensor, which is the core
        if (_getSensors(_handles[index], _sensorData) != 0) return null;

        var raw = _sensorData[CoreTemperatureIndex];
        return raw > 0 ? raw / 256f : null;
    }

    private static T? GetFunction<T>(QueryInterface query, uint id) where T : Delegate
    {
        var pointer = query(id);
        return pointer == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Initialize();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumPhysicalGpus([Out] IntPtr[] handles, out int count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetThermalSensors(IntPtr gpu, [In, Out] int[] data);
}
