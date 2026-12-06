using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>1つのタスクの作業記録を直す窓（行ごとに日付・開始・終了）。</summary>
public partial class WorkLogWindow : Window
{
    private readonly TaskService _service;
    private readonly TaskItem _task;
    private readonly ObservableCollection<WorkLogRowVm> _rows = [];
    private readonly DispatcherTimer _clockTimer;
    private long _lastMinute;
    private List<WorkLog>? _logs;

    internal WorkLogWindow(TaskService service, TaskItem task)
    {
        _service = service;
        _task = task;
        InitializeComponent();

        TaskTitle.Text = task.Title;
        foreach (var l in task.WorkLogs.OrderBy(l => l.Start)) AddRow(WorkLogRow.Format(l), original: l);
        Rows.ItemsSource = _rows;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) =>
        {
            var minute = _service.Now.UtcTicks / TimeSpan.TicksPerMinute;
            if (minute == _lastMinute) return;
            Validate();
        };

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) =>
        {
            if (_rows.Count == 0) AddNew();
            else _rows[^1].FocusMe = true;
            Validate();
            _clockTimer.Start();
        };
        Closed += (_, _) => _clockTimer.Stop();
    }

    private static TimeSpan LocalOffset(DateTime t) => TimeZoneInfo.Local.GetUtcOffset(t);

    private void AddRow((string Date, string Start, string End) v, bool focus = false, WorkLog? original = null)
    {
        var row = new WorkLogRowVm { Date = v.Date, Start = v.Start, End = v.End, Original = original, Initial = v };
        row.Edited += Validate;
        _rows.Add(row);
        if (focus) row.FocusMe = true;
    }

    /// <summary>
    /// 記録を足す。今からさかのぼって、ほかの記録のない時間に入れる:
    /// 終わりは記録のない時間の終わり、始まりはその前に終わった記録の終わり（4時間以内なら）か、終わりの30分前。
    /// </summary>
    private void AddNew()
    {
        var now = _service.Now;
        var logs = _service.Data.Tasks.Where(t => t != _task).SelectMany(t => t.WorkLogs).Concat(ParsedRows()).ToList();
        var end = now;
        // 終わりにかかっている記録があれば、その始まりまでさかのぼる（続いていればさらに）
        while (logs.Where(l => l.Start < end && (l.End ?? now) >= end.AddMinutes(-1)).Select(l => l.Start).DefaultIfEmpty(end).Min() is var s && s < end)
            end = s;
        var start = logs.Where(l => l.End <= end).Select(l => l.End!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        if (end - start < TimeSpan.FromMinutes(1) || end - start > TimeSpan.FromHours(4)) start = end.AddMinutes(-30);
        AddRow(WorkLogRow.Format(new WorkLog { Start = start, End = end }), focus: true);
        Validate();
    }

    /// <summary>今の行のうち読めるもの。</summary>
    private IEnumerable<WorkLog> ParsedRows()
    {
        var now = _service.Now;
        foreach (var row in _rows)
        {
            if (row.IsUntouched)
            {
                yield return row.Original!;
                continue;
            }
            WorkLog? l = null;
            try
            {
                l = WorkLogRow.Parse(row.Date, row.Start, row.End, now, LocalOffset);
            }
            catch (FormatException)
            {
            }
            if (l is not null) yield return l;
        }
    }

    private void Validate()
    {
        if (!IsLoaded) return;
        var now = _service.Now;
        _lastMinute = now.UtcTicks / TimeSpan.TicksPerMinute;
        var logs = new List<WorkLog>();
        var ok = true;
        var total = TimeSpan.Zero;
        var openRows = _rows.Count(r => r.IsOpen);

        foreach (var row in _rows)
        {
            try
            {
                // 触っていない元の記録は秒・オフセット付きのまま残し、未来時刻・同一分の検証はしない（ReplaceWorkLogs と同じ）
                var untouched = row.IsUntouched;
                var l = untouched ? row.Original! : WorkLogRow.Parse(row.Date, row.Start, row.End, now, LocalOffset);
                var problem = !untouched && (l.Start > now || l.End > now) ? "未来の時刻です"
                    : l.End is null && _task.IsCompleted ? "完了したタスクです。終了時刻を入れてください"
                    : l.End is null && openRows > 1 ? "計測中（終了が空）は1つまでです"
                    : l.End is null && _service.Running is { } r && r.Task != _task ? $"「{r.Task.Title}」が計測中です。終了時刻を入れてください"
                    : null;
                if (problem is not null)
                {
                    Mark(row, problem, error: true);
                    ok = false;
                    continue;
                }
                var length = l.DurationAt(now);
                total += length;
                Mark(row, (l.End is null ? "計測中 " : "") + Minutes(length), error: false);
                logs.Add(l);
            }
            catch (FormatException ex)
            {
                Mark(row, ex.Message, error: true);
                ok = false;
            }
        }

        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Total.Text = $"合計 {Minutes(total)}" + (_task.EstimateMinutes is { } e ? $"（見積もり {Estimate.Format(e)}）" : "");
        Warnings.ItemsSource = ok
            ? _service.OverlapsOf(_task.Id, logs)
                .Select(o => $"{Span(o.Log)} が「{o.Task.Title}」の {Span(o.With)} と重なっています")
                .ToList()
            : null;
        _logs = ok ? logs : null;
        Ok.IsEnabled = ok;
        Error.Visibility = Visibility.Collapsed;
    }

    private static void Mark(WorkLogRowVm row, string info, bool error)
    {
        row.Info = info;
        row.IsError = error;
    }

    private static string Minutes(TimeSpan d) => Estimate.Format((int)d.TotalMinutes);

    private static string Span(WorkLog l) =>
        l.Start.ToString("M/d HH:mm", CultureInfo.InvariantCulture) + "–" +
        (l.End?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "計測中");

    private void Save()
    {
        Validate();
        if (_logs is null) return;
        try
        {
            _service.ReplaceWorkLogs(_task.Id, _logs);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = KeyRead.Ctrl;
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Enter:
                Save();
                break;
            case Key.N when ctrl:
                AddNew();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not WorkLogRowVm row) return;
        row.Edited -= Validate;
        _rows.Remove(row);
        Validate();
    }

    private void OnAdd(object sender, RoutedEventArgs e) => AddNew();

    private void OnOk(object sender, RoutedEventArgs e) => Save();

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
