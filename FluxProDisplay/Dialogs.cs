using static FluxProDisplay.Native.Win32;

namespace FluxProDisplay;

/// <summary>
/// message boxes via user32, replacing WinForms' MessageBox.
/// </summary>
internal static class Dialogs
{
    public static void Error(string text, string caption = "FluxProDisplay") =>
        MessageBoxW(0, text, caption, MB_OK | MB_ICONERROR | MB_SETFOREGROUND);

    public static void Warning(string text, string caption = "FluxProDisplay") =>
        MessageBoxW(0, text, caption, MB_OK | MB_ICONWARNING | MB_SETFOREGROUND);

    /// <returns>true if the user pressed OK</returns>
    public static bool OkCancel(string text, string caption = "FluxProDisplay") =>
        MessageBoxW(0, text, caption, MB_OKCANCEL | MB_SETFOREGROUND) == IDOK;
}