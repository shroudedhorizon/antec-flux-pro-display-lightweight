using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32.SafeHandles;

namespace FluxProDisplay;

/// <summary>
/// reads an AMD Zen CPU's Tctl temperature straight from the PawnIO driver, the same way
/// LibreHardwareMonitor does (Amd17Cpu.cs), but without LHM's per-tick sweep of every core's
/// clocks, power and voltages. one SMN register read per tick.
///
/// the signed AMDFamily17 module is embedded from PawnIO.Modules 0.2.11 (LGPL-2.1, see
/// Assets/PawnIo/COPYING). PawnIO only runs modules signed by its author.
/// </summary>
internal sealed unsafe partial class AmdCpuTemperature : IDisposable
{
    // SMN register THM_TCON_CUR_TMP: current temperature in bits [31:21], 0.125 °C per step
    private const uint ThmTconCurTmp = 0x00059800;
    private const uint RangeSelMask = 0x80000;   // bit 19: value is offset by +49 °C
    private const uint TjSelMask = 0x30000;      // bits 17:16 both set: same, on newer Zen parts

    // PawnIO device interface (LibreHardwareMonitor KernelDriver/PawnIo/PawnIo.cs)
    private const uint DeviceType = 41394u << 16;
    private const uint IoctlLoadBinary = DeviceType | (0x821 << 2);
    private const uint IoctlExecute = DeviceType | (0x841 << 2);
    private const int FunctionNameLength = 32;

    private const string ModuleResource = "FluxProDisplay.Assets.PawnIo.AMDFamily17.bin";

    private readonly SafeFileHandle _device;
    private readonly Mutex _pciBusMutex;

    // function name + one u64 argument, built once
    private readonly byte[] _readSmnInput = new byte[FunctionNameLength + sizeof(ulong)];

    private AmdCpuTemperature(SafeFileHandle device, Mutex pciBusMutex)
    {
        _device = device;
        _pciBusMutex = pciBusMutex;

        "ioctl_read_smn"u8.CopyTo(_readSmnInput);
        BitConverter.TryWriteBytes(_readSmnInput.AsSpan(FunctionNameLength), (ulong)ThmTconCurTmp);
    }

    /// <summary>
    /// opens PawnIO and loads the AMD module. returns null (and logs why) on a non-Zen CPU or if
    /// the driver can't be opened.
    /// </summary>
    public static AmdCpuTemperature? TryOpen()
    {
        if (!IsZen())
        {
            Logger.LogError(new PlatformNotSupportedException("CPU temperature needs an AMD Zen (family 17h or newer) CPU"));
            return null;
        }

        var device = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", GenericRead | GenericWrite,
            FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
        if (device.IsInvalid)
        {
            Logger.LogError(new IOException($"cannot open the PawnIO device (error {Marshal.GetLastPInvokeError()})"));
            device.Dispose();
            return null;
        }

        try
        {
            using var stream = typeof(AmdCpuTemperature).Assembly.GetManifestResourceStream(ModuleResource)
                               ?? throw new InvalidOperationException("embedded PawnIO module missing");
            var module = new byte[stream.Length];
            stream.ReadExactly(module);

            fixed (byte* pModule = module)
            {
                uint returned;
                if (!DeviceIoControl(device, IoctlLoadBinary, pModule, (uint)module.Length, null, 0, &returned, 0))
                    throw new IOException($"PawnIO rejected the AMDFamily17 module (error {Marshal.GetLastPInvokeError()})");
            }

            // shared with LibreHardwareMonitor, HWiNFO, FanControl etc. so SMN reads don't interleave
            return new AmdCpuTemperature(device, new Mutex(false, @"Global\Access_PCI"));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
            device.Dispose();
            return null;
        }
    }

    /// <summary>
    /// the CPU's Tctl in °C (what LHM shows as "Core (Tctl/Tdie)"), or null if the read failed.
    /// </summary>
    public float? Read()
    {
        if (!TryReadSmn(out var raw)) return null;

        var temperature = (raw >> 21) * 0.125f;
        if ((raw & RangeSelMask) != 0 || (raw & TjSelMask) == TjSelMask)
            temperature -= 49f;

        return temperature;
    }

    private bool TryReadSmn(out uint value)
    {
        value = 0;

        if (!WaitPciBus()) return false;
        try
        {
            ulong output;
            uint returned;
            fixed (byte* pInput = _readSmnInput)
            {
                if (!DeviceIoControl(_device, IoctlExecute, pInput, (uint)_readSmnInput.Length,
                        &output, sizeof(ulong), &returned, 0) || returned < sizeof(ulong))
                {
                    return false;
                }
            }

            value = (uint)output;
            return true;
        }
        finally
        {
            _pciBusMutex.ReleaseMutex();
        }
    }

    private bool WaitPciBus()
    {
        try
        {
            return _pciBusMutex.WaitOne(10);
        }
        catch (AbandonedMutexException)
        {
            // another tool died while holding it; we own it now
            return true;
        }
    }

    private static bool IsZen()
    {
        if (!X86Base.IsSupported) return false;

        var (_, ebx, ecx, edx) = X86Base.CpuId(0, 0);
        Span<int> vendor = [ebx, edx, ecx];
        if (!MemoryMarshal.AsBytes(vendor).SequenceEqual("AuthenticAMD"u8)) return false;

        var eax = X86Base.CpuId(1, 0).Eax;
        var family = (eax >> 8) & 0xF;
        if (family == 0xF) family += (eax >> 20) & 0xFF;
        return family >= 0x17;
    }

    public void Dispose()
    {
        _device.Dispose();
        _pciBusMutex.Dispose();
    }

    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string fileName, uint access, uint share, nint security,
        uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize,
        void* output, uint outputSize, uint* returned, nint overlapped);
}
