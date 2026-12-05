using System.Windows;
using System.Windows.Input;

namespace Hibi.Desktop;

public static class Behaviors
{
    /// <summary>true になったら、その入力欄にフォーカスを移して中身を選ぶ（足した行にすぐ書けるように）。</summary>
    public static readonly DependencyProperty FocusWhenProperty = DependencyProperty.RegisterAttached(
        "FocusWhen", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnFocusWhen));

    public static bool GetFocusWhen(DependencyObject d) => (bool)d.GetValue(FocusWhenProperty);

    public static void SetFocusWhen(DependencyObject d, bool value) => d.SetValue(FocusWhenProperty, value);

    private static void OnFocusWhen(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || d is not UIElement element) return;
        element.Dispatcher.BeginInvoke(() =>
        {
            element.Focus();
            if (element is System.Windows.Controls.TextBox box) box.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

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

    /// <summary>Ctrl・Alt・Windows のどれかを押している（キー1つの操作に当てない）。</summary>
    public static bool HasCommandModifier => (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;

    public static bool Shift => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    public static bool Ctrl => (Keyboard.Modifiers & ModifierKeys.Control) != 0;

    public static bool IsPlus(Key k) => k is Key.OemPlus or Key.Add;

    public static bool IsMinus(Key k) => k is Key.OemMinus or Key.Subtract;

    /// <summary>? （Shift+/）か F1。</summary>
    public static bool IsHelp(Key k) => k is Key.OemQuestion or Key.F1;

    /// <summary>/ （Shift なし。テンキーの / も）。? と同じキーなので、<see cref="IsHelp"/> より先に見る。</summary>
    public static bool IsFilter(Key k, bool shifted) => k == Key.Divide || (k == Key.OemQuestion && !shifted);
}
