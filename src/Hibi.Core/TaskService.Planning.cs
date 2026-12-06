namespace Hibi.Core;

/// <summary><see cref="Log"/> が、<see cref="Task"/> の作業記録 <see cref="With"/> と重なる。</summary>
public sealed record LogOverlap(WorkLog Log, TaskItem Task, WorkLog With);

/// <summary>一行記法では書かない、タスクのメモ・期限・優先度（<see cref="TaskService.Update"/>）。</summary>
public sealed record TaskDetails(string? Memo, DateOnly? Due, TaskPriority Priority);

/// <summary>hibi-desktop の予定（今日・今週・あとで）・見積もり・まとまり。</summary>
public sealed partial class TaskService
{
    // ---------- 参照 ----------

    /// <summary>その区切りの未完了タスク（並び順）。<paramref name="goalId"/> を渡すとそのまとまりだけ。</summary>
    public IReadOnlyList<TaskItem> OpenIn(PlanSlot slot, Guid? goalId = null) =>
        InOrder(Data.Tasks.Where(t => !t.IsCompleted && t.Slot == slot && (goalId is null || t.GoalId == goalId))).ToList();

    /// <summary>その区切りで、今の業務日に完了したタスク（完了順）。</summary>
    public IReadOnlyList<TaskItem> CompletedTodayIn(PlanSlot slot, Guid? goalId = null) =>
        CompletedOn(Today).Where(t => t.Slot == slot && (goalId is null || t.GoalId == goalId)).ToList();

    /// <summary>未完了タスクの見積もりの合計（分）。見積もりのないものは 0 と数える。</summary>
    public static int EstimateTotal(IEnumerable<TaskItem> tasks) =>
        tasks.Where(t => !t.IsCompleted).Sum(t => t.EstimateMinutes ?? 0);

    public Goal? FindGoal(Guid? id) => id is null ? null : Data.Goals.Find(g => g.Id == id);

    /// <summary>
    /// まとまりの進み具合。完了数・全体数・残りの見積もり（分）。
    /// 繰り返しの回（<see cref="TaskItem.RepeatId"/> のあるもの）は数えない（回が出るたびに全体が増え、終わらなくなるため）。
    /// </summary>
    public (int Done, int Total, int RemainingMinutes) GoalProgress(Guid goalId)
    {
        var tasks = Data.Tasks.Where(t => t.GoalId == goalId && t.RepeatId is null).ToList();
        return (tasks.Count(t => t.IsCompleted), tasks.Count, EstimateTotal(tasks));
    }

    /// <summary>未完了のタスクがあるか、今日完了したタスクがあるまとまり（作った順）。</summary>
    public IReadOnlyList<Goal> ActiveGoals()
    {
        var today = Today;
        return Data.Goals
            .Where(g => Data.Tasks.Any(t => t.GoalId == g.Id
                && (!t.IsCompleted || Calendar.DayOf(t.CompletedAt!.Value) == today)))
            .OrderBy(g => g.CreatedAt)
            .ToList();
    }

    /// <summary>まとまりに属するタスク・繰り返しの件数（未完了・完了・繰り返し設定）。</summary>
    public (int Open, int Done, int Repeats) GoalSummary(Guid goalId)
    {
        int open = 0, done = 0;
        foreach (var t in Data.Tasks)
        {
            if (t.GoalId != goalId) continue;
            if (t.IsCompleted) done++;
            else open++;
        }
        var repeats = Data.Repeats.Count(r => r.GoalId == goalId);
        return (open, done, repeats);
    }

    /// <summary>すべてのまとまり。今動いているまとまり（作った順）、ほかは最近触った順。</summary>
    public IReadOnlyList<Goal> OrderedGoals()
    {
        var active = ActiveGoals();
        var rest = Data.Goals
            .Where(g => !active.Contains(g))
            .OrderByDescending(g => Data.Tasks.Where(t => t.GoalId == g.Id).Select(LastTouched).DefaultIfEmpty(g.CreatedAt).Max());
        return active.Concat(rest).ToList();
    }

    /// <summary>補う候補のまとまりの名前。今動いているまとまり（作った順）、ほかは最近触った順。</summary>
    public IReadOnlyList<string> GoalNamesForSuggest() =>
        OrderedGoals().Select(g => g.Name).ToList();

