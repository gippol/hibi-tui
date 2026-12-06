using System.ComponentModel;
using System.IO;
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
    private int _modalDepth; // モーダルダイアログや確認メッセージの表示中か
    private readonly AwayTracker _away = new();
    private AwayReturn? _pendingAway;
    private bool _systemEventsRegistered;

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
        _service.GoalsMerged += OnGoalsMerged;
        if (Application.Current is { } app) app.SessionEnding += OnSessionEnding;
        SourceInitialized += (_, _) => OnSourceInitialized();
        Loaded += (_, _) =>
        {
            _service.RunRepeats();
            Refresh();
            RegisterSystemEvents();
            _away.OnHeartbeat(_service.Now, _service.Running, _config.AwayWarning);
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
        if (_filterGoal is not null && _service.FindGoal(_filterGoal) is null) _filterGoal = null;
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
                // 繰り返しの回は数えないので、繰り返しのタスクしかないまとまりは 0 件になる
                ProgressText = total == 0 ? "繰り返しのみ" : $"{done}/{total} 完了",
                RemainingText = total == 0 ? "" : "残り " + Estimate.Format(remaining),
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
        if (SyncBusinessDay())
        {
            CheckAwayHeartbeat();
            return;
        }
        foreach (var r in _rows) r.Tick(_service);
        UpdateRunBar();
        _focus?.Tick();
        CheckAwayHeartbeat();
    }

    /// <summary>業務日が変わっていれば更新して描き直す。変わったとき true。</summary>
    private bool SyncBusinessDay()
    {
        if (_service.Today == _day) return false;
        _day = _service.Today;
        _service.RunRepeats(); // 出したり持ち越したりしたら OnChanged でも描き直されるが、何もなくても日付は描き直す
        Refresh();
        return true;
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

    private void ManageGoals(Guid? renameGoalId = null, Guid? mergeGoalId = null) =>
        ShowModal(new GoalsWindow(_service, renameGoalId, mergeGoalId) { Owner = DialogOwner() });

    private void OnGoalsMerged(IReadOnlyCollection<Guid> removedIds, Guid targetId)
    {
        if (_filterGoal is { } current && removedIds.Contains(current))
            _filterGoal = targetId;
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
        var repeatNote = _service.RepeatOf(task) is null ? "" : "\n繰り返しは続きます（止めるには、書き直すで * を消します）。";
        var answer = RunModal(() => MessageBox.Show(this, $"「{task.Title}」を削除しますか？\n作業記録も消えます。{repeatNote}", "削除",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No));
        if (answer != MessageBoxResult.Yes) return;
        _selectedId = NeighborOf(task.Id);
        Try(() => _service.Delete(task.Id));
    }

    /// <summary>窓の持ち主: 見渡す画面が出ていればそれ、フォーカス中なら小窓。</summary>
    private Window DialogOwner() => IsVisible ? this : _focus is { IsVisible: true } f ? f : this;

    /// <summary>モーダルダイアログ・確認メッセージ・付け替えオーバーレイの表示中か。</summary>
    private bool IsModalBusy => _modalDepth > 0 || ComponentDispatcher.IsThreadModal || Picker.Visibility == Visibility.Visible;

    internal bool? ShowModal(Window dialog) => RunModal(dialog.ShowDialog);

    internal T RunModal<T>(Func<T> action)
    {
        _modalDepth++;
        try
        {
            return action();
        }
        finally
        {
            _modalDepth--;
            if (_modalDepth == 0 && _pendingAway is not null && !_quitting)
                Dispatcher.BeginInvoke(FlushPendingAway);
        }
    }

    internal void RunModal(Action action) => RunModal(() =>
    {
        action();
        return 0;
    });

    // ---------- ほかのウィンドウ ----------

    internal void OpenCapture(CaptureMode mode, TaskItem? target = null, bool fromHotKey = false)
    {
        // 書き直す・分けるは特定タスクへの編集なのでモーダルで開き、裏での削除・完了による不整合を防ぐ
        if (mode != CaptureMode.Add)
        {
            if (target is null || target.IsCompleted) return;
            var modal = new CaptureWindow(_service, mode, target, target.Slot)
            {
                Owner = DialogOwner(),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            modal.Committed += OnCaptureCommitted;
            ShowModal(modal);
            return;
        }
        if (IsModalBusy) return;
        if (_capture is not null)
        {
            _capture.Activate();
            return;
        }
        var window = new CaptureWindow(_service, mode, target, PlanSlot.Today);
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
        window.Committed += OnCaptureCommitted;
        window.Closed += (_, _) =>
        {
            _capture = null;
            owner?.Activate();
        };
        _capture = window;
        window.Show();
        window.Activate();
    }

    private void OnCaptureCommitted(IReadOnlyList<TaskItem> created)
    {
        if (created.Count > 0 && !created[0].IsCompleted) Select(created[0].Id);
        Refresh();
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

    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e) => _quitting = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        _quitting = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _ticker.Stop();
        UnregisterSystemEvents();
        _service.Changed -= OnChanged;
        _service.GoalsMerged -= OnGoalsMerged;
        if (Application.Current is { } app) app.SessionEnding -= OnSessionEnding;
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
            if (!IsModalBusy) OpenCapture(CaptureMode.Add, fromHotKey: true);
            handled = true;
        }
        return IntPtr.Zero;
    }
}
