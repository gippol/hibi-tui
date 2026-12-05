using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面（作業前）。今日・今週・あとでの3列とまとまり。キー1つで操作する。</summary>
public partial class MainWindow : Window
{
    private const int HotKeyId = 1;

    /// <summary>列の並び（<see cref="PlanSlots"/> の順）。数字キーの 1 から順に当たる。</summary>
    internal static readonly PlanSlot[] Slots = PlanSlots.All.Select(s => s.Slot).ToArray();

    internal static string LabelOf(PlanSlot slot) => PlanSlots.LabelOf(slot);

    private readonly TaskService _service;
    private readonly TaskStore _store;
    private readonly AppConfig _config;
    private readonly string _configPath;
    private string _savedDataDirectory; // 設定ファイルに書いたデータのフォルダ（変えても次の起動まで今のフォルダを使う）
    private readonly DispatcherTimer _ticker;
    private readonly DispatcherTimer _statusTimer;
    private List<TaskRowVm> _rows = [];
    private Guid? _selectedId;
    private Guid? _filterGoal;
    private string _filterText = ""; // 文字での絞り込み（TaskFilter）
    private DateOnly _day;
    private FocusWindow? _focus;
    private CaptureWindow? _capture;
    private HwndSource? _source;
    private bool _hotKey;
    private bool _quitting;
    private bool _saveFailed; // 最後の保存（OnChanged）が失敗したか

    internal MainWindow(TaskService service, TaskStore store, AppConfig config, string configPath)
    {
        _service = service;
        _store = store;
        _config = config;
        _configPath = configPath;
        _savedDataDirectory = config.DataDirectory;
        _day = service.Today;
        InitializeComponent();

        FooterKeys.ItemsSource = KeyMap.Footer;
        HelpGroups.ItemsSource = KeyMap.Groups;

        _ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _ticker.Tick += (_, _) => OnTick();
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusTimer.Tick += (_, _) =>
        {
            Status.Text = "";
            _statusTimer.Stop();
        };

        _service.Changed += OnChanged;
        SourceInitialized += (_, _) => OnSourceInitialized();
        Loaded += (_, _) =>
        {
            Refresh();
            _ticker.Start();
            Keyboard.Focus(this);
            CheckForgottenTimer();
        };
        Activated += (_, _) =>
        {
            if (Picker.Visibility == Visibility.Visible) PickerInput.Focus();
            else if (FocusManager.GetFocusedElement(this) == FilterInput) FilterInput.Focus();
            else Keyboard.Focus(this);
        };
    }

    internal TaskService Service => _service;

    // ---------- 表示 ----------

    private void Refresh()
    {
        Dateline.Text = KanjiDate.Format(_service.Today);
        var columns = Slots.Select(BuildColumn).ToList();
        _rows = columns.SelectMany(c => c.Tasks.Concat(c.Done)).ToList();

        // 選んでいたタスクが見えなくなったら、いちばん左の列の先頭を選ぶ
        var grid = Grid();
        if (_selectedId is not { } sel || !grid.Any(c => c.Contains(sel)))
            _selectedId = grid.FirstOrDefault(c => c.Count > 0)?[0];
        foreach (var r in _rows) r.IsSelected = !r.IsDone && r.Id == _selectedId;

        Columns.ItemsSource = columns;
        Goals.ItemsSource = BuildGoals();
        UpdateFilterInfo(columns.Sum(c => c.Count));
        UpdateRunBar();
        _focus?.Refresh();
    }

    private ColumnVm BuildColumn(PlanSlot slot)
    {
        var open = OpenVisible(slot);
        var sum = TaskService.EstimateTotal(open);
        var cap = (int)Math.Round(_config.DailyCapacityHours * 60);
        var over = sum > cap;
        return new ColumnVm
        {
            Slot = slot,
            Label = LabelOf(slot),
            Tasks = open.Select(t => TaskRowVm.Create(_service, t)).ToList(),
            Done = _service.CompletedTodayIn(slot, _filterGoal).Where(Matches).Select(t => TaskRowVm.Create(_service, t)).ToList(),
            EmptyText = _filterText.Length > 0 ? "当てはまるタスクはありません" : "ここにタスクはありません",
            SumText = Estimate.Format(sum),
            CapacityRatio = cap == 0 ? 1 : Math.Min(1.0, (double)sum / cap),
            CapacityLabel = $"使える時間 {Estimate.Format(cap)} のうち",
            CapacityText = $"{Estimate.Format(sum)} / {Estimate.Format(cap)}" + (over ? "（詰め込みすぎ）" : ""),
            IsOver = over,
        };
    }

    private List<GoalVm> BuildGoals()
    {
        var goals = new List<GoalVm>
        {
            new() { Name = "すべて", IsSelected = _filterGoal is null, ProgressText = $"{_service.OpenTasks().Count} 件" },
        };
        var active = _service.ActiveGoals().ToList();
        if (_service.FindGoal(_filterGoal) is { } f && !active.Contains(f)) active.Add(f);
        foreach (var g in active)
        {
            var (done, total, remaining) = _service.GoalProgress(g.Id);
            goals.Add(new GoalVm
            {
                Id = g.Id,
                Name = g.Name,
                IsSelected = _filterGoal == g.Id,
                Color = GoalPalette.Brush(GoalPalette.Of(_service, g.Id)),
                Ratio = total == 0 ? 0 : (double)done / total,
                ProgressText = $"{done}/{total} 完了",
                RemainingText = "残り " + Estimate.Format(remaining),
            });
        }
        return goals;
    }

