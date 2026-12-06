using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Hibi.Core;

namespace Hibi.Desktop;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>まとまりの色。作った順に割り当てる。</summary>
internal static class GoalPalette
{
    private static readonly Color[] Colors =
    [
        // 藍・緑青・江戸紫・焦茶・納戸・藍鼠（生成りの紙に載る濃い色）。
        // 朱（計測中・完了）と黄土（見積もり超過）は合図の色なので、まとまりには使わない
        Color.FromRgb(0x2B, 0x4C, 0x7E), Color.FromRgb(0x2F, 0x6B, 0x55), Color.FromRgb(0x6B, 0x3F, 0x7A),
        Color.FromRgb(0x6E, 0x45, 0x2C), Color.FromRgb(0x24, 0x60, 0x6F), Color.FromRgb(0x4E, 0x5A, 0x66),
    ];

    public static Color Of(TaskService service, Guid goalId)
    {
        var i = service.Data.Goals.FindIndex(g => g.Id == goalId);
        return Colors[Math.Max(0, i) % Colors.Length];
    }

    public static Color Next(TaskService service) => Colors[service.Data.Goals.Count % Colors.Length];

    public static SolidColorBrush Brush(Color c) => Frozen(new SolidColorBrush(c));

    /// <summary>チップの地（色を薄くしたもの）。</summary>
    public static SolidColorBrush Tint(Color c) => Frozen(new SolidColorBrush(Color.FromArgb(0x1A, c.R, c.G, c.B)));

    private static SolidColorBrush Frozen(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }
}

/// <summary>いくつもの画面で同じに出す文言。</summary>
internal static class Labels
{
    /// <summary>優先度の名前（高・普通・低）。</summary>
    public static string Priority(TaskPriority p) => p switch
    {
        TaskPriority.High => "高",
        TaskPriority.Low => "低",
        _ => "普通",
    };

    /// <summary>
    /// まとまりの残り（「残り 2h・3件」、すべて終わっていれば「すべて完了・5件」、繰り返しのタスクしかなければ「繰り返しのみ」）。
    /// 繰り返しの回は数えない（<see cref="TaskService.GoalProgress"/>）。
    /// </summary>
    public static string GoalRemaining(TaskService service, Guid goalId)
    {
        var (done, total, remaining) = service.GoalProgress(goalId);
        var open = total - done;
        return total == 0 ? "繰り返しのみ" : open > 0 ? $"残り {Estimate.Format(remaining)}・{open}件" : $"すべて完了・{total}件";
    }
}

/// <summary>一覧の1行。</summary>
public sealed class TaskRowVm(TaskItem task) : Observable
{
    private bool _isSelected;
    private bool _isRunning;
    private string _spentText = "";

    public TaskItem Task { get; } = task;
    public Guid Id => Task.Id;
    public string Title => Task.Title;
    public bool IsDone => Task.IsCompleted;
    public string EstimateText => Task.EstimateMinutes is { } e ? "~" + Estimate.Format(e) : "見積もりなし";
    public bool NoEstimate => Task.EstimateMinutes is null;

    public bool HasGoal { get; init; }
    public string GoalName { get; init; } = "";
    public Brush? ChipForeground { get; init; }
    public Brush? ChipBackground { get; init; }
    public bool HasProject => Task.Project is not null && !HasGoal;
    public string ProjectText => "#" + Task.ProjectLabel;
    public bool CanMoveLeft => PlanSlots.IndexOf(Task.Slot) > 0;
    public bool CanMoveRight => PlanSlots.IndexOf(Task.Slot) < PlanSlots.All.Count - 1;

    /// <summary>優先度の印。普通なら出さない。完了したタスクにも出さない。</summary>
    public string PriorityText => IsDone || Task.Priority == TaskPriority.Normal ? "" : Labels.Priority(Task.Priority);

    public bool HasPriority => PriorityText.Length > 0;
    public bool IsHighPriority => HasPriority && Task.Priority == TaskPriority.High;

    /// <summary>期限の印（<c>〆12/8</c>）。完了したタスクには出さない。</summary>
    public string DueText { get; init; } = "";
    public bool HasDue => DueText.Length > 0;
    public string DueTip { get; init; } = "";

    /// <summary>繰り返しの印（<c>↻ 毎日</c>）。完了したタスクには出さない。</summary>
    public string RepeatText { get; init; } = "";
    public bool HasRepeat => RepeatText.Length > 0;

    /// <summary>期限切れ（朱で出す）。</summary>
    public bool IsOverdue { get; init; }