    /// <summary>補う候補のプロジェクト名。最近触った順。</summary>
    public IReadOnlyList<string> ProjectNamesForSuggest() =>
        Data.Tasks
            .Where(t => t.Project is not null)
            .GroupBy(t => t.Project!, StringComparer.Ordinal)
            .OrderByDescending(g => g.Max(LastTouched))
            .ThenBy(g => g.Key, ProjectOrder)
            .Select(g => g.Key)
            .ToList();

    /// <summary>今取り組むタスク: 計測中のもの、なければ今日の未完了の先頭。</summary>
    public TaskItem? FocusTask() => Running?.Task ?? FirstOpenToday();

    private TaskItem? FirstOpenToday() => OpenIn(PlanSlot.Today) is [var first, ..] ? first : null;

    // ---------- 変更 ----------

    /// <summary>まとまりを統合した直後（<see cref="Changed"/> の前）に、消えた統合元の id と統合先の id を知らせる。</summary>
    public event Action<IReadOnlyCollection<Guid>, Guid>? GoalsMerged;

    /// <summary>名前でまとまりを探す。なければ作る。</summary>
    public Goal FindOrAddGoal(string name)
    {
        var n = RequireTitle(name);
        if (Data.Goals.Find(g => g.Name == n) is { } found) return found;
        var goal = new Goal { Name = n, CreatedAt = Now };
        Data.Goals.Add(goal);
        return goal;
    }

    /// <summary>まとまりの名前を変える。同じ名前の別まとまりが既にあれば <see cref="ArgumentException"/>。</summary>
    public void RenameGoal(Guid goalId, string newName)
    {
        var goal = GetGoal(goalId);
        var name = RequireGoalName(newName, "まとまりの名前を入力してください。");
        if (goal.Name == name) return;
        if (Data.Goals.Any(g => g.Id != goalId && g.Name == name))
            throw new ArgumentException($"「{name}」というまとまりはすでにあります。まとめたい場合は統合を使ってください。");
        goal.Name = name;
        OnChanged();
    }

    /// <summary>
    /// 複数のまとまりを1つに統合する。属するタスク（未完了・完了とも）と繰り返し設定をすべて統合先に移し、統合元のまとまりを消す。
    /// <paramref name="targetName"/> のまとまりが既にあればそこへまとめ、なければ新しく作る。
    /// タスクの <see cref="TaskItem.UpdatedAt"/> は変えない（完了タスクの業務日やアーカイブ判定を狂わせないため）。
    /// </summary>
    public Goal MergeGoals(IReadOnlyCollection<Guid> sourceIds, string targetName)
    {
        var name = RequireGoalName(targetName, "統合先のまとまりの名前を入力してください。");
        var sources = sourceIds.Distinct().ToList();
        if (sources.Count == 0)
            throw new ArgumentException("統合するまとまりを選んでください。");
        foreach (var id in sources)
            _ = GetGoal(id);

        var target = Data.Goals.Find(g => g.Name == name);
        if (target is not null && sources.Count == 1 && sources[0] == target.Id)
            return target;

        if (target is null)
        {
            target = new Goal { Name = name, CreatedAt = Now };
            Data.Goals.Add(target);
        }

        var mergeSet = sources.Where(id => id != target.Id).ToHashSet();
        foreach (var t in Data.Tasks)
        {
            if (t.GoalId is { } g && mergeSet.Contains(g))
                t.GoalId = target.Id;
        }
        foreach (var r in Data.Repeats)
        {
            if (r.GoalId is { } g && mergeSet.Contains(g))
                r.GoalId = target.Id;
        }
        Data.Goals.RemoveAll(g => mergeSet.Contains(g.Id));
        GoalsMerged?.Invoke(mergeSet, target.Id);
        OnChanged();
        return target;
    }

    /// <summary>まとまりを削除する。属していたタスクと繰り返し設定は「まとまりなし」になる（タスク自体は消さない）。</summary>
    public void DeleteGoal(Guid goalId)
    {
        var goal = GetGoal(goalId);
        foreach (var t in Data.Tasks)
        {
            if (t.GoalId == goalId) t.GoalId = null;
        }
        foreach (var r in Data.Repeats)
        {
            if (r.GoalId == goalId) r.GoalId = null;
        }
        Data.Goals.Remove(goal);
        OnChanged();
    }

