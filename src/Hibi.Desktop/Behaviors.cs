using System.Windows;
using System.Windows.Input;

namespace Hibi.Desktop;

public static class Behaviors
{
    /// <summary>true になったら、その要素が見えるところまでスクロールする（キーで選んだ行を見せる）。</summary>
    public static readonly DependencyProperty BringIntoViewWhenProperty = DependencyProperty.RegisterAttached(
        "BringIntoViewWhen", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnBringIntoViewWhen));

    public static bool GetBringIntoViewWhen(DependencyObject d) => (bool)d.GetValue(BringIntoViewWhenProperty);

    public static void SetBringIntoViewWhen(DependencyObject d, bool value) => d.SetValue(BringIntoViewWhenProperty, value);

    private static void OnBringIntoViewWhen(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && d is FrameworkElement fe)
            fe.Dispatcher.BeginInvoke(() => fe.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}

/// <summary>キーの読み取り。日本語入力がオンでも本来のキーで判定する。</summary>
internal static class KeyRead
{
    public static Key Of(KeyEventArgs e) => e.Key switch
    {
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.System => e.SystemKey,
        _ => e.Key,
    };

    /// <summary>数字キー（上の列・テンキー）なら 0〜9。それ以外は -1。</summary>
    public static int Digit(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => k - Key.D0,
        >= Key.NumPad0 and <= Key.NumPad9 => k - Key.NumPad0,
        _ => -1,
    };

    public static bool IsPlus(Key k) => k is Key.OemPlus or Key.Add;

    public static bool IsMinus(Key k) => k is Key.OemMinus or Key.Subtract;

    public static bool IsHelp(Key k) => k is Key.OemQuestion or Key.F1;
}
