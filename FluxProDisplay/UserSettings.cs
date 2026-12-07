using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluxProDisplay;

public class UserSettings
{
    public string? SelectedGpuId { get; set; }

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FluxProDisplay",
        "usersettings.json");

    public static UserSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize(json, UserSettingsJsonContext.Default.UserSettings) ?? new UserSettings();
            }
        }
        catch (Exception ex)
        {
            // a corrupt settings file should never stop the app from starting
            Logger.LogError(ex);
        }

        return new UserSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, UserSettingsJsonContext.Default.UserSettings));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(UserSettings))]
internal partial class UserSettingsJsonContext : JsonSerializerContext;