    private Goal GetGoal(Guid id) =>
        FindGoal(id) ?? throw new KeyNotFoundException($"まとまりが見つかりません: {id}");

    private static string RequireGoalName(string name, string message)
    {
        var t = name.Trim();
        if (t.Length == 0) throw new ArgumentException(message);
        return t;
    }

    /// <summary>一行記法から足す。見積もりがなければ <see cref="Estimate.Default"/>、区切りがなければ <paramref name="defaultSlot"/>。</summary>
    public TaskItem Capture(CaptureLine.Result line, PlanSlot defaultSlot) =>
        CaptureAll([line], defaultSlot)[0];

    /// <summary>まとめて足す。1つでも正しくない行があれば何も足さずに <see cref="ArgumentException"/>。</summary>
    public IReadOnlyList<TaskItem> CaptureAll(IReadOnlyList<CaptureLine.Result> lines, PlanSlot defaultSlot)
    {
        RequireValid(lines);
        var order = NextOrder();
        var added = lines.Select(l => NewTask(l, l.Slot ?? defaultSlot, null, null, order++)).ToList();
        Data.Tasks.AddRange(added);
        OnChanged();
        return added;
    }

    /// <summary>
    /// JSON から読んだタスク（<see cref="TaskJson"/>）をまとめて足す。メモ・期限・優先度も付ける。
    /// 1つでも読めていないものがあれば何も足さずに <see cref="ArgumentException"/>。
    /// </summary>
    public IReadOnlyList<TaskItem> ImportTasks(IReadOnlyList<TaskJson.Item> items, PlanSlot defaultSlot)
    {
        if (items.FirstOrDefault(i => !i.IsValid) is { } bad)
            throw new ArgumentException($"「{bad.Line.Title}」: {bad.Problem}");
        RequireValid(items.Select(i => i.Line).ToList());
        var order = NextOrder();
        var added = items.Select(i =>
        {
            var task = NewTask(i.Line, i.Line.Slot ?? defaultSlot, null, null, order++);
            (task.Memo, task.Due, task.Priority) = (Normalize(i.Details.Memo), i.Details.Due, i.Details.Priority);
            return task;
        }).ToList();
        Data.Tasks.AddRange(added);
        OnChanged();
        return added;
    }

    /// <summary>同じタイトルの未完了タスクがあるか（取り込むときに二重にしないため）。</summary>
    public bool HasOpenTask(string title) => Data.Tasks.Any(t => !t.IsCompleted && t.Title == title);

    /// <summary>
    /// 一行記法で書き直す。タイトルは置き換え、見積もり・まとまり・プロジェクト・区切りは書いたものだけ変える。
    /// 繰り返しはタイトルと同じく置き換える（書かなければ止める）。
    /// <paramref name="details"/> を渡すと、メモ・期限・優先度もそれで置き換える（空白だけのメモ・null の期限は「なし」）。
    /// </summary>
    public void Update(Guid id, CaptureLine.Result line, TaskDetails? details = null)
    {
        RequireValid([line]);
        var task = Get(id);
        task.Title = line.Title;
        if (line.EstimateMinutes is { } e) task.EstimateMinutes = e;
        if (line.Goal is { } g) task.GoalId = FindOrAddGoal(g).Id;
        if (line.Project is { } p) (task.Project, task.Activity) = (p, line.Activity);
        if (line.Slot is { } s && s != task.Slot) (task.Slot, task.Order) = (s, NextOrder());
        if (details is not null) (task.Memo, task.Due, task.Priority) = (Normalize(details.Memo), details.Due, details.Priority);
        SetRepeatCore(task, line.Repeat);
        task.UpdatedAt = Now;
        OnChanged();
    }

    /// <summary>まとまりを付け替える。名前のまとまりがなければ作る。null なら外す。</summary>
    public void SetGoal(Guid id, string? goalName)
    {
        var task = Get(id);
        var goalId = string.IsNullOrWhiteSpace(goalName) ? (Guid?)null : FindOrAddGoal(goalName).Id;
        if (task.GoalId == goalId) return;
        task.GoalId = goalId;
        task.UpdatedAt = Now;
        OnChanged();
    }