    /// <summary>期限が今日か明日（黄土で出す）。</summary>
    public bool IsDueSoon { get; init; }

    public string? Memo => Task.Memo;
    public bool HasMemo => !IsDone && !string.IsNullOrWhiteSpace(Task.Memo);

    /// <summary>メモは選んでいる行だけ広げて出す。</summary>
    public bool ShowMemo => IsSelected && HasMemo;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            Set(ref _isSelected, value);
            Raise(nameof(ShowMemo));
        }
    }
    public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }
    public bool IsStopped => !IsRunning;
    public string SpentText { get => _spentText; private set => Set(ref _spentText, value); }

    /// <summary>計測中かどうかと、かかった時間を今の時刻で出し直す。</summary>
    public void Tick(TaskService service)
    {
        var running = Task.IsRunning;
        if (running != IsRunning)
        {
            IsRunning = running;
            Raise(nameof(IsStopped));
        }
        var spent = service.TotalDuration(Task);
        SpentText = spent >= TimeSpan.FromMinutes(1) && !Task.IsCompleted ? Estimate.Format((int)spent.TotalMinutes) + " 済" : "";
    }

    public static TaskRowVm Create(TaskService service, TaskItem task)
    {
        var goal = service.FindGoal(task.GoalId);
        var color = goal is null ? default : GoalPalette.Of(service, goal.Id);
        var today = service.Today;
        var due = task.Due is { } d && !task.IsCompleted ? d : (DateOnly?)null;
        var overdue = service.IsOverdue(task);
        var vm = new TaskRowVm(task)
        {
            DueText = due is { } dd ? "〆" + Hibi.Core.DueText.Label(dd, today) + (overdue ? " 切れ" : "") : "",
            DueTip = due is { } dt ? $"期限 {dt:yyyy-MM-dd}" + (overdue ? "（過ぎています）" : "") : "",
            IsOverdue = overdue,
            IsDueSoon = !overdue && due is { } ds && ds.DayNumber - today.DayNumber <= 1,
            RepeatText = !task.IsCompleted && service.RepeatOf(task) is { } rp ? "↻ " + rp.Pattern.Label : "",
            HasGoal = goal is not null,
            GoalName = goal?.Name ?? "",
            ChipForeground = goal is null ? null : GoalPalette.Brush(color),
            ChipBackground = goal is null ? null : GoalPalette.Tint(color),
        };
        vm.Tick(service);
        return vm;
    }
}

/// <summary>今日・今週・あとでの1列。</summary>
public sealed class ColumnVm
{
    public required PlanSlot Slot { get; init; }
    public required string Label { get; init; }
    public required IReadOnlyList<TaskRowVm> Tasks { get; init; }
    public required IReadOnlyList<TaskRowVm> Done { get; init; }
    public int Count => Tasks.Count;
    public string CountText => $"{Tasks.Count} 件";

    /// <summary>タスクがないときの文言（絞り込み中なら「当てはまるものがない」）。</summary>
    public string EmptyText { get; init; } = "ここにタスクはありません";
    public required string SumText { get; init; }
    public bool IsEmpty => Tasks.Count == 0;
    public bool HasDone => Done.Count > 0;
    public string DoneHeader => $"今日の完了 {Done.Count} 件";

    public bool IsToday => Slot == PlanSlot.Today;
    public double CapacityRatio { get; init; }
    public string CapacityText { get; init; } = "";
    public string CapacityLabel { get; init; } = "";
    public bool IsOver { get; init; }
}

/// <summary>まとまりのカード。Id が null なら「すべて」。</summary>
public sealed class GoalVm
{
    public Guid? Id { get; init; }
    public required string Name { get; init; }
    public bool IsAll => Id is null;
    public bool IsGoal => Id is not null;
    public bool IsSelected { get; init; }
    public Brush Color { get; init; } = Brushes.Transparent;
    public double Ratio { get; init; }
    public string ProgressText { get; init; } = "";
    public string RemainingText { get; init; } = "";
}

public sealed record KeyHint(IReadOnlyList<string> Keys, string Label);

public sealed record KeyGroup(string Name, IReadOnlyList<KeyHint> Keys);

