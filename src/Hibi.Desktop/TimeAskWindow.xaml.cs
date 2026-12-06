using System.Windows;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// 時刻を1つ聞く窓（さかのぼって開始・時刻を決めて止める・止め忘れ）。
/// 書き方は <see cref="StartTimeText"/>。決めると <c>apply</c> を呼び、エラーなら窓に出して聞き直す。
/// </summary>
public partial class TimeAskWindow : Window
{
    private readonly Func<DateTimeOffset> _now;
    private readonly string _what;
    private readonly Func<DateTimeOffset, DateTimeOffset, TimePreview> _describe;
    private readonly Action<DateTimeOffset> _apply;
    private DateTimeOffset? _at;

    internal TimeAskWindow(TimeAsk ask, Func<DateTimeOffset> now)
    {
        _now = now;
        _what = ask.What;
        _describe = ask.Describe;
        _apply = ask.Apply;
        InitializeComponent();

        Title = ask.Title;
        Heading.Text = ask.Heading;
        Message.Text = ask.Message ?? "";
        Message.Visibility = ask.Message is null ? Visibility.Collapsed : Visibility.Visible;
        Choices.ItemsSource = ask.Choices;
        Ok.Content = ask.OkLabel;
        Cancel.Content = ask.CancelLabel;
        Input.Text = ask.Initial;

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) =>
        {
            Input.Focus();
            Input.SelectAll();
            Update();
        };
    }

    private void Update()
    {
        Error.Visibility = Visibility.Collapsed;
        try
        {
            var now = _now();
            var at = StartTimeText.Parse(Input.Text, now, _what);
            var preview = _describe(at, now);
            _at = preview.IsError ? null : at;
            Preview.Text = preview.Text;
            Preview.Foreground = (System.Windows.Media.Brush)FindResource(preview.IsError ? "Warn" : "Text");
        }
        catch (FormatException ex)
        {
            _at = null;
            Preview.Text = Input.Text.Trim().Length == 0 ? "" : ex.Message;
            Preview.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
        }
        Ok.IsEnabled = _at is not null;
    }

    private void Commit()
    {
        Update();
        if (_at is not { } at) return;
        try
        {
            _apply(at);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                Commit();
                break;
            case Key.Escape:
                DialogResult = false;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (IsLoaded) Update();
    }

    private void OnChoice(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TimeChoice c) return;
        Input.Text = c.Text;
        Input.Focus();
        Input.CaretIndex = Input.Text.Length;
    }

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}

/// <summary>時刻を聞く窓のプレビュー表示。</summary>
internal sealed record TimePreview(string Text, bool IsError = false);

/// <summary>時刻を聞く窓の中身。</summary>
internal sealed record TimeAsk(
    string Title,
    string Heading,
    string? Message,
    string What,
    string Initial,
    IReadOnlyList<TimeChoice> Choices,
    Func<DateTimeOffset, DateTimeOffset, TimePreview> Describe,
    Action<DateTimeOffset> Apply,
    string OkLabel,
    string CancelLabel = "キャンセル");