    /// <summary>
    /// プロジェクトを付け替える。<c>プロジェクト/作業分類</c> の形でも書ける（最初の <c>/</c> で分ける）。
    /// 空なら外す（作業分類も外れる）。
    /// </summary>
    public void SetProject(Guid id, string? label)
    {
        var task = Get(id);
        string? project = null, activity = null;
        if (!string.IsNullOrWhiteSpace(label))
        {
            var t = label.Trim();
            var slash = t.IndexOf('/', StringComparison.Ordinal);
            (project, activity) = slash < 0 ? (t, null) : (Normalize(t[..slash]), Normalize(t[(slash + 1)..]));
            if (project is null) throw new ArgumentException("プロジェクト名を入力してください。");
        }
        if (task.Project == project && task.Activity == activity) return;
        (task.Project, task.Activity) = (project, activity);
        task.UpdatedAt = Now;
        OnChanged();
    }

    /// <summary>補う候補の「プロジェクト/作業分類」（作業分類のないものはプロジェクトだけ）。最近触った順。</summary>
    public IReadOnlyList<string> ProjectLabelsForSuggest() =>
        Data.Tasks
            .Where(t => t.ProjectLabel is not null)
            .GroupBy(t => t.ProjectLabel!, StringComparer.Ordinal)
            .OrderByDescending(g => g.Max(LastTouched))
            .ThenBy(g => g.Key, ProjectOrder)
            .Select(g => g.Key)
            .ToList();

    /// <summary>ほかの区切りへ移す。移した先では最後に並ぶ。</summary>
    public void SetSlot(Guid id, PlanSlot slot)
    {
        var task = Get(id);
        if (task.Slot == slot) return;
        task.Slot = slot;
        task.Order = NextOrder();
        task.UpdatedAt = Now;
        OnChanged();
    }

    /// <summary>見積もりを1段上げる・下げる（<see cref="Estimate.Bump"/>）。変わらなければ false。</summary>
    public bool BumpEstimate(Guid id, int direction)
    {
        var task = Get(id);
        if (task.IsCompleted) return false;
        var next = Estimate.Bump(task.EstimateMinutes, direction);
        if (next == task.EstimateMinutes) return false;
        task.EstimateMinutes = next;
        task.UpdatedAt = Now;
        OnChanged();
        return true;
    }

    /// <summary>
    /// 大きいタスクを小さなタスクに分ける。元のタスクがまとまりになる（まとまりに入っていればそのまとまりを使う）。
    /// 新しいタスクは元のタスクがあった位置に並ぶ。区切り・プロジェクトは書かなければ元のタスクのもの。
    /// 元のタスクは、作業記録があれば完了にして記録を残し、なければ消す。
    /// 元のタスクを計測中だったら、最初の新しいタスクで計測を続ける。
    /// </summary>
    public IReadOnlyList<TaskItem> Split(Guid id, IReadOnlyList<CaptureLine.Result> parts)
    {
        if (parts.Count == 0) throw new ArgumentException("分けたタスクを1つ以上書いてください。");
        RequireValid(parts);
        var task = Get(id);
        if (task.IsCompleted) throw new InvalidOperationException("完了したタスクは分けられません。");
        // 分けても繰り返しは元のタスクの中身のまま残り、次の繰り返しの日に元のタスクがまた出てしまう
        if (RepeatOf(task) is not null)
            throw new InvalidOperationException("繰り返しのタスクは分けられません。書き直す（E）で * を消してから分けてください。");
        // ここから先は失敗しない（名前の確かめは RequireValid で済んでいる）

        var goalId = task.GoalId ?? FindOrAddGoal(task.Title).Id;
        var wasRunning = task.IsRunning;
        if (wasRunning) StopCore();

        var created = parts.Select(p => NewTask(p, p.Slot ?? task.Slot, goalId, task, 0)).ToList();
        foreach (var c in created) (c.Due, c.Priority) = (task.Due, task.Priority);

        // 元のタスクの位置に差し込み、全体の並び順を振り直す
        var ordered = InOrder(Data.Tasks).ToList();
        ordered.InsertRange(ordered.IndexOf(task) + 1, created);
        if (task.WorkLogs.Count > 0)
        {
            task.CompletedAt = Now;
            task.UpdatedAt = Now;
        }
        else
        {
            ordered.Remove(task);
            Data.Tasks.Remove(task);
            created[0].Memo = task.Memo; // 記録が残らないので、メモは最初のタスクへ引き継ぐ
            foreach (var day in Data.Days.Values) day.TomorrowTaskIds?.Remove(task.Id);
        }
        for (var i = 0; i < ordered.Count; i++) ordered[i].Order = i;
        Data.Tasks.AddRange(created);

        if (wasRunning) created[0].WorkLogs.Add(new WorkLog { Start = Now });
        OnChanged();
        return created;
    }