    private void UpdateRunBar()
    {
        if (_service.Running is not { } r)
        {
            RunBar.Visibility = Visibility.Collapsed;
            return;
        }
        RunBar.Visibility = Visibility.Visible;
        RunTitle.Text = r.Task.Title;
        RunTimer.Text = DurationFormat.Clock(_service.TotalDuration(r.Task));
        RunEst.Text = r.Task.EstimateMinutes is { } e ? "/ " + Estimate.Format(e) : "";
    }

    private void OnTick()
    {
        // 日付の切り替わり時刻を過ぎたら「今日の完了」などを新しい業務日に合わせる
        if (_service.Today != _day)
        {
            _day = _service.Today;
            Refresh();
            return;
        }
        foreach (var r in _rows) r.Tick(_service);
        UpdateRunBar();
        _focus?.Tick();
    }

    private void OnChanged()
    {
        try
        {
            _store.Save(_service.Data);
            _saveFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _saveFailed = true;
            ShowStatus($"保存できませんでした: {ex.Message}");
        }
        Refresh();
    }

    internal void ShowStatus(string message)
    {
        Status.Text = message;
        _statusTimer.Stop();
        _statusTimer.Start();
        _focus?.ShowStatus(message);
    }

    // ---------- 選ぶ ----------

    /// <summary>列ごとの、今見えている未完了タスクの id。</summary>
    private List<List<Guid>> Grid() =>
        Slots.Select(s => OpenVisible(s).Select(t => t.Id).ToList()).ToList();

    /// <summary>その列の、今見えている（まとまりと文字の絞り込みに当たる）未完了タスク（並び順）。</summary>
    private List<TaskItem> OpenVisible(PlanSlot slot) => _service.OpenIn(slot, _filterGoal).Where(Matches).ToList();

    /// <summary>文字の絞り込みに当たるか（タイトル・プロジェクト・まとまりの名前。メモの中身は探さない）。</summary>
    private bool Matches(TaskItem task) => TaskFilter.Matches(task, _filterText, _service.FindGoal(task.GoalId)?.Name);

    private TaskItem? Selected() => _selectedId is { } id ? _service.Find(id) : null;

    private void Select(Guid? id)
    {
        _selectedId = id;
        foreach (var r in _rows) r.IsSelected = !r.IsDone && r.Id == id;
    }

    private void MoveSelection(int dColumn, int dRow)
    {
        var grid = Grid();
        var c = grid.FindIndex(col => _selectedId is { } id && col.Contains(id));
        if (c < 0)
        {
            Select(grid.FirstOrDefault(col => col.Count > 0)?[0]);
            return;
        }
        var r = grid[c].IndexOf(_selectedId!.Value);
        if (dRow != 0)
        {
            r = Math.Clamp(r + dRow, 0, grid[c].Count - 1);
        }
        else
        {
            var nc = c + dColumn;
            while (nc >= 0 && nc < grid.Count && grid[nc].Count == 0) nc += dColumn;
            if (nc < 0 || nc >= grid.Count) return;
            c = nc;
            r = Math.Min(r, grid[c].Count - 1);
        }
        Select(grid[c][r]);
    }

    /// <summary>同じ列で隣のタスク（完了・削除したあとに選ぶもの）。</summary>
    private Guid? NeighborOf(Guid id)
    {
        foreach (var col in Grid())
        {
            var i = col.IndexOf(id);
            if (i < 0) continue;
            return i + 1 < col.Count ? col[i + 1] : i > 0 ? col[i - 1] : null;
        }
        return null;
    }

    private void CycleGoal()
    {
        var ids = new List<Guid?> { null };
        ids.AddRange(_service.ActiveGoals().Select(g => (Guid?)g.Id));
        var i = ids.IndexOf(_filterGoal);
        SetFilter(ids[(i + 1) % ids.Count]);
    }

    private void SetFilter(Guid? goalId)
    {
        _filterGoal = goalId;
        Refresh();
    }

    // ---------- 文字で絞り込む（/） ----------

    private void FocusFilter()
    {
        FilterInput.Focus();
        FilterInput.SelectAll();
    }

