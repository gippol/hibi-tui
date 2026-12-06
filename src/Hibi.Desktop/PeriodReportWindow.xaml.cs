using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>週報・月報の種類。</summary>
internal enum PeriodKind
{
    Week,
    Month,
}

/// <summary>
/// 週報・月報を選んで下見し、書き出してクリップボードにコピーする窓（TUI 版の `w` と月報に当たる）。
/// ←→ で前後の期間、W / M で週報と月報を切り替える。中身は Core の <see cref="ReportGenerator"/> で作る。
/// 書き出したら <see cref="Message"/> に知らせる文を入れて閉じる。
/// </summary>
public partial class PeriodReportWindow : Window
{
    /// <summary>書き出したときに見渡す画面に出す知らせ。</summary>
    internal string? Message { get; private set; }

    /// <summary>さかのぼれるのはここまで（← を押し続けても日付の範囲を出ないように）。</summary>
    private static readonly DateOnly Earliest = new(2000, 1, 1);

    private readonly Func<DateOnly, TaskService> _viewFrom;
    // 窓を開いている間はデータが変わらないので、読み足したアーカイブは年ごとに使い回す（←→ のたびに読み直さない）
    private readonly Dictionary<int, TaskService> _views = [];
    private readonly string _reportDirectory;
    private readonly DateOnly _today;
    private PeriodKind _kind;
    private DateOnly _day;
    private string? _markdown;

    /// <param name="viewFrom">期間の始まりの日から、報告に使うサービスを返す（古い期間ならアーカイブを読み足したもの）。読めなければ例外。</param>
    internal PeriodReportWindow(Func<DateOnly, TaskService> viewFrom, string reportDirectory, DateOnly today, PeriodKind kind)
    {
        _viewFrom = viewFrom;
        _reportDirectory = reportDirectory;
        _today = today;
        _day = today;
        _kind = kind;
        InitializeComponent();
        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) => Focus();
        Display(kind, today);
    }

    private ReportPeriod Period => _kind == PeriodKind.Week ? ReportPeriod.WeekOf(_day) : ReportPeriod.MonthOf(_day);

    private string KindLabel => _kind == PeriodKind.Week ? "週報" : "月報";

    private void Display(PeriodKind kind, DateOnly day)
    {
        _kind = kind;
        _day = day;
        var period = Period;
        WeekTab.Tag = kind == PeriodKind.Week;
        MonthTab.Tag = kind == PeriodKind.Month;
        Heading.Text = kind == PeriodKind.Week
            ? $"{Short(period.From)}〜{Short(period.To)}"
            : $"{period.From.Year}年{period.From.Month}月";
        var current = period.From <= _today && _today <= period.To ? (kind == PeriodKind.Week ? "今週" : "今月") : null;
        // ファイル名になる名前（週は ISO 週番号）も見せる
        Sub.Text = current is null ? period.Name : $"{period.Name}・{current}";
        // 範囲より前・この先の期間には進めない
        Prev.IsEnabled = period.From > Earliest;
        Next.IsEnabled = period.To < _today;
        Ok.Content = $"{KindLabel}を書き出す";

        try
        {
            if (!_views.TryGetValue(period.From.Year, out var view))
                _views[period.From.Year] = view = _viewFrom(new DateOnly(period.From.Year, 1, 1));
            _markdown = kind == PeriodKind.Week ? ReportGenerator.GenerateWeekly(view, day) : ReportGenerator.GenerateMonthly(view, day);
            Preview.Text = _markdown;
            HideError();
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            // 足りない内容で出さないように、下見も書き出しもしない
            _markdown = null;
            Preview.Text = "";
            ShowError($"アーカイブを読めないので出せません: {ex.Message}");
        }
        Ok.IsEnabled = _markdown is not null;
        Preview.ScrollToHome();
    }

    private static string Short(DateOnly d) => $"{d.Month}/{d.Day}（{BusinessDayCalendar.JaWeekday(d)}）";

    private void Move(int delta)
    {
        if (delta < 0 && !Prev.IsEnabled) return;
        if (delta > 0 && !Next.IsEnabled) return;
        var period = Period;
        Display(_kind, delta < 0 ? period.From.AddDays(-1) : period.To.AddDays(1));
    }

    /// <summary>
    /// 種類を変えるときは、今見ている期間の終わり（今の期間なら今日）を含む週・月にする。
    /// 月から週ならその月の最後の週、月をまたぐ週から月なら終わりの側の月になる。
    /// </summary>
    private void Switch(PeriodKind kind)
    {
        if (kind == _kind) return;
        var period = Period;
        Display(kind, period.To < _today ? period.To : _today);
    }

    private void Commit()
    {
        if (_markdown is not { } markdown) return;
        var period = Period;
        string? path = null;
        string? error = null;
        try
        {
            path = _kind == PeriodKind.Week
                ? ReportWriter.WriteWeekly(_reportDirectory, period, markdown)
                : ReportWriter.WriteMonthly(_reportDirectory, _day, markdown);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
        }

        var copied = false;
        try
        {
            Clipboard.SetText(markdown);
            copied = true;
        }
        catch (ExternalException)
        {
            // クリップボードはほかのアプリが掴んでいることがある
        }

        if (path is not null)
            Message = $"{KindLabel}を書き出しました{(copied ? "（コピー済み）" : "")}: {path}";
        else if (copied)
            Message = $"{KindLabel}をクリップボードにコピーしました（ファイルには保存できませんでした: {error}）";
        else
        {
            // どこにも出せなかったので窓は閉じない（下見から選んでコピーもできる）
            ShowError($"{KindLabel}を保存できず、コピーもできませんでした: {error}");
            return;
        }
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }

    private void HideError() => Error.Visibility = Visibility.Collapsed;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 下見の中で Ctrl+C・Ctrl+A・Shift+矢印などを使えるように、修飾キー付きは Ctrl+Enter だけ受ける
        var modifiers = Keyboard.Modifiers;
        if (modifiers != ModifierKeys.None && !(modifiers == ModifierKeys.Control && e.Key == Key.Enter)) return;
        switch (e.Key)
        {
            case Key.Escape: DialogResult = false; break;
            case Key.Enter: Commit(); break;
            case Key.Left or Key.H: Move(-1); break;
            case Key.Right or Key.L: Move(1); break;
            case Key.W: Switch(PeriodKind.Week); break;
            case Key.M: Switch(PeriodKind.Month); break;
            case Key.Tab: Switch(_kind == PeriodKind.Week ? PeriodKind.Month : PeriodKind.Week); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnWeekTab(object sender, RoutedEventArgs e) => Switch(PeriodKind.Week);

    private void OnMonthTab(object sender, RoutedEventArgs e) => Switch(PeriodKind.Month);

    private void OnPrev(object sender, RoutedEventArgs e) => Move(-1);

    private void OnNext(object sender, RoutedEventArgs e) => Move(1);

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
