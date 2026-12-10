using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace MathSnip.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4D53; // 'MS'

    private HwndSource? _source;
    private bool _registered;

    public event Action? HotkeyPressed;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public bool Register(Window window, string modifiersText, string keyText)
    {
        Unregister();

        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero)
            helper.EnsureHandle();

        _source ??= HwndSource.FromHwnd(helper.Handle);
        _source?.RemoveHook(WndProc);
        _source?.AddHook(WndProc);

        uint mods = ParseModifiers(modifiersText);
        if (!Enum.TryParse<Key>(keyText, true, out var key))
            key = Key.M;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        _registered = RegisterHotKey(helper.Handle, HotkeyId, mods | 0x4000, vk); // MOD_NOREPEAT = 0x4000
        return _registered;
    }

    public void Unregister()
    {
        if (_registered && _source is not null && _source.Handle != IntPtr.Zero)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    private static uint ParseModifiers(string modifiersText)
    {
        uint mods = 0;
        if (string.IsNullOrWhiteSpace(modifiersText))
            return 0x0002 | 0x0001; // Ctrl + Alt

        foreach (string part in modifiersText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) mods |= 0x0001;
            else if (part.Equals("Control", StringComparison.OrdinalIgnoreCase) || part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) mods |= 0x0002;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) mods |= 0x0004;
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase) || part.Equals("Windows", StringComparison.OrdinalIgnoreCase)) mods |= 0x0008;
        }
        return mods == 0 ? (0x0002 | 0x0001) : mods;
    }

    public void Dispose()
    {
        Unregister();
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
