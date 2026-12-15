using System.Text.Json;
using System.Text.Json.Serialization;
using FluxProDisplay.DTOs.AppSettings;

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
                    Dialogs.Warning("Another instance of FluxProDisplay is already running.", "Instance Running");
                    return;
                }

                var rootConfig = LoadConfig();

                if (rootConfig?.AppInfo == null || rootConfig.AppSettings == null)
                {
                    Dialogs.Error(
                        "appsettings.json is missing or malformed. Expected AppInfo and AppSettings sections.",
                        "Configuration Error");
                    Environment.Exit(1);
                }

                using var tray = new FluxProDisplayTray(rootConfig);
                tray.Run();
            }
        }
        catch (Exception ex)
        {
            // debug logs for this are located in %APPDATA%\FluxProDisplay\error.log
            Logger.LogError(ex);
            throw;
        }
    }

    private static RootConfig? LoadConfig()
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
            return JsonSerializer.Deserialize(json, ConfigJsonContext.Default.RootConfig);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
            return null;
        }
    }

    private static void RegisterGlobalExceptionLogging()
    {
        // the process is going down, but at least record why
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

// appsettings.json is read with the source-generated serializer (no reflection), replacing
// Microsoft.Extensions.Configuration; comments and trailing commas are still accepted
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(RootConfig))]
internal partial class ConfigJsonContext : JsonSerializerContext;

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
