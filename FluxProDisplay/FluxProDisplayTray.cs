using System.Globalization;
using FluxProDisplay.DTOs.AppSettings;
using HidLibrary;
using Microsoft.Win32.TaskScheduler;

namespace FluxProDisplay;

public sealed class FluxProDisplayTray : IDisposable
{
    private readonly HardwareMonitor _monitor;
    private readonly IReadOnlyList<GpuInfo> _gpus;
    private readonly UserSettings _userSettings;
    private const string ElevatedTaskName = "FluxProDisplayElevatedTask";

    // app settings
    private readonly bool _debug;
    private readonly int _pollingInterval;
    private readonly int _vendorId;
    private readonly int _productId;

    private readonly TrayIcon _trayIcon;
    private readonly nint _iconConnected;
    private readonly nint _iconDisconnected;

    private HidDevice? _device;
    private byte[]? _payload;

    // last values shown, for the menu and tooltip
    private bool _connected;
    private float? _cpuTemp;
    private float? _gpuTemp;

    public FluxProDisplayTray(RootConfig configuration)
    {
        // check if iUnity is running to prevent conflicts before doing anything else
        PreflightChecks.CheckForIUnity();

        // check if PawnIO driver is installed.
        PreflightChecks.CheckForPawnIoDriver();

        _monitor = new HardwareMonitor();

        // restore the GPU the user picked last time (falls back to the first one with a sensor)
        _userSettings = UserSettings.Load();
        _monitor.SelectGpu(_userSettings.SelectedGpuId);
        _gpus = _monitor.GetGpus();

        // initialize variables from config file for easier changing
        _debug = configuration.AppInfo.Debug;
        _pollingInterval = configuration.AppSettings.PollingInterval;
        _vendorId = configuration.AppSettings.VendorIdInt;
        _productId = configuration.AppSettings.ProductIdInt;

        MigrateStartupTaskSettings();

        _iconConnected = TrayIcon.LoadIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "icon_connected.ico"));
        _iconDisconnected = TrayIcon.LoadIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "icon_disconnected.ico"));
        _trayIcon = new TrayIcon(BuildTooltip(), _iconDisconnected, BuildMenu);
    }

    /// <summary>
    /// writes to the display right away, then every polling interval, until Quit is chosen.
    /// </summary>
    public void Run()
    {
        Tick();
        _trayIcon.StartTimer(_pollingInterval, Tick);
        _trayIcon.Run();
    }

    private IReadOnlyList<MenuEntry> BuildMenu()
    {
        var entries = new List<MenuEntry>
        {
            MenuEntry.Label(AppMetadata.Name + " " + AppMetadata.Version)
        };

        // debug items that show the current temperatures
        if (_debug)
        {
            entries.Add(MenuEntry.Separator);
            entries.Add(MenuEntry.Label("Debug Mode Active"));
            entries.Add(MenuEntry.Label("CPU Temp: " + FormatTemp(_cpuTemp)));
            entries.Add(MenuEntry.Label("GPU Temp: " + FormatTemp(_gpuTemp) + (_monitor.UsingNvml ? " (NVML)" : "")));
        }

        entries.Add(MenuEntry.Separator);
        entries.Add(MenuEntry.Label(_connected ? "Connected" : "Not Connected"));

        AddGpuMenuItems(entries);

        entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("Start with Windows", Checked: IsStartupTaskEnabled(), OnClick: ToggleStartupTask));
        entries.Add(new MenuEntry("Quit", OnClick: _trayIcon.Quit));

        return entries;
    }

    /// <summary>
    /// adds a "GPU" section listing every detected GPU
    /// </summary>
    private void AddGpuMenuItems(List<MenuEntry> entries)
    {
        if (_gpus.Count == 0) return;

        entries.Add(MenuEntry.Separator);
        entries.Add(MenuEntry.Label("GPU"));

        // the sensor may only resolve after startup (e.g. driver still loading), so read the selection now
        var selectedId = _monitor.SelectedGpuId;
        foreach (var gpu in _gpus)
        {
            entries.Add(new MenuEntry(
                gpu.HasTemperatureSensor ? gpu.Name : gpu.Name + " (no temp sensor)",
                Enabled: gpu.HasTemperatureSensor,
                Checked: gpu.Id == selectedId,
                OnClick: () => SelectGpu(gpu.Id)));
        }
    }

    private void SelectGpu(string gpuId)
    {
        _monitor.SelectGpu(gpuId);
        _userSettings.SelectedGpuId = gpuId;
        _userSettings.Save();
    }

    private string BuildTooltip()
    {
        var status = _connected ? "Connected" : "Not Connected";
        return $"Flux Pro Display: {status}\nCPU {FormatTemp(_cpuTemp)}   GPU {FormatTemp(_gpuTemp)}";
    }

    private static string FormatTemp(float? temperature) =>
        temperature == null
            ? "--"
            : Math.Round(temperature.Value, 1).ToString("0.0", CultureInfo.CurrentCulture) + "°C";

    private static bool IsStartupTaskEnabled()
    {
        using var ts = new TaskService();
        return ts.FindTask(ElevatedTaskName) != null;
    }

    private void ToggleStartupTask()
    {
        var exePath = Environment.ProcessPath!;

        using var taskService = new TaskService();
        var existingTask = taskService.FindTask(ElevatedTaskName);

        if (existingTask != null)
        {
            taskService.RootFolder.DeleteTask(ElevatedTaskName);
            return;
        }

        var newStartupTask = taskService.NewTask();

        newStartupTask.RegistrationInfo.Description = "Flux Pro Display Service Task with Admin Privileges";
        newStartupTask.Principal.RunLevel = TaskRunLevel.Highest;
        newStartupTask.Principal.LogonType = TaskLogonType.InteractiveToken;

        newStartupTask.Triggers.Add(new LogonTrigger());
        newStartupTask.Actions.Add(new ExecAction(exePath, null, Path.GetDirectoryName(exePath)));
        ApplyLongRunningTaskSettings(newStartupTask.Settings);

        taskService.RootFolder.RegisterTaskDefinition(ElevatedTaskName, newStartupTask);
    }

    // make exec time limit indefinite, as it could have been ending once every 72 hours... oops
    private static void ApplyLongRunningTaskSettings(TaskSettings settings)
    {
        settings.ExecutionTimeLimit = TimeSpan.Zero;
        settings.DisallowStartIfOnBatteries = false;
        settings.StopIfGoingOnBatteries = false;
    }

    /// <summary>
    /// TODO remove this method as it will no longer be necessary in the future
    /// this is only to migrate the previous task services from an old setup.
    /// </summary>
    private static void MigrateStartupTaskSettings()
    {
        try
        {
            using var taskService = new TaskService();
            var task = taskService.FindTask(ElevatedTaskName);
            if (task == null) return;

            var settings = task.Definition.Settings;
            if (settings.ExecutionTimeLimit == TimeSpan.Zero &&
                !settings.DisallowStartIfOnBatteries &&
                !settings.StopIfGoingOnBatteries)
            {
                return;
            }

            ApplyLongRunningTaskSettings(settings);
            task.RegisterChanges();
        }
        catch (Exception ex)
        {
            // not worth refusing to start over
            Logger.LogError(ex);
        }
    }

    public void Dispose()
    {
        _trayIcon.Dispose();
        _device?.Dispose();
        _monitor.Dispose();
        Native.Win32.DestroyIcon(_iconConnected);
        Native.Win32.DestroyIcon(_iconDisconnected);
    }

    private void Tick()
    {
        try
        {
            // sample once per tick and reuse for the payload, menu and tooltip
            _cpuTemp = _monitor.GetCpuTemperature();
            _gpuTemp = _monitor.GetGpuTemperature();

            // drop a stale handle (unplug, sleep/resume) so we re-enumerate
            if (_device is { IsConnected: false })
            {
                _device.Dispose();
                _device = null;
            }

            if (_device == null)
            {
                _device = HidDevices.Enumerate(_vendorId, _productId).FirstOrDefault();
                _payload = null;
            }

            if (_device != null)
            {
                var reportLength = _device.Capabilities.OutputReportByteLength;
                if (_payload == null || _payload.Length != reportLength)
                {
                    _payload = new byte[reportLength];
                    // constant report header; digits and checksum are rewritten each tick
                    _payload[0] = 0;
                    _payload[1] = 85;
                    _payload[2] = 170;
                    _payload[3] = 1;
                    _payload[4] = 1;
                    _payload[5] = 6;
                }

                try
                {
                    FillPayload(_payload, _cpuTemp, _gpuTemp);
                    _device.Write(_payload);
                }
                catch
                {
                    // write failed: drop the handle and fall through to reconnect next tick
                    _device.Dispose();
                    _device = null;
                    _payload = null;
                }
            }

            _connected = _device != null;
            _trayIcon?.SetIcon(_connected ? _iconConnected : _iconDisconnected);
            _trayIcon?.SetTooltip(BuildTooltip());
        }
        catch (Exception ex)
        {
            // never let a single bad tick kill the update loop
            Logger.LogError(ex);
        }
    }

    /// <summary>
    /// fills the temperature digits and checksum into a pre-allocated payload buffer.
    /// the constant report header (bytes 0-5) is written once at buffer creation.
    /// </summary>
    private static void FillPayload(byte[] payload, float? cpuTemperature, float? gpuTemperature)
    {
        var roundedCpuTemp = Math.Round(cpuTemperature ?? 0, 1);
        var roundedGpuTemp = Math.Round(gpuTemperature ?? 0, 1);

        var wholeNumCpuTemp = (int)roundedCpuTemp;
        var tensPlaceCpuTemp = wholeNumCpuTemp / 10;
        var onesPlaceCpuTemp = wholeNumCpuTemp % 10;
        var tenthsPlaceCpuTemp = (int)((roundedCpuTemp - wholeNumCpuTemp) * 10);

        var wholeNumGpuTemp = (int)roundedGpuTemp;
        var tensPlaceGpuTemp = wholeNumGpuTemp / 10;
        var onesPlaceGpuTemp = wholeNumGpuTemp % 10;
        var tenthsPlaceGpuTemp = (int)((roundedGpuTemp - wholeNumGpuTemp) * 10);

        payload[6] = (byte)tensPlaceCpuTemp;
        payload[7] = (byte)onesPlaceCpuTemp;
        payload[8] = (byte)tenthsPlaceCpuTemp;

        payload[9] = (byte)tensPlaceGpuTemp;
        payload[10] = (byte)onesPlaceGpuTemp;
        payload[11] = (byte)tenthsPlaceGpuTemp;

        byte checksum = 0;
        for (var i = 0; i < 12; i++) checksum += payload[i];
        payload[12] = checksum;
    }
}
