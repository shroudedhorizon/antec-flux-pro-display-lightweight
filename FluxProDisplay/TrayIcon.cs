using System.Runtime.InteropServices;
using FluxProDisplay.Native;
using static FluxProDisplay.Native.Win32;

namespace FluxProDisplay;

/// <summary>
/// one entry of the tray's popup menu. a null <see cref="Text"/> is a separator.
/// </summary>
internal sealed record MenuEntry(string? Text, bool Enabled = true, bool Checked = false, Action? OnClick = null)
{
    public static readonly MenuEntry Separator = new((string?)null);
    public static MenuEntry Label(string text) => new(text, Enabled: false);
}

/// <summary>
/// a system tray icon with a right-click menu, built directly on Win32 (Shell_NotifyIcon,
/// TrackPopupMenuEx) instead of WinForms. owns a hidden window, its message loop and one timer;
/// timer ticks and menu clicks both run on the thread that calls <see cref="Run"/>.
/// the menu is rebuilt from <c>buildMenu</c> every time it opens, so its labels are always current.
/// </summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint CallbackMessage = WM_APP + 1;
    private const nuint TimerId = 1;
    private const string WindowClassName = "FluxProDisplayTrayWindow";

    // the window procedure is a static unmanaged callback; there is only ever one tray icon
    private static TrayIcon? _instance;

    private readonly Func<IReadOnlyList<MenuEntry>> _buildMenu;
    private readonly uint _taskbarCreatedMessage;
    private readonly nint _hwnd;
    private nint _icon;
    private string _tooltip;
    private Action? _onTick;
    private bool _added;

    public TrayIcon(string tooltip, nint icon, Func<IReadOnlyList<MenuEntry>> buildMenu)
    {
        if (_instance != null) throw new InvalidOperationException("only one tray icon is supported");
        _instance = this;

        _tooltip = tooltip;
        _icon = icon;
        _buildMenu = buildMenu;
        _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

        var instance = GetModuleHandleW(null);
        fixed (char* className = WindowClassName)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = instance,
                lpszClassName = className
            };
            if (RegisterClassExW(&wc) == 0)
                throw new InvalidOperationException($"RegisterClassExW failed ({Marshal.GetLastPInvokeError()})");
        }

        // a hidden top-level window (not message-only) so it receives the TaskbarCreated broadcast
        _hwnd = CreateWindowExW(0, WindowClassName, "FluxProDisplay", 0, 0, 0, 0, 0, 0, 0, instance, 0);
        if (_hwnd == 0)
            throw new InvalidOperationException($"CreateWindowExW failed ({Marshal.GetLastPInvokeError()})");

        AddIcon();
    }

    /// <summary>
    /// loads a small (tray-sized) icon from a .ico file.
    /// </summary>
    public static nint LoadIcon(string path) =>
        LoadImageW(0, path, IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), LR_LOADFROMFILE);

    public void SetIcon(nint icon)
    {
        if (icon == _icon) return;
        _icon = icon;
        Notify(NIM_MODIFY, NIF_ICON);
    }

    public void SetTooltip(string tooltip)
    {
        if (tooltip == _tooltip) return;
        _tooltip = tooltip;
        Notify(NIM_MODIFY, NIF_TIP);
    }

    /// <summary>
    /// calls <paramref name="onTick"/> every <paramref name="intervalMs"/> on the UI thread,
    /// including while the menu is open.
    /// </summary>
    public void StartTimer(int intervalMs, Action onTick)
    {
        _onTick = onTick;
        SetTimer(_hwnd, TimerId, (uint)intervalMs, 0);
    }

    /// <summary>
    /// runs the message loop until <see cref="Quit"/> is called.
    /// </summary>
    public void Run()
    {
        MSG msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }

    public void Quit() => DestroyWindow(_hwnd);

    public void Dispose()
    {
        if (_added) Notify(NIM_DELETE, 0);
        _added = false;
        _instance = null;
    }

    private void AddIcon()
    {
        _added = Notify(NIM_ADD, NIF_MESSAGE | NIF_ICON | NIF_TIP);
    }

    private bool Notify(uint message, uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _hwnd,
            uID = 1,
            uFlags = flags,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon
        };

        var tip = _tooltip.AsSpan(0, Math.Min(_tooltip.Length, 127));
        tip.CopyTo(new Span<char>(data.szTip, 128));

        return Shell_NotifyIconW(message, &data);
    }

    private void ShowMenu()
    {
        var entries = _buildMenu();
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Text == null)
                {
                    AppendMenuW(menu, MF_SEPARATOR, 0, null);
                    continue;
                }

                var flags = MF_STRING;
                if (!entry.Enabled) flags |= MF_GRAYED;
                if (entry.Checked) flags |= MF_CHECKED;
                AppendMenuW(menu, flags, (nuint)(i + 1), entry.Text);
            }

            POINT cursor;
            GetCursorPos(&cursor);

            // required so the menu closes when the user clicks elsewhere
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, cursor.X, cursor.Y, _hwnd, 0);
            PostMessageW(_hwnd, WM_NULL, 0, 0);

            if (command > 0 && command <= entries.Count)
            {
                entries[command - 1].OnClick?.Invoke();
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        // exceptions must not cross back into native code: log and carry on
        try
        {
            var tray = _instance;
            if (tray != null)
            {
                switch (msg)
                {
                    case WM_TIMER when wParam == TimerId:
                        tray._onTick?.Invoke();
                        return 0;

                    case CallbackMessage when (uint)(lParam & 0xFFFF) == WM_RBUTTONUP:
                        tray.ShowMenu();
                        return 0;

                    case WM_DESTROY:
                        KillTimer(hwnd, TimerId);
                        tray.Dispose();
                        PostQuitMessage(0);
                        return 0;
                }

                // explorer restarted: the icon is gone and must be added again
                if (msg == tray._taskbarCreatedMessage && msg != 0)
                {
                    tray.AddIcon();
                    return 0;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex);
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }
}
