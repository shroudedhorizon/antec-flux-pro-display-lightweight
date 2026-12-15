using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace FluxProDisplay;

/// <summary>
/// the "Start with Windows" scheduled task, managed through the built-in schtasks.exe.
/// replaces the TaskScheduler package, whose COM interop does not work in a Native AOT build.
/// the task runs the app elevated at logon, with no execution time limit.
/// </summary>
internal static class StartupTask
{
    private const string TaskName = "FluxProDisplayElevatedTask";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static bool IsEnabled() => RunSchtasks($"/Query /TN \"{TaskName}\"", out _) == 0;

    public static void Toggle()
    {
        if (IsEnabled())
        {
            RunSchtasks($"/Delete /TN \"{TaskName}\" /F", out _);
            return;
        }

        Register(Environment.ProcessPath!);
    }

    /// <summary>
    /// TODO remove this method as it will no longer be necessary in the future
    /// this is only to migrate the previous task services from an old setup
    /// (tasks created before 2.4.1 stopped the app after 72 hours).
    /// </summary>
    public static void MigrateSettings()
    {
        try
        {
            if (RunSchtasks($"/Query /TN \"{TaskName}\" /XML", out var xml) != 0) return;

            var settings = XDocument.Parse(xml).Root?.Element(Ns + "Settings");
            var command = XDocument.Parse(xml).Root?.Element(Ns + "Actions")?.Element(Ns + "Exec")?.Element(Ns + "Command")?.Value;
            if (settings == null || string.IsNullOrEmpty(command)) return;

            var upToDate =
                settings.Element(Ns + "ExecutionTimeLimit")?.Value == "PT0S" &&
                settings.Element(Ns + "DisallowStartIfOnBatteries")?.Value == "false" &&
                settings.Element(Ns + "StopIfGoingOnBatteries")?.Value == "false";
            if (upToDate) return;

            Register(command);
        }
        catch (Exception ex)
        {
            // not worth refusing to start over
            Logger.LogError(ex);
        }
    }

    private static void Register(string exePath)
    {
        var user = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("no current user SID");
        var workingDirectory = Path.GetDirectoryName(exePath) ?? "";

        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Flux Pro Display Service Task with Admin Privileges</Description>
              </RegistrationInfo>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
              </Settings>
              <Triggers>
                <LogonTrigger />
              </Triggers>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exePath)}</Command>
                  <WorkingDirectory>{SecurityElement.Escape(workingDirectory)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        var file = Path.Combine(Path.GetTempPath(), $"FluxProDisplayTask-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            if (RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", out var output) != 0)
                throw new InvalidOperationException("schtasks /Create failed: " + output);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static int RunSchtasks(string arguments, out string output)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        output = stdout.Result + stderr.Result;
        return process.ExitCode;
    }
}
