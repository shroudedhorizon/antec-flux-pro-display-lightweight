using System.Diagnostics;
using Microsoft.Win32;

namespace FluxProDisplay;

public static class PreflightChecks
{
    // minimum version needed for pawnIO so it runs fine.
    private const string PawnIoLatestVersion = "2.1.0.0";
        
    /// <summary>
    /// check if IUnity is running on the user's system.
    /// </summary>
    public static void CheckForIUnity()
    {
        var isRunning =
            Process.GetProcessesByName("iunity").Length > 0 ||
            Process.GetProcessesByName("AntecHardwareMonitorWindowsService").Length > 0;

        if (!isRunning) return;

        Dialogs.Error("iUnity is running, please end the iUnity program and its related processes from task manager and try again.", "Error");
        Environment.Exit(1);
    }

    /// <summary>
    ///  checks for the PawnIO driver. If it's not installed, then install it.
    /// </summary>
    public static void CheckForPawnIoDriver()
    {
        var installedVersion = GetPawnIoVersion();
        if (installedVersion != null)
        {
            if (installedVersion < new Version(PawnIoLatestVersion))
            {
                var result = Dialogs.OkCancel("PawnIO driver is outdated, do you want to update it?", nameof(FluxProDisplay));
                if (result)
                {
                    InstallPawnIoDriver();
                }
                else
                {
                    Environment.Exit(1);
                }
            }
        }
        else
        {
            var result = Dialogs.OkCancel("PawnIO driver is not installed, do you want to install it?", nameof(FluxProDisplay));
            if (result)
            {
                InstallPawnIoDriver();
            }
            else
            {
                Environment.Exit(1);
            }
        }
    }
    
    /// <summary>
    /// the installed PawnIO version from its uninstall registry entry (as LibreHardwareMonitor checks it), or null.
    /// </summary>
    private static Version? GetPawnIoVersion()
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var subKey = hive.OpenSubKey(key);
        return Version.TryParse(subKey?.GetValue("DisplayVersion") as string, out var version) ? version : null;
    }

    /// <summary>
    /// installs the PawnIO driver.
    /// </summary>
    /// <exception cref="Exception"></exception>
    private static void InstallPawnIoDriver()
    {
        var destination = Path.Combine(Path.GetTempPath(), "PawnIO_setup.exe");

        try
        {
            using (var resourceStream = typeof(FluxProDisplayTray).Assembly
                       .GetManifestResourceStream("FluxProDisplay.Assets.PawnIO_setup.exe"))
            {
                if (resourceStream == null)
                    throw new Exception("Embedded installer not found");

                using (var fileStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    resourceStream.CopyTo(fileStream);
                }
            }
            
            // run uninstaller, always uninstall if an install is needed.
            var uninstallProcess = Process.Start(new ProcessStartInfo
            {
                FileName = destination,
                Arguments = "-uninstall -silent",
                UseShellExecute = true
            });
            
            uninstallProcess?.WaitForExit();

            // run installer
            var installProcess = Process.Start(new ProcessStartInfo
            {
                FileName = destination,
                Arguments = "-install",
                UseShellExecute = true
            });

            installProcess?.WaitForExit();

            File.Delete(destination);
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex.Message);
        }
    }

}