/// <summary>さっと追加の読み取り結果の1行。</summary>
public sealed class PreviewVm
{
    public required string SlotLabel { get; init; }
    public required string Title { get; init; }
    public required string EstimateText { get; init; }
    public bool EstimateWarn { get; init; }
    public bool HasGoal { get; init; }
    public string GoalText { get; init; } = "";
    public Brush? ChipForeground { get; init; }
    public Brush? ChipBackground { get; init; }
    public bool HasProject { get; init; }
    public string ProjectText { get; init; } = "";
    public string RepeatText { get; init; } = "";
    public bool HasRepeat => RepeatText.Length > 0;
    public string Error { get; init; } = "";
    public bool HasError => Error.Length > 0;
    public IReadOnlyList<NameFixVm> Fixes { get; init; } = [];
}

/// <summary>
/// 書き違いらしい名前の直し方（<see cref="LineIndex"/> 行目の名前を <see cref="NewName"/> に）。
/// NewName が null なら知らせるだけで、直す候補はない。<see cref="OldWord"/> は置き換える対象の語（不明な @言葉 用）。
/// </summary>
public sealed record NameFixVm(int LineIndex, NameKind Kind, string? NewName, string Message, string? OldWord = null)
{
    public bool CanFix => NewName is not null;
}

/// <summary>付け替えの候補。Value が null なら外す。</summary>
public sealed class PickerItemVm : Observable
{
    private bool _isSelected;

    public string? Value { get; init; }
    public required string Label { get; init; }
    public string Detail { get; init; } = "";
    public bool IsWarn { get; init; }
    public Brush? Color { get; init; }
    public bool HasColor => Color is not null;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

/// <summary>入れる先の切り替えボタン。</summary>
public sealed record SlotOptionVm(PlanSlot Slot, string Label, bool IsSelected, string Shortcut);

/// <summary>優先度の切り替えボタン（書き直す窓）。</summary>
public sealed record PriorityOptionVm(TaskPriority Priority, string Label, bool IsSelected, string Shortcut);

/// <summary>名前の候補の1つ。</summary>
public sealed class SuggestVm : Observable
{
    private bool _isSelected;

    public required string Name { get; init; }
    public string Detail { get; init; } = "";
    public Brush? Color { get; init; }
    public bool HasColor => Color is not null;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

/// <summary>作業記録の編集の1行。日付・開始・終了を書き換えると <see cref="Edited"/>。</summary>
public sealed class WorkLogRowVm : Observable
{
    private string _date = "";
    private string _start = "";
    private string _end = "";
    private string _info = "";
    private bool _isError;
    private bool _focusMe;

    public event Action? Edited;

    /// <summary>開いたときにあった元の記録（新しく足した行は null）。</summary>
    internal WorkLog? Original { get; init; }

    /// <summary>開いたときの3つの欄の文字。変わっていなければ <see cref="Original"/> をそのまま使う。</summary>
    internal (string Date, string Start, string End) Initial { get; init; }

    internal bool IsUntouched =>
        Original is not null && _date == Initial.Date && _start == Initial.Start && _end == Initial.End;

    public string Date { get => _date; set => Edit(ref _date, value); }
    public string Start { get => _start; set => Edit(ref _start, value); }

    public string End
    {
        get => _end;
        set
        {
            Edit(ref _end, value);
            Raise(nameof(IsOpen));
        }
    }

    /// <summary>終了が空（計測中）。</summary>
    public bool IsOpen => string.IsNullOrWhiteSpace(_end);

    /// <summary>この行の長さ、または読めない理由。</summary>
    public string Info { get => _info; set => Set(ref _info, value); }

    public bool IsError { get => _isError; set => Set(ref _isError, value); }

    public bool FocusMe { get => _focusMe; set => Set(ref _focusMe, value); }

    private void Edit(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        Raise(name);
        Edited?.Invoke();
    }
}

/// <summary>時刻を聞く窓の、すぐ入れられる候補。</summary>
public sealed record TimeChoice(string Label, string Text);

/// <summary>まとまりの整理の1行。</summary>
public sealed class GoalManageRowVm : Observable
{
    private bool _isChecked;
    private bool _isEditing;
    private string _editName = "";

    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public Brush? Color { get; init; }
    public string Detail { get; init; } = "";
    public bool IsActive { get; init; }
    public int OpenCount { get; init; }
    public int DoneCount { get; init; }
    public int RepeatCount { get; init; }

    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value) return;
            _isEditing = value;
            Raise(nameof(IsEditing));
            Raise(nameof(IsNotEditing));
        }
    }

    public bool IsNotEditing => !_isEditing;

    public string EditName { get => _editName; set => Set(ref _editName, value); }
}

/// <summary>まとまりの統合先のクイック候補。</summary>
public sealed class GoalQuickPickVm
{
    public string Name { get; init; } = "";
    public Brush? Color { get; init; }
    public bool IsSelectedSource { get; init; }
}
