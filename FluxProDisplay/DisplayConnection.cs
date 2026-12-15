using System.Runtime.InteropServices;
using HidLibrary;
using Microsoft.Win32.SafeHandles;

namespace FluxProDisplay;

/// <summary>
/// an open write handle to the Flux Pro display's HID interface.
/// HidLibrary's HidDevice.Write() calls IsConnected first, which enumerates every HID device on
/// the system through SetupAPI; doing that every tick was a large share of this app's CPU use.
/// here HidLibrary only finds the device once, and writes go straight to a handle kept open.
/// a failed write (unplug, sleep/resume) throws, and the caller reconnects on the next tick.
/// </summary>
internal sealed partial class DisplayConnection : IDisposable
{
    private readonly FileStream _stream;

    public int ReportLength { get; }

    private DisplayConnection(FileStream stream, int reportLength)
    {
        _stream = stream;
        ReportLength = reportLength;
    }

    /// <summary>
    /// finds and opens the display, or returns null if it isn't connected.
    /// </summary>
    public static DisplayConnection? Open(int vendorId, int productId)
    {
        string path;
        int reportLength;

        var device = HidDevices.Enumerate(vendorId, productId).FirstOrDefault();
        if (device == null) return null;
        using (device)
        {
            path = device.DevicePath;
            reportLength = device.Capabilities.OutputReportByteLength;
        }

        var handle = CreateFileW(path, GenericWrite, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid)
        {
            Logger.LogError(new IOException($"cannot open the display (error {Marshal.GetLastPInvokeError()})"));
            handle.Dispose();
            return null;
        }

        return new DisplayConnection(new FileStream(handle, FileAccess.Write, bufferSize: 0), reportLength);
    }

    public void Write(byte[] report) => _stream.Write(report, 0, report.Length);

    public void Dispose() => _stream.Dispose();

    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string fileName, uint access, uint share, nint security,
        uint creation, uint flags, nint template);
}
