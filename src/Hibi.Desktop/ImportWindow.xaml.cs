using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// カレンダーの予定（<see cref="ICalendar"/>）を選んでタスクにする窓。
/// 予定ごとの欄（空なら上の「まとめて付ける」）に、一行記法でまとまり・プロジェクト・見積もり・入れる先を書ける。
/// </summary>
public partial class ImportWindow : Window
{
    private readonly TaskService _service;
    private readonly List<ImportRowVm> _rows;

    /// <summary>取り込んだタスクの数（閉じたあとに見る）。</summary>
    internal int ImportedCount { get; private set; }

    internal ImportWindow(TaskService service, string fileName, IReadOnlyList<CalendarEvent> events)
    {
        _service = service;
        InitializeComponent();
        Sub.Text = fileName;

        DateOnly? previous = null;
        // 同じ会議が別のカレンダーにも入っている（UID が違う）ときは、タスクのタイトルが同じになるので1つだけ出す
        _rows = events.DistinctBy(TaskService.EventTitle).Select(e =>
        {
            var day = service.Calendar.DayOf(e.Start);
            var row = new ImportRowVm(e, day, showDayHeader: day != previous, imported: service.IsImported(e), today: day == service.Today);
            previous = day;
            return row;
        }).ToList();
        Rows.ItemsSource = _rows;
        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InputMethod.SetPreferredImeState(Common, InputMethodState.On);

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) =>
        {
            Common.Focus();
            Update();
        };
    }

    /// <summary>チェックした予定を、書いた一行記法と合わせて読む。読めない欄があればそのメッセージ。</summary>
    private (List<CaptureLine.Result> Lines, string? Error) Collect()
    {
        var lines = new List<CaptureLine.Result>();
        string? error = null;
        foreach (var row in _rows)
        {
            row.Preview = null;
            if (!row.CanImport) continue;
            var text = string.IsNullOrWhiteSpace(row.Extra) ? Common.Text : row.Extra;
            var extra = CaptureLine.Parse(text);
            var line = _service.EventLine(row.Event, extra);
            string? problem = extra.Title.Length > 0 ? $"「{extra.Title}」は読めません（> # ~ @ で書きます。名前のスペースは _）"
                : extra.Repeat is not null ? "カレンダーの予定には繰り返し（*）を付けられません（日付ごとの予定として取り込みます）"
                : line.Problem switch
                {
                    CaptureLine.Problem.TooLarge => $"見積もりは {Estimate.Format(Estimate.Max)} までです",
                    CaptureLine.Problem.EmptyName => "まとまりかプロジェクトの名前が空です",
                    _ => null,
                };
            row.Preview = problem ?? Describe(line);
            row.HasProblem = problem is not null;
            if (!row.IsChecked) continue;
            if (problem is not null) error ??= $"{row.Title}: {problem}";
            else lines.Add(line);
        }
        return (lines, error);
    }

    private static string Describe(CaptureLine.Result line)
    {
        var parts = new List<string> { $"→ {PlanSlots.LabelOf(line.Slot ?? PlanSlot.Today)}", Estimate.Format(line.EstimateMinutes ?? Estimate.Default) };
        if (line.Goal is { } g) parts.Add($">{g}");
        if (line.Project is { } p) parts.Add(line.Activity is { } a ? $"#{p}/{a}" : $"#{p}");
        return string.Join("  ", parts);
    }

    private void Update()
    {
        var (lines, error) = Collect();
        Error.Text = error ?? "";
        Error.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        Ok.Content = lines.Count == 0 ? "取り込む" : $"{lines.Count}件を取り込む";
        Ok.IsEnabled = error is null && lines.Count > 0;
    }

    private void Commit()
    {
        var (lines, error) = Collect();
        if (error is not null || lines.Count == 0) return;
        try
        {
            _service.CaptureAll(lines, PlanSlot.Week);
            ImportedCount = lines.Count;
            DialogResult = true;
        }
        catch (ArgumentException ex)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
    }

    private void Toggle(object sender)
    {
        if ((sender as FrameworkElement)?.DataContext is not ImportRowVm { CanImport: true } row) return;
        row.IsChecked = !row.IsChecked;
        Update();
    }

    private void OnToggle(object sender, RoutedEventArgs e) => Toggle(sender);

    private void OnTitleClick(object sender, MouseButtonEventArgs e) => Toggle(sender);

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) Update();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 日本語入力の変換中の Esc / Enter は変換に使うので、ここでは受けない（e.Key が ImeProcessed になる）
        if (e.Key == Key.Escape)
            DialogResult = false;
        else if (e.Key == Key.Enter && KeyRead.Ctrl)
            Commit();
        else
            return;
        e.Handled = true;
    }

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}

/// <summary>取り込む窓の1行（予定1件）。</summary>
public sealed class ImportRowVm : Observable
{
    private bool _isChecked;
    private string _extra = "";
    private string? _preview;
    private bool _hasProblem;

    internal ImportRowVm(CalendarEvent e, DateOnly day, bool showDayHeader, bool imported, bool today)
    {
        Event = e;
        ShowDayHeader = showDayHeader;
        CanImport = !imported;
        _isChecked = !imported && today;
        var c = CultureInfo.InvariantCulture;
        DayHeader = $"{day.ToString("M/d", c)}（{BusinessDayCalendar.JaWeekday(day)}）{(today ? " 今日" : "")}";
        Time = $"{e.Start.ToString("HH:mm", c)}〜{e.End.ToString("HH:mm", c)}";
    }

    internal CalendarEvent Event { get; }

    public string Title => Event.Title;
    public string Time { get; }
    public string DayHeader { get; }
    public bool ShowDayHeader { get; }

    /// <summary>まだ取り込んでいない（取り込み済みは選べない）。</summary>
    public bool CanImport { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    /// <summary>この予定だけに付ける一行記法（空なら「まとめて付ける」を使う）。</summary>
    public string Extra
    {
        get => _extra;
        set => Set(ref _extra, value);
    }

    /// <summary>どう取り込むか（読めないときはその理由）。</summary>
    internal string? Preview
    {
        get => _preview;
        set
        {
            Set(ref _preview, value);
            Raise(nameof(Note));
        }
    }

    internal bool HasProblem
    {
        get => _hasProblem;
        set
        {
            Set(ref _hasProblem, value);
            Raise(nameof(NoteBrush));
        }
    }

    public string Note => CanImport ? Preview ?? "" : "取り込み済み";

    public Brush NoteBrush => (Brush)Application.Current.FindResource(HasProblem ? "Warn" : "Faint");
}
