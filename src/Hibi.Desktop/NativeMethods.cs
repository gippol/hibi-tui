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

    private const int DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34, DwmwaCaptionColor = 35, DwmwaTextColor = 36;
    private const int DwmwcpDoNotRound = 1;

    /// <summary>
    /// タイトルバーを紙の色（生成り）と墨の文字にし、窓の角を丸めない
    /// （色と角は Windows 11 から。効かなくても何もしない）。
    /// </summary>
    public static void UsePaperTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        Set(hwnd, DwmwaUseImmersiveDarkMode, 0);
        Set(hwnd, DwmwaCaptionColor, ColorRef(0xEF, 0xE8, 0xD8));
        Set(hwnd, DwmwaTextColor, ColorRef(0x1E, 0x1A, 0x16));
        Set(hwnd, DwmwaBorderColor, ColorRef(0x1E, 0x1A, 0x16));
        Set(hwnd, DwmwaWindowCornerPreference, DwmwcpDoNotRound);
    }

    private static void Set(IntPtr hwnd, int attribute, int value) =>
        _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    /// <summary>COLORREF は 0x00BBGGRR。</summary>
    private static int ColorRef(byte r, byte g, byte b) => r | (g << 8) | (b << 16);
}
