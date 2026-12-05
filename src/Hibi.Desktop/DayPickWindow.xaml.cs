using System.IO;
using System.Windows;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// 過去の業務日を選ぶ窓（TUI 版の Shift+N / Shift+R で日付を聞くところ）。決めたら <see cref="Result"/> に入れて閉じる。
/// 選ぶ手がかりに、その日の作業時間・ふり返りを書いたか・日報を書き出したかを出す。今日より先には進めない。
/// </summary>
public partial class DayPickWindow : Window
{
    internal DateOnly? Result { get; private set; }

    private readonly TaskService _service;
    private readonly Func<DateOnly, TaskService> _viewFrom;
    private readonly string _reportDirectory;
    private readonly DateOnly _today;
    // 古い日はアーカイブを読み足して作業時間を数える。ViewFrom はその年以降のファイルを読むので、年ごとに使い回す
    private readonly Dictionary<int, TaskService> _views = [];
    private DateOnly _day;

    /// <param name="viewFrom">その日からの作業を数えるのに使うサービス（古い日ならアーカイブを読み足したもの）。読めなければ例外。</param>
    internal DayPickWindow(string heading, TaskService service, Func<DateOnly, TaskService> viewFrom, string reportDirectory, DateOnly initial)
    {
        _service = service;
        _viewFrom = viewFrom;
        _reportDirectory = reportDirectory;
        _today = service.Today;
        InitializeComponent();
        Heading.Text = heading;
        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) => Focus();
        Display(initial);
    }

    /// <summary>さかのぼれるのはここまで（PgUp を押し続けても日付の範囲を出ないように）。</summary>
    private static readonly DateOnly Earliest = new(2000, 1, 1);

    /// <summary>その日を出す。今日より先・<see cref="Earliest"/> より前は端に寄せる。</summary>
    private void Display(DateOnly day)
    {
        _day = day > _today ? _today : day < Earliest ? Earliest : day;
        DayText.Text = $"{_day.Year}年{_day.Month}月{_day.Day}日（{BusinessDayCalendar.JaWeekday(_day)}）";
        var ago = _today.DayNumber - _day.DayNumber;
        DaySub.Text = ago switch { 0 => "今日", 1 => "昨日", _ => $"{ago}日前" };
        Next.IsEnabled = _day < _today;

        Worked.Text = WorkedText(_day);
        var notes = _service.GetNotes(_day);
        var hasNotes = notes.Problem is not null || notes.Try is not null || notes.Note is not null;
        Notes.Text = hasNotes ? "ふり返り: 書いてある" : "ふり返り: まだ";
        Notes.Foreground = (System.Windows.Media.Brush)FindResource(hasNotes ? "Text" : "Faint");
        var reported = File.Exists(ReportWriter.DailyPath(_reportDirectory, _day));
        Report.Text = reported ? "日報: 書き出してある（書き出すと上書き）" : "日報: まだ書き出していない";
        Report.Foreground = (System.Windows.Media.Brush)FindResource(reported ? "Text" : "Faint");
    }

    private string WorkedText(DateOnly day)
    {
        TaskService view;
        try
        {
            if (!_views.TryGetValue(day.Year, out view!))
                _views[day.Year] = view = _viewFrom(new DateOnly(day.Year, 1, 1));
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            Worked.Foreground = (System.Windows.Media.Brush)FindResource("Warn");
            return $"作業: アーカイブを読めないのでわかりません（{ex.Message}）";
        }
        var tasks = view.Data.Tasks.Where(t => view.WorkedOn(t, day)).ToList();
        Worked.Foreground = (System.Windows.Media.Brush)FindResource(tasks.Count > 0 ? "Text" : "Faint");
        if (tasks.Count == 0) return "作業: 記録なし";
        var total = tasks.Aggregate(TimeSpan.Zero, (sum, t) => sum + view.DurationIn(t, day, day));
        return $"作業: {DurationFormat.Compact(total)}（{tasks.Count}件）";
    }

    private void Commit()
    {
        Result = _day;
        DialogResult = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Escape: DialogResult = false; break;
            case Key.Enter: Commit(); break;
            case Key.Left or Key.H: Display(_day.AddDays(-1)); break;
            case Key.Right or Key.L: Display(_day.AddDays(1)); break;
            case Key.Up or Key.K: Display(_day.AddDays(-7)); break;
            case Key.Down or Key.J: Display(_day.AddDays(7)); break;
            case Key.PageUp: Display(_day.AddMonths(-1)); break;
            case Key.PageDown: Display(_day.AddMonths(1)); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnPrev(object sender, RoutedEventArgs e) => Display(_day.AddDays(-1));

    private void OnNext(object sender, RoutedEventArgs e) => Display(_day.AddDays(1));

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
