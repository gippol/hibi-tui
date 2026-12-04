using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Hibi.Desktop;

internal static partial class NativeMethods
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    public const int WmHotKey = 0x0312;
    public const uint ModAlt = 0x1, ModControl = 0x2, ModNoRepeat = 0x4000;
    public const uint VkSpace = 0x20;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(IntPtr hwnd, int id);

    /// <summary>タイトルバーを暗い色にする（Windows 11 / 10 20H1 以降。効かなくても何もしない）。</summary>
    public static void UseDarkTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref on, sizeof(int));
    }
}