    /// <summary>今のタスク（<see cref="FocusTask"/>）を完了にして、今日の次のタスクの計測を始める。次がなければ止まったまま。</summary>
    public TaskItem? CompleteAndNext()
    {
        if (FocusTask() is not { } current) return null;
        if (current.IsRunning) StopCore();
        current.CompletedAt = Now;
        if (FirstOpenToday() is { } next)
        {
            next.OnHold = false; // 作業を始めたら保留ではない（Start と同じ）
            next.WorkLogs.Add(new WorkLog { Start = Now });
            OnChanged();
            return next;
        }
        OnChanged();
        return null;
    }

    /// <summary>
    /// <paramref name="logs"/>（<paramref name="id"/> のタスクの作業記録にするつもりのもの）が、
    /// ほかのタスクの作業記録や、<paramref name="logs"/> どうしで重なるところ。計測中の記録は今までとみなす。分単位で比べる。
    /// </summary>
    public IReadOnlyList<LogOverlap> OverlapsOf(Guid id, IReadOnlyList<WorkLog> logs)
    {
        var task = Get(id);
        var now = Now;
        var result = new List<LogOverlap>();
        for (var i = 0; i < logs.Count; i++)
        {
            foreach (var t in Data.Tasks.Where(t => t != task))
                result.AddRange(t.WorkLogs.Where(l => Overlaps(l, logs[i], now)).Select(l => new LogOverlap(logs[i], t, l)));
            for (var j = i + 1; j < logs.Count; j++)
                if (Overlaps(logs[i], logs[j], now)) result.Add(new LogOverlap(logs[j], task, logs[i]));
        }
        return result;
    }

    /// <summary>分単位で重なるか（画面は分までしか見せないので、同じ分に終わって始まったものは重ならないとみる）。</summary>
    private static bool Overlaps(WorkLog a, WorkLog b, DateTimeOffset now) =>
        Minute(a.Start) < Minute(b.End ?? now) && Minute(b.Start) < Minute(a.End ?? now);

    private static DateTimeOffset Minute(DateTimeOffset t) => t.AddTicks(-(t.Ticks % TimeSpan.TicksPerMinute));

    // ---------- helpers ----------

    private int NextOrder() => Data.Tasks.Count == 0 ? 0 : Data.Tasks.Max(t => t.Order) + 1;

    private static void RequireValid(IReadOnlyList<CaptureLine.Result> lines)
    {
        foreach (var l in lines)
        {
            switch (l.Problem)
            {
                case CaptureLine.Problem.NoTitle:
                    throw new ArgumentException("タイトルを入力してください。");
                case CaptureLine.Problem.TooLarge:
                    throw new ArgumentException(
                        $"「{l.Title}」の見積もりが {Estimate.Format(Estimate.Max)} を超えています。もっと小さく分けてください。");
                case CaptureLine.Problem.EmptyName:
                    throw new ArgumentException($"「{l.Title}」のまとまりかプロジェクトの名前が空です。");
            }
        }
    }

    private TaskItem NewTask(CaptureLine.Result line, PlanSlot slot, Guid? goalId, TaskItem? parent, int order)
    {
        var project = line.Project ?? parent?.Project;
        var task = new TaskItem
        {
            Title = line.Title,
            EstimateMinutes = line.EstimateMinutes ?? Estimate.Default,
            GoalId = line.Goal is { } g ? FindOrAddGoal(g).Id : goalId,
            Project = project,
            Activity = line.Project is not null ? line.Activity : parent?.Activity,
            Slot = slot,
            Order = order,
            CreatedAt = Now,
        };
        if (line.Repeat is { } repeat) SetRepeatCore(task, repeat);
        return task;
    }
}
