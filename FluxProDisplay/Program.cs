using FluxProDisplay.DTOs.AppSettings;
using Microsoft.Extensions.Configuration;

namespace FluxProDisplay;

internal static class Program
{
    // name of the mutex
    private const string MutexName = "FluxProDisplay_SingleInstance_Mutex";

    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    private static void Main()
    {
        RegisterGlobalExceptionLogging();

        try
        {
            using (new Mutex(true, MutexName, out var createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "Another instance of FluxProDisplay is already running.",
                        "Instance Running",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
                
                // set up appsettings configuration
                var configuration = new ConfigurationBuilder()
                    .SetBasePath(AppContext.BaseDirectory)
                    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
                    .Build();

                var rootConfig = configuration.Get<RootConfig>();

                if (rootConfig?.AppInfo == null || rootConfig.AppSettings == null)
                {
                    MessageBox.Show(
                        "appsettings.json is missing or malformed. Expected AppInfo and AppSettings sections.",
                        "Configuration Error",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                    Environment.Exit(1);
                }

                ApplicationConfiguration.Initialize();
                Application.Run(new FluxProDisplayTray(rootConfig!));
            }
        }
        catch (Exception ex)
        {
            // debug logs for this are located in %APPDATA%\FluxProDisplay\error.log
            Logger.LogError(ex);
            throw;
        }
    }
    
    private static void RegisterGlobalExceptionLogging()
    {
        // UI thread (event handlers etc.): log and keep running instead of the default WinForms dialog
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Logger.LogError(e.Exception);

        // any other thread: the process is going down, but at least record why
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Logger.LogError(e.ExceptionObject as Exception
                            ?? new Exception($"Non-exception object thrown: {e.ExceptionObject}"),
                            e.IsTerminating ? "FATAL (process terminating)" : null);

        // faulted tasks nobody awaited
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Logger.LogError(e.Exception);
            e.SetObserved();
        };
    }
}

internal static class Logger
{
    public static void LogError(Exception ex, string? prefix = null)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "FluxProDisplay",
                "error.log");

            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(
                logPath,
                $"[{DateTime.Now:O}] {(prefix != null ? prefix + ": " : "")}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // a failure to log must not crash the app
        }
    }
}