    private void OnFilterTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _filterText = FilterInput.Text.Trim();
        Refresh();
    }

    // 離れるときの LostKeyboardFocus ではまだ IsKeyboardFocusWithin が true なので、移る先で見る
    private void OnFilterFocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        UpdateFilterInfo(Grid().Sum(c => c.Count), e.NewFocus == FilterInput);

    private void UpdateFilterInfo(int count) => UpdateFilterInfo(count, FilterInput.IsKeyboardFocusWithin);

    private void UpdateFilterInfo(int count, bool editing)
    {
        FilterPlaceholder.Visibility = FilterInput.Text.Length == 0 && !editing ? Visibility.Visible : Visibility.Collapsed;
        FilterKey.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        FilterInfo.Text = editing ? (_filterText.Length > 0 ? $"{count} 件・" : "") + "Enter で一覧へ・Esc で解除"
            : _filterText.Length > 0 ? $"{count} 件・Esc で解除"
            : "";
    }

    /// <summary>絞り込みの欄にいるときのキー。文字は欄に任せる（日本語入力の変換中のキーも）。</summary>
    private void OnFilterKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                FilterInput.Text = "";
                FocusList();
                break;
            case Key.Enter or Key.Down or Key.Tab:
                FocusList();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// 一覧（ウィンドウ）でキーを受ける。ウィンドウは最後にフォーカスのあった欄（論理フォーカス）へ
    /// フォーカスを渡し直すので、先にそれを消しておく（でないと絞り込みの欄に戻ってしまう）。
    /// </summary>
    private void FocusList()
    {
        FocusManager.SetFocusedElement(this, null);
        Keyboard.Focus(this);
    }

    // ---------- 列の中で並べ替える（Shift+↑↓） ----------

    /// <summary>同じ列の、今見えているタスクの中で1つ上（-1）か下（+1）へ動かす。</summary>
    private void MoveWithin(TaskItem task, int delta)
    {
        if (task.IsCompleted) return;
        _selectedId = task.Id;
        Try(() => _service.MoveOpen(task.Id, delta, t => t.Slot == task.Slot && (_filterGoal is null || t.GoalId == _filterGoal) && Matches(t)));
    }

    // ---------- メモのリンク（O） ----------

    /// <summary>メモのリンクを開く。1つならすぐ確認へ、いくつもあれば選ばせる。</summary>
    internal void OpenLinks(TaskItem task)
    {
        var links = MemoLinks.Extract(task.Memo);
        if (links.Count == 0)
        {
            ShowStatus("メモに開けるリンク（URL・ファイル・フォルダ）はありません");
            return;
        }
        if (links.Count == 1)
        {
            LinkOpener.Open(DialogOwner(), links[0]);
            return;
        }
        if (!IsVisible)
        {
            // 選ぶ窓は見渡す画面にしかないので、小窓ではメモのリンクをクリックしてもらう
            ShowStatus($"リンクが {links.Count} 個あります。メモの中のリンクをクリックしてください");
            return;
        }
        OpenPicker(PickKind.Link, task);
    }

    // ---------- 設定（C） ----------

    private void EditSettings()
    {
        var shown = _config.Clone();
        shown.DataDirectory = _savedDataDirectory;
        new SettingsWindow(shown, _configPath, (edited, owner) => ApplySettings(shown, edited, owner)) { Owner = DialogOwner() }.ShowDialog();
    }

    /// <summary>確かめた設定を保存して、すぐ効くものは効かせる。保存しなかったら false（窓を閉じない）。</summary>
    private bool ApplySettings(AppConfig shown, AppConfig edited, Window owner)
    {
        var dataChanged = !SamePath(edited.DataDirectoryPath, shown.DataDirectoryPath);
        if (dataChanged && !ConfirmDataDirectory(edited.DataDirectoryPath, owner)) return false;
        try
        {
            edited.Save(_configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, $"設定を保存できませんでした: {ex.Message}", "設定", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        // データのフォルダは次の起動から。ほかはすぐに効く
        _savedDataDirectory = edited.DataDirectory;
        _config.ReportDirectory = edited.ReportDirectory;
        _config.DayBoundary = edited.DayBoundary;
        _config.ForgottenTimerWarningHours = edited.ForgottenTimerWarningHours;
        _config.ArchiveAfterDays = edited.ArchiveAfterDays;
        _config.DailyCapacityHours = edited.DailyCapacityHours;
        if (edited.DayBoundaryTime != _service.Calendar.Boundary)
        {
            _service.Calendar = new BusinessDayCalendar(edited.DayBoundaryTime);
            _day = _service.Today;
        }
        Refresh();
        ShowStatus(dataChanged ? "設定を保存しました（データのフォルダは次の起動から）" : "設定を保存しました");
        return true;
    }

    private bool ConfirmDataDirectory(string newDirectory, Window owner)
    {
        var next = new TaskStore(newDirectory);
        var what = File.Exists(next.DataPath)
            ? "そのフォルダの tasks.json を使います。"
            : "そのフォルダにはまだデータがないので、空の状態から始まります。\n" +
              $"今のデータを使い続けるなら、終了してから\n  {_store.DataPath}\nをそのフォルダにコピーしてください。";
        return MessageBox.Show(owner, $"次の起動から\n  {newDirectory}\nを使います。今のデータは移しません。\n{what}", "データのフォルダを変える",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    // ---------- 操作 ----------

    /// <summary>入力の間違いなど、想定しているエラーは下の欄に出して続ける。</summary>
    internal void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ShowStatus(ex.Message);
        }
    }

    internal void ToggleTimer(TaskItem task) => Try(() => _service.Toggle(task.Id));

    private void ToggleDone(TaskItem task) => Try(() =>
    {
        if (task.IsCompleted)
        {
            _service.Uncomplete(task.Id);
            Select(task.Id);
            return;
        }
        var next = _selectedId == task.Id ? NeighborOf(task.Id) : _selectedId;
        _selectedId = next;
        _service.Complete(task.Id);
    });

    private void MoveTo(TaskItem task, PlanSlot slot)
    {
        if (task.IsCompleted) return;
        _selectedId = task.Id;
        Try(() => _service.SetSlot(task.Id, slot));
    }

    private void MoveBy(TaskItem task, int delta)
    {
        var i = Array.IndexOf(Slots, task.Slot) + delta;
        if (i >= 0 && i < Slots.Length) MoveTo(task, Slots[i]);
    }

    private void Delete(TaskItem task)
    {
        var answer = MessageBox.Show(this, $"「{task.Title}」を削除しますか？\n作業記録も消えます。", "削除",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        _selectedId = NeighborOf(task.Id);
        Try(() => _service.Delete(task.Id));
    }

    /// <summary>古い完了タスクをアーカイブに移す（<see cref="TaskArchive"/>）。件数を見せて確認し、先にバックアップを取る。</summary>
    private void ArchiveOld()
    {
        var days = _config.ArchiveAfterDays;
        var plan = TaskArchive.Plan(_service, days);
        if (plan.Count == 0)
        {
            ShowStatus($"アーカイブに移すものはありません（完了してから {days} 日以上触っていないタスクを移します）");
            return;
        }
        var files = string.Join("\n", plan.Select(p => $"  {Path.GetFileName(_store.ArchivePath(p.Year))}  {p.Count} 件"));
        var message =
            $"完了してから {days} 日以上触っていないタスク {plan.Sum(p => p.Count)} 件を、\n" +
            $"{_store.ArchiveDirectory} に移しますか？\n\n{files}\n\n" +
            "プロジェクト・作業分類の候補と、まとまりの進み具合の数から外れます（まとまりの名前は残ります）。\n" +
            "過去の日報・週報・月報には今までどおり入ります。\n" +
            "移す前に tasks.json のバックアップを取ります。戻す機能はありません。";
        var answer = MessageBox.Show(DialogOwner(), message, "古い完了タスクをアーカイブ",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            _store.Backup(_service.Now);
            var moved = TaskArchive.Archive(_service, _store, days); // tasks.json は Changed で保存される
            // tasks.json の保存に失敗しても、アーカイブと両方に残るだけ（tasks.json のほうが使われる）。成功の知らせで隠さない
            ShowStatus(_saveFailed
                ? $"{moved} 件をアーカイブに書きましたが、tasks.json を保存できませんでした（次に保存できたときに外れます）"
                : $"{moved} 件をアーカイブに移しました: {_store.ArchiveDirectory}");
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(DialogOwner(), $"アーカイブできませんでした（何も移していません）:\n{ex.Message}", "アーカイブ",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>その日のふり返り（課題・学び・所感）を窓で書かせる。キャンセルなら null。</summary>
    private DayNotes? AskNotes(DateOnly day, string okLabel)
    {
        var window = new NotesWindow("ふり返り", BusinessDayCalendar.Key(day), _service.GetNotes(day), okLabel) { Owner = DialogOwner() };
        return window.ShowDialog() == true ? window.Result : null;
    }

    /// <summary>過去の業務日を選ばせる（最初は前の日）。キャンセルなら null。</summary>
    private DateOnly? AskPastDay(string heading)
    {
        var today = _service.Today;
        var window = new DayPickWindow(heading, _service, from => TaskArchive.ViewFrom(_service, _store, from),
            _config.ReportDirectoryPath, today.AddDays(-1)) { Owner = DialogOwner() };
        return window.ShowDialog() == true ? window.Result : null;
    }

    /// <summary>知らせに出す日の名前: 今日なら空、ほかは「12/5 の」（年が違えば「2025/12/5 の」）。</summary>
    private string DayLabel(DateOnly day)
    {
        var today = _service.Today;
        if (day == today) return "";
        return day.Year == today.Year ? $"{day.Month}/{day.Day} の" : $"{day.Year}/{day.Month}/{day.Day} の";
    }

    private void EditNotes(DateOnly day)
    {
        if (AskNotes(day, "保存") is not { } notes) return;
        _service.SetNotes(day, notes);
        ShowStatus($"{DayLabel(day)}ふり返りを保存しました");
    }

    private void EditPastNotes()
    {
        if (AskPastDay("ふり返りを書く日") is { } day) EditNotes(day);
    }

    private void PastReport()
    {
        if (AskPastDay("日報を書き出す日") is { } day) Report(day);
    }

    /// <summary>
    /// ふり返りを書かせてから、その日の日報を書き出してクリップボードにコピーする。
    /// 今日なら明日の予定を今日の列に残っているタスクにする。過去の日は、その日に決めた明日の予定をそのまま使う
    /// （今の列はその日の続きとは限らないので変えない）。
    /// </summary>
    private void Report(DateOnly day)
    {
        // 古い日はアーカイブを読み足す。読めなければ、書かせる前に知らせてやめる（足りない内容で出さないように）
        TaskService view;
        try
        {
            view = TaskArchive.ViewFrom(_service, _store, day);
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            ShowStatus($"アーカイブを読めないので日報を出せません: {ex.Message}");
            return;
        }

        if (AskNotes(day, "日報を書き出す") is not { } notes) return;
        var isToday = day == _service.Today;
        var previousTomorrow = _service.GetDay(day)?.TomorrowTaskIds?.ToList();
        // 日ごとの記録は view と同じものを指すので、ここで書けば日報に載る
        _service.SetNotes(day, notes);
        // 明日の予定 = 今日の列に残っているタスク
        if (isToday) _service.SetTomorrow(day, _service.OpenIn(PlanSlot.Today).Select(t => t.Id));
        var markdown = ReportGenerator.Generate(view, day);

        string? path = null;
        try
        {
            path = ReportWriter.Write(_config.ReportDirectoryPath, day, markdown);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"{DayLabel(day)}日報を保存できませんでした: {ex.Message}");
        }

        var copied = false;
        try
        {
            Clipboard.SetText(markdown);
            copied = true;
        }
        catch (ExternalException)
        {
        }

        if (path is not null)
            ShowStatus($"{DayLabel(day)}日報を書き出しました{(copied ? "（コピー済み）" : "")}: {path}");
        else if (copied)
            ShowStatus($"{DayLabel(day)}日報をクリップボードにコピーしました（ファイルには保存できませんでした）");
        else if (isToday)
        {
            // ファイルにもクリップボードにも出せなかったなら日報は出ていないので、選んだ予定は元に戻す。
            // 書いたふり返りは捨てない（もう一度 R を押せば、そのまま出せる）
            _service.SetTomorrow(day, previousTomorrow);
        }
    }

    // ---------- 週報・月報（W） ----------

    private void PeriodReport()
    {
        var window = new PeriodReportWindow(from => TaskArchive.ViewFrom(_service, _store, from), _config.ReportDirectoryPath,
            _service.Today, PeriodKind.Week) { Owner = DialogOwner() };
        if (window.ShowDialog() == true && window.Message is { } message) ShowStatus(message);
    }

    // ---------- カレンダーから取り込む（I / .ics・.zip のドロップ） ----------

    /// <summary>何日先までの予定を出すか（今日を含む）。</summary>
    private const int ImportDays = 7;

    private void PickCalendarFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "カレンダーのファイルを選ぶ（Google カレンダーのエクスポートなど）",
            Filter = "iCalendar（*.ics, *.zip）|*.ics;*.zip|すべてのファイル|*.*",
        };
        if (dialog.ShowDialog(DialogOwner()) == true) ImportCalendar(dialog.FileName);
    }

    private static string? CalendarFileIn(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(f => f.EndsWith(".ics", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = CalendarFileIn(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        // ドロップの中で窓を出すと、閉じるまでドラッグ元（エクスプローラー）が固まるので、ドロップを終えてから出す
        if (CalendarFileIn(e) is { } path) Dispatcher.BeginInvoke(() => ImportCalendar(path));
    }

    private void ImportCalendar(string path)
    {
        var from = _service.Calendar.StartOf(_service.Today, _service.Now.Offset);
        IReadOnlyList<CalendarEvent> events;
        try
        {
            events = ICalendar.ReadFile(path, from, from.AddDays(ImportDays), TimeZoneInfo.Local);
        }
        // ArgumentException: 範囲外の日付などで壊れたファイル
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            ShowStatus($"カレンダーを読めませんでした: {ex.Message}");
            return;
        }
        var window = new ImportWindow(_service, Path.GetFileName(path), events) { Owner = DialogOwner() };
        if (window.ShowDialog() == true) ShowStatus($"カレンダーから {window.ImportedCount}件を取り込みました");
    }

    /// <summary>止め忘れ: 長く動いたままのタイマーがあれば、止めた時刻を聞く。</summary>
    private void CheckForgottenTimer()
    {
        if (_service.Running is not { } r) return;
        if (_service.Now - r.Log.Start < _config.ForgottenTimerWarning) return;
        AskStopAt(forgotten: true);
    }

    // ---------- 作業時間（T: 作業記録を直す / Shift+Space: 時刻を指定して開始・止める） ----------

    /// <summary>窓の持ち主: 見渡す画面が出ていればそれ、フォーカス中なら小窓。</summary>
    private Window DialogOwner() => IsVisible ? this : _focus is { IsVisible: true } f ? f : this;

    internal void EditWorkLogs(TaskItem task)
    {
        if (!task.IsCompleted) _selectedId = task.Id;
        new WorkLogWindow(_service, task) { Owner = DialogOwner() }.ShowDialog();
    }

    /// <summary>計測中のタスクなら止める時刻を、そうでなければ始めた時刻を聞く。</summary>
    internal void StartOrStopAt(TaskItem task)
    {
        if (task.IsRunning) AskStopAt(forgotten: false);
        else AskStartAt(task);
    }

    private void Ask(TimeAsk ask) => new TimeAskWindow(ask, () => _service.Now) { Owner = DialogOwner() }.ShowDialog();

    /// <summary>時刻の入力欄に入れる形。今日なら時刻だけ。</summary>
    private static string TimeInput(DateTimeOffset at, DateTimeOffset now) =>
        at.ToString(at.Date == now.Date ? "HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Ago(DateTimeOffset at, DateTimeOffset now) =>
        now - at < TimeSpan.FromMinutes(1) ? "今" : Estimate.Format((int)(now - at).TotalMinutes) + "前";

    private void AskStartAt(TaskItem task)
    {
        if (task.IsCompleted) return;
        _selectedId = task.Id;
        var now = _service.Now;
        var choices = new List<TimeChoice>();
        if (_service.LatestEnd(_service.Running?.Log) is { } le && le.At < now && now - le.At <= TimeSpan.FromHours(12))
            choices.Add(new($"前の作業の終わり {le.At:HH:mm}", TimeInput(le.At, now)));
        choices.AddRange([new("5分前", "-5"), new("15分前", "-15"), new("30分前", "-30"), new("1時間前", "-60")]);
        var other = _service.Running is { } r && r.Task != task ? r.Task : null;
        Ask(new TimeAsk(
            "さかのぼって開始",
            "何時から始めましたか？",
            $"「{task.Title}」" + (other is null ? "" : $"\n計測中の「{other.Title}」は、この時刻で止まります。"),
            "開始時刻",
            choices[0].Text,
            choices,
            at => $"{at:M/d HH:mm} から計測する（{Ago(at, _service.Now)}）",
            at => _service.StartAt(task.Id, at),
            "この時刻から開始"));
    }

    private void AskStopAt(bool forgotten)
    {
        if (_service.Running is not { } r) return;
        var now = _service.Now;
        var start = r.Log.Start;
        var byEstimate = start + TimeSpan.FromMinutes(r.Task.EstimateMinutes ?? Estimate.Default);
        var choices = new List<TimeChoice> { new($"今 {now:HH:mm}", TimeInput(now, now)) };
        if (byEstimate < now) choices.Add(new($"見積もりの分 {byEstimate:HH:mm}", TimeInput(byEstimate, now)));
        choices.AddRange([new("5分前", "-5"), new("15分前", "-15"), new("30分前", "-30")]);
        Ask(new TimeAsk(
            forgotten ? "止め忘れ" : "時刻を指定して止める",
            forgotten ? "止め忘れていませんか？" : "何時に止めましたか？",
            forgotten
                ? $"「{r.Task.Title}」のタイマーが {Estimate.Format((int)(now - start).TotalMinutes)} 動いています（{start:M/d HH:mm} から）。止めた時刻を入れてください。"
                : $"「{r.Task.Title}」を {start:M/d HH:mm} から計測中",
            "終了時刻",
            TimeInput(forgotten && byEstimate < now ? byEstimate : now, now),
            choices,
            at => at <= start ? "開始より前の時刻です" : $"{at:M/d HH:mm} で止める（計測 {Estimate.Format((int)(at - start).TotalMinutes)}）",
            at => _service.StopAt(at),
            "この時刻で止める",
            forgotten ? "このまま続ける" : "キャンセル"));
    }

    // ---------- ほかのウィンドウ ----------

    internal void OpenCapture(CaptureMode mode, TaskItem? target = null, bool fromHotKey = false)
    {
        if (_capture is not null)
        {
            _capture.Activate();
            return;
        }
        var defaultSlot = mode == CaptureMode.Add ? PlanSlot.Today : target?.Slot ?? PlanSlot.Today;
        var window = new CaptureWindow(_service, mode, target, defaultSlot);
        Window? owner = fromHotKey ? null : IsVisible ? this : _focus is { IsVisible: true } ? _focus : null;
        if (owner is not null)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            window.Topmost = true;
        }
        window.Committed += created =>
        {
            if (created.Count > 0 && !created[0].IsCompleted) Select(created[0].Id);
            Refresh();
        };
        window.Closed += (_, _) =>
        {
            _capture = null;
            owner?.Activate();
        };
        _capture = window;
        window.Show();
        window.Activate();
    }

    internal void ShowFocus()
    {
        _focus ??= CreateFocus();
        _focus.Refresh();
        _focus.Show();
        _focus.Activate();
        Hide();
    }

    internal void ShowMain()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _focus?.Hide();
        Refresh();
    }

    private FocusWindow CreateFocus()
    {
        var w = new FocusWindow(this);
        w.Closing += (_, e) =>
        {
            if (_quitting) return;
            // 小窓を閉じたら見渡す画面に戻る（アプリは終わらない）
            e.Cancel = true;
            ShowMain();
        };
        return w;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _quitting = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _ticker.Stop();
        _service.Changed -= OnChanged;
        if (_hotKey && _source is not null) NativeMethods.UnregisterHotKey(_source.Handle, HotKeyId);
        _source?.RemoveHook(WndProc);
        _capture?.CloseWithoutAsking(); // 確かめて残すと、保存されない窓だけが残る
        _focus?.Close();
        base.OnClosed(e);
    }

    /// <summary>紙の色のタイトルバーと、どこからでも呼べる Ctrl+Alt+Space（さっと追加）。</summary>
    private void OnSourceInitialized()
    {
        NativeMethods.UsePaperTitleBar(this);
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _source?.AddHook(WndProc);
        if (_source is not null)
            _hotKey = NativeMethods.RegisterHotKey(_source.Handle, HotKeyId,
                NativeMethods.ModControl | NativeMethods.ModAlt | NativeMethods.ModNoRepeat, NativeMethods.VkSpace);
        if (!_hotKey)
            Dispatcher.BeginInvoke(() => ShowStatus("Ctrl+Alt+Space はほかのアプリが使っているため、どこからでも追加は使えません"));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmHotKey && wParam == HotKeyId)
        {
            OpenCapture(CaptureMode.Add, fromHotKey: true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    // ---------- キー ----------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Picker.Visibility == Visibility.Visible)
        {
            OnPickerKey(e);
            return;
        }
        if (FilterInput.IsKeyboardFocusWithin)
        {
            OnFilterKey(e);
            return;
        }
        var key = KeyRead.Of(e);
        if (Help.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape || KeyRead.IsHelp(key)) Help.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
        e.Handled = HandleKey(key);
    }

    private static bool Shifted => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    private bool HandleKey(Key key)
    {
        var task = Selected();
        var digit = KeyRead.Digit(key);
        if (digit >= 1 && digit <= Slots.Length)
        {
            if (task is not null) MoveTo(task, Slots[digit - 1]);
            return true;
        }
        if (digit == 0)
        {
            _service.Stop();
            return true;
        }
        if (KeyRead.IsPlus(key) || KeyRead.IsMinus(key))
        {
            if (task is not null) Try(() => _service.BumpEstimate(task.Id, KeyRead.IsPlus(key) ? 1 : -1));
            return true;
        }
        if (KeyRead.IsFilter(key, Shifted))
        {
            FocusFilter();
            return true;
        }
        if (KeyRead.IsHelp(key))
        {
            Help.Visibility = Visibility.Visible;
            return true;
        }

        switch (key)
        {
            case Key.A: OpenCapture(CaptureMode.Add); break;
            case Key.F: ShowFocus(); break;
            case Key.G: CycleGoal(); break;
            case Key.R when Shifted: PastReport(); break;
            case Key.R: Report(_service.Today); break;
            case Key.N when Shifted: EditPastNotes(); break;
            case Key.N: EditNotes(_service.Today); break;
            case Key.W: PeriodReport(); break;
            case Key.I: PickCalendarFile(); break;
            case Key.C: EditSettings(); break;
            case Key.Escape when _filterText.Length > 0: FilterInput.Text = ""; break;
            case Key.Escape when _filterGoal is not null: SetFilter(null); break;
            case Key.Up or Key.K when Shifted && task is not null: MoveWithin(task, -1); break;
            case Key.Down or Key.J when Shifted && task is not null: MoveWithin(task, 1); break;
            case Key.Up or Key.K: MoveSelection(0, -1); break;
            case Key.Down or Key.J: MoveSelection(0, 1); break;
            case Key.Left or Key.H: MoveSelection(-1, 0); break;
            case Key.Right or Key.L: MoveSelection(1, 0); break;
            case Key.Space when task is not null && (Keyboard.Modifiers & ModifierKeys.Shift) != 0: StartOrStopAt(task); break;
            case Key.Space when task is not null: ToggleTimer(task); break;
            case Key.T when task is not null: EditWorkLogs(task); break;
            case Key.D when task is not null: ToggleDone(task); break;
            case Key.S when task is not null: OpenCapture(CaptureMode.Split, task); break;
            case Key.M when task is not null: OpenPicker(PickKind.Goal, task); break;
            case Key.P when task is not null: OpenPicker(PickKind.Project, task); break;
            case Key.O when task is not null: OpenLinks(task); break;
            case Key.E or Key.Enter when task is not null: OpenCapture(CaptureMode.Edit, task); break;
            case Key.X when Shifted: ArchiveOld(); break;
            case Key.Delete or Key.X when task is not null: Delete(task); break;
            case Key.Space or Key.T or Key.D or Key.S or Key.M or Key.P or Key.O or Key.E or Key.Enter or Key.Delete or Key.X: break;
            default: return false;
        }
        return true;
    }

    // ---------- 付け替え（M: まとまり / P: プロジェクト） ----------

    private enum PickKind
    {
        Goal,
        Project,
        /// <summary>メモのリンクを選んで開く。</summary>
        Link,
    }

    private PickKind _pickKind;
    private TaskItem? _pickTask;
    private List<PickerItemVm> _pickItems = [];
    private int _pickIndex;

    private void OpenPicker(PickKind kind, TaskItem task)
    {
        if (task.IsCompleted) return;
        _pickKind = kind;
        _pickTask = task;
        PickerTitle.Text = kind switch
        {
            PickKind.Goal => "まとまりを付け替える",
            PickKind.Project => "プロジェクトを付け替える",
            _ => "メモのリンクを開く",
        };
        PickerTask.Text = task.Title;
        PickerHint.Text = kind switch
        {
            PickKind.Goal => "打って絞り込み。ない名前なら新しく作る",
            PickKind.Project => "打って絞り込み。「プロジェクト/作業分類」とも書ける。ない名前なら新しく作る",
            _ => "打って絞り込み。開く前に行き先を確かめます",
        };
        PickerInput.Text = "";
        Picker.Visibility = Visibility.Visible;
        UpdatePicker();
        PickerInput.Focus();
    }

    private void ClosePicker()
    {
        Picker.Visibility = Visibility.Collapsed;
        _pickTask = null;
        Keyboard.Focus(this);
    }

    private void UpdatePicker()
    {
        if (_pickTask is not { } task) return;
        var typed = PickerInput.Text.Trim();
        if (_pickKind == PickKind.Link)
        {
            ShowPickItems(MemoLinks.Extract(task.Memo)
                .Where(l => l.Text.Contains(typed, StringComparison.OrdinalIgnoreCase))
                .Select(l => new PickerItemVm
                {
                    Value = l.Target,
                    Label = l.Text,
                    Detail = l.Kind == MemoLinks.Kind.Url ? MemoLinks.HostOf(l.Target) : "ファイル・フォルダ",
                })
                .ToList());
            return;
        }
        var goal = _pickKind == PickKind.Goal;
        var names = goal ? _service.GoalNamesForSuggest() : _service.ProjectLabelsForSuggest();
        var current = goal ? _service.FindGoal(task.GoalId)?.Name : task.ProjectLabel;

        var items = NameSuggest.Filter(names, typed, 10).Select(n => PickItem(n, n == current)).ToList();
        if (typed.Length > 0 && !names.Contains(typed, StringComparer.Ordinal))
        {
            var similar = NameSuggest.Similar(names, typed);
            items.Add(new PickerItemVm
            {
                Value = typed,
                Label = "新しく作る: " + typed,
                Detail = similar is null ? "" : $"「{similar}」に似ています",
                IsWarn = similar is not null,
            });
        }
        if (typed.Length == 0 && current is not null)
            items.Add(new PickerItemVm { Value = null, Label = goal ? "まとまりから外す" : "プロジェクトを外す" });
        ShowPickItems(items);
    }

    private void ShowPickItems(List<PickerItemVm> items)
    {
        _pickItems = items;
        _pickIndex = 0;
        if (items.Count > 0) items[0].IsSelected = true;
        PickerList.ItemsSource = items;
        PickerEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private PickerItemVm PickItem(string name, bool isCurrent)
    {
        if (_pickKind == PickKind.Goal && _service.Data.Goals.Find(g => g.Name == name) is { } g)
        {
            var open = _service.Data.Tasks.Count(t => t.GoalId == g.Id && !t.IsCompleted);
            var (_, total, remaining) = _service.GoalProgress(g.Id);
            return new PickerItemVm
            {
                Value = name,
                Label = name,
                Color = GoalPalette.Brush(GoalPalette.Of(_service, g.Id)),
                Detail = (isCurrent ? "今のまとまり・" : "") + (open > 0 ? $"残り {Estimate.Format(remaining)}・{open}件" : $"すべて完了・{total}件"),
            };
        }
        var count = _service.Data.Tasks.Count(t => t.ProjectLabel == name && !t.IsCompleted);
        return new PickerItemVm
        {
            Value = name,
            Label = name,
            Detail = (isCurrent ? "今のプロジェクト・" : "") + $"未完了 {count}件",
        };
    }

    private void ApplyPick(PickerItemVm item)
    {
        if (_pickTask is not { } task) return;
        var kind = _pickKind;
        ClosePicker();
        _selectedId = task.Id;
        if (kind == PickKind.Link)
        {
            if (MemoLinks.Extract(task.Memo).FirstOrDefault(l => l.Target == item.Value) is { } link) LinkOpener.Open(this, link);
            return;
        }
        Try(() =>
        {
            if (kind == PickKind.Goal) _service.SetGoal(task.Id, item.Value);
            else _service.SetProject(task.Id, item.Value);
        });
    }

    /// <summary>付け替えの窓が開いているときのキー。文字は入力欄に任せる（日本語入力の変換中のキーも）。</summary>
    private void OnPickerKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                ClosePicker();
                break;
            case Key.Down when _pickItems.Count > 0:
                MovePick(1);
                break;
            case Key.Up when _pickItems.Count > 0:
                MovePick(-1);
                break;
            case Key.Enter or Key.Tab when _pickItems.Count > 0:
                ApplyPick(_pickItems[_pickIndex]);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void MovePick(int delta)
    {
        _pickItems[_pickIndex].IsSelected = false;
        _pickIndex = (_pickIndex + delta + _pickItems.Count) % _pickItems.Count;
        _pickItems[_pickIndex].IsSelected = true;
    }

    private void OnPickerTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdatePicker();

    private void OnPickerItemClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PickerItemVm item) ApplyPick(item);
        e.Handled = true;
    }

    private void OnPickerBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Picker) ClosePicker();
    }

    private void OnChipClick(object sender, MouseButtonEventArgs e)
    {
        if (TaskOf(sender) is { IsCompleted: false } t)
        {
            Select(t.Id);
            OpenPicker(PickKind.Goal, t);
            e.Handled = true;
        }
    }

    private void OnProjectClick(object sender, MouseButtonEventArgs e)
    {
        if (TaskOf(sender) is { IsCompleted: false } t)
        {
            Select(t.Id);
            OpenPicker(PickKind.Project, t);
            e.Handled = true;
        }
    }

    // ---------- マウス ----------

    private static TaskItem? TaskOf(object sender) => (sender as FrameworkElement)?.DataContext is TaskRowVm vm ? vm.Task : null;

    private void OnRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TaskOf(sender) is { IsCompleted: false } t) Select(t.Id);
        if (e.ClickCount == 2 && TaskOf(sender) is { } edit)
        {
            // 完了したタスクは書き直せないので、作業記録を開く
            if (edit.IsCompleted) EditWorkLogs(edit);
            else OpenCapture(CaptureMode.Edit, edit);
        }
        FocusList();
    }

    private void OnToggleDone(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) ToggleDone(t);
    }

    private void OnToggleTimer(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        Select(t.Id);
        ToggleTimer(t);
    }

    private void OnMoveLeft(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) MoveBy(t, -1);
    }

    private void OnMoveRight(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) MoveBy(t, 1);
    }

    private void OnSplit(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) OpenCapture(CaptureMode.Split, t);
    }

    private void OnGoalClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GoalVm g)
            SetFilter(g.Id is { } id && _filterGoal != id ? id : null);
    }

    private void OnAdd(object sender, RoutedEventArgs e) => OpenCapture(CaptureMode.Add);

    private void OnReport(object sender, RoutedEventArgs e) => Report(_service.Today);

    private void OnPeriodReport(object sender, RoutedEventArgs e) => PeriodReport();

    private void OnStop(object sender, RoutedEventArgs e) => _service.Stop();

    private void OnStopAt(object sender, RoutedEventArgs e) => AskStopAt(forgotten: false);

    private void OnShowFocus(object sender, RoutedEventArgs e) => ShowFocus();

    private void OnSettings(object sender, RoutedEventArgs e) => EditSettings();

    private void OnHelp(object sender, RoutedEventArgs e) =>
        Help.Visibility = Help.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void OnHelpBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Help) Help.Visibility = Visibility.Collapsed;
    }
}
