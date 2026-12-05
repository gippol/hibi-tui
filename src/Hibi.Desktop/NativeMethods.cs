using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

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

    private const int DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34, DwmwaCaptionColor = 35;
    private const int DwmwcpDoNotRound = 1;

    /// <summary>
    /// タイトルバーを紙の色（テーマの Bg）、窓の縁を墨（Ink）にし、窓の角を丸めない
    /// （色と角は Windows 11 から。効かなくても何もしない）。文字の色は Windows に任せ、
    /// 手前にない窓のタイトルがうすくなるのを残す。
    /// </summary>
    public static void UsePaperTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        Set(hwnd, DwmwaUseImmersiveDarkMode, 0);
        Set(hwnd, DwmwaCaptionColor, ColorRef(window, "Bg"));
        Set(hwnd, DwmwaBorderColor, ColorRef(window, "Ink"));
        Set(hwnd, DwmwaWindowCornerPreference, DwmwcpDoNotRound);
    }

    private static void Set(IntPtr hwnd, int attribute, int value) =>
        _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    /// <summary>テーマの色を COLORREF（0x00BBGGRR）にする。</summary>
    private static int ColorRef(Window window, string key)
    {
        var c = ((SolidColorBrush)window.FindResource(key)).Color;
        return c.R | (c.G << 8) | (c.B << 16);
    }
}
