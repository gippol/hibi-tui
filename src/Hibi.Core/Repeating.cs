using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Hibi.Core;

/// <summary>繰り返しの種類。JSON には小文字の名前で書く。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RepeatKind>))]
public enum RepeatKind
{
    /// <summary>毎日。</summary>
    [JsonStringEnumMemberName("daily")] Daily,
    /// <summary>平日（月〜金）。祝日は見ない。</summary>
    [JsonStringEnumMemberName("weekdays")] Weekdays,
    /// <summary>毎週、決めた曜日（<see cref="RepeatPattern.Days"/>）。</summary>
    [JsonStringEnumMemberName("weekly")] Weekly,
    /// <summary>毎月、決めた日（<see cref="RepeatPattern.MonthDay"/>）。その日がない月は末日。</summary>
    [JsonStringEnumMemberName("monthly")] Monthly,
}

/// <summary>
/// いつ繰り返すか。一行記法では <c>*毎日</c> / <c>*平日</c> / <c>*月水金</c>（<c>*毎週月水金</c> も可）/
/// <c>*毎月15日</c>（<c>＊</c> も可）と書く（<see cref="Parse"/>）。
/// </summary>
/// <param name="Days">毎週のときの曜日（0 = 日曜 … 6 = 土曜、小さい順）。ほかの種類では空。</param>
/// <param name="MonthDay">毎月のときの日（1〜31）。ほかの種類では null。</param>
public sealed record RepeatPattern(RepeatKind Kind, string Days = "", int? MonthDay = null)
{
    private const string WeekdayChars = "日月火水木金土";

    public static RepeatPattern Daily { get; } = new(RepeatKind.Daily);
    public static RepeatPattern Weekdays { get; } = new(RepeatKind.Weekdays);

    /// <summary>毎週。曜日は重なりを除いて日曜から順に並べる。</summary>
    public static RepeatPattern Weekly(IEnumerable<DayOfWeek> days) =>
        new(RepeatKind.Weekly, string.Concat(days.Distinct().Order().Select(d => ((int)d).ToString(CultureInfo.InvariantCulture))));

    public static RepeatPattern Monthly(int day) =>
        day is >= 1 and <= 31 ? new(RepeatKind.Monthly, MonthDay: day) : throw new ArgumentOutOfRangeException(nameof(day));

    /// <summary>毎週のときの曜日。</summary>
    public IEnumerable<DayOfWeek> DaysOfWeek =>
        Days.Where(c => c is >= '0' and <= '6').Select(c => (DayOfWeek)(c - '0')).Distinct().Order();

    /// <summary>その業務日が繰り返しの日か。</summary>
    public bool Occurs(DateOnly day) => Kind switch
    {
        RepeatKind.Daily => true,
        RepeatKind.Weekdays => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        RepeatKind.Weekly => DaysOfWeek.Contains(day.DayOfWeek),
        RepeatKind.Monthly => MonthDay is { } d && day.Day == Math.Min(d, DateTime.DaysInMonth(day.Year, day.Month)),
        _ => false,
    };

    /// <summary>画面に出す名前（<c>毎日</c> / <c>平日</c> / <c>毎週 月・水</c> / <c>毎月15日</c>）。</summary>
    public string Label => Kind switch
    {
        RepeatKind.Daily => "毎日",
        RepeatKind.Weekdays => "平日",
        RepeatKind.Weekly => "毎週 " + string.Join('・', DaysOfWeek.Select(d => WeekdayChars[(int)d])),
        RepeatKind.Monthly => $"毎月{MonthDay}日",
        _ => "",
    };

    /// <summary>一行記法の書き方（<see cref="Parse"/> で読み直すと同じものになる）。</summary>
    public string Markup => Kind switch
    {
        RepeatKind.Daily => "*毎日",
        RepeatKind.Weekdays => "*平日",
        RepeatKind.Weekly => "*" + string.Concat(DaysOfWeek.Select(d => WeekdayChars[(int)d])),
        RepeatKind.Monthly => $"*毎月{MonthDay}日",
        _ => "",
    };

    /// <summary>一行記法の語（<c>*</c> か <c>＊</c> で始まる）を読む。繰り返しとして読めなければ null。</summary>
    public static RepeatPattern? Parse(string word)
    {
        if (word.Length < 2 || word[0] is not ('*' or '＊')) return null;
        var s = word[1..].Normalize(NormalizationForm.FormKC);
        if (s == "毎日") return Daily;
        if (s == "平日") return Weekdays;
        if (s.StartsWith("毎月", StringComparison.Ordinal))
        {
            var n = s[2..];
            if (n.EndsWith('日')) n = n[..^1];
            return n.Length is >= 1 and <= 2 && n.All(char.IsAsciiDigit)
                && int.Parse(n, CultureInfo.InvariantCulture) is var d and >= 1 and <= 31
                ? Monthly(d) : null;
        }
        var days = s.StartsWith("毎週", StringComparison.Ordinal) ? s[2..] : s;
        if (days.Length == 0 || days.Length > 7 || days.Any(c => !WeekdayChars.Contains(c)) || days.Distinct().Count() != days.Length)
            return null;
        return Weekly(days.Select(c => (DayOfWeek)WeekdayChars.IndexOf(c)));
    }

    /// <summary><c>*</c> で始まるのに繰り返しとして読めない語か（書き違いを知らせるため）。</summary>
    public static bool LooksLikeRepeat(string word) => word.Length > 1 && word[0] is '*' or '＊' && Parse(word) is null;
}

/// <summary>
/// 繰り返し: 決めた日が来るたびに、同じ中身のタスクを「今日」に1つ出す（<see cref="TaskService.RunRepeats"/>）。
/// 1回ずつ別のタスクになるので、日報・週報・月報にはそれぞれの回が残る。
/// </summary>
public sealed class Repeat
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public RepeatPattern Pattern { get; set; } = RepeatPattern.Daily;

    /// <summary>最後に回を出した（または前の回を持ち越した）業務日。これより後の繰り返しの日が来たら次の回を出す。</summary>
    public DateOnly? LastDay { get; set; }

    // 次の回の中身。いちばん新しい回から写す（その回がアーカイブに移ったり消されたりしても次の回を出せるように持っておく）

    public string Title { get; set; } = "";
    public string? Project { get; set; }
    public string? Activity { get; set; }
    public string? Memo { get; set; }
    public TaskPriority Priority { get; set; } = TaskPriority.Normal;
    public int? EstimateMinutes { get; set; }
    public Guid? GoalId { get; set; }
}

/// <summary>繰り返し（<see cref="Repeat"/>）。</summary>
public sealed partial class TaskService
{
    /// <summary>そのタスクの繰り返し。なければ null。</summary>
    public Repeat? RepeatOf(TaskItem task) =>
        task.RepeatId is { } id ? Data.Repeats.Find(r => r.Id == id) : null;

    /// <summary>
    /// 繰り返しを付ける・変える。null なら止める（今ある回はふつうのタスクとして残る）。
    /// 付けたときは、このタスクを今日の回とみなす（次の回は次の繰り返しの日に出る）。
    /// </summary>
    private void SetRepeatCore(TaskItem task, RepeatPattern? pattern)
    {
        var repeat = RepeatOf(task);
        if (pattern is null)
        {
            if (repeat is not null) StopRepeat(repeat);
            task.RepeatId = null;
            return;
        }
        if (repeat is null)
        {
            repeat = new Repeat { LastDay = Today };
            Data.Repeats.Add(repeat);
            task.RepeatId = repeat.Id;
        }
        repeat.Pattern = pattern;
        CopyTemplate(task, repeat);
    }

    /// <summary>
    /// 繰り返しをやめる。終わっていない回はふつうのタスクに戻す。完了した回は <see cref="TaskItem.RepeatId"/> を残し、
    /// 繰り返しの回だったことがわかるようにする（まとまりの進み具合に数えないため。<see cref="GoalProgress"/>）。
    /// </summary>
    private void StopRepeat(Repeat repeat)
    {
        Data.Repeats.Remove(repeat);
        foreach (var t in Data.Tasks)
            if (t.RepeatId == repeat.Id && !t.IsCompleted) t.RepeatId = null;
    }

    /// <summary>
    /// 繰り返しの日が来たものの回を出す。前の回を出した日より後に繰り返しの日があれば（休んで開かなかった日も含めて）1回だけ出す。
    /// 前の回がまだ終わっていなければ新しくは出さず、前の回を「今日」に移して持ち越す。
    /// 出した回を返す。何か変えたら <see cref="Changed"/> を呼ぶ。起動したときと業務日が変わったときに呼ぶ。
    /// </summary>
    public IReadOnlyList<TaskItem> RunRepeats()
    {
        var today = Today;
        var created = new List<TaskItem>();
        var changed = false;
        foreach (var repeat in Data.Repeats)
        {
            if (!IsDue(repeat, today)) continue;
            repeat.LastDay = today;
            changed = true;

            var open = Data.Tasks.Where(t => t.RepeatId == repeat.Id && !t.IsCompleted).ToList();
            if (open.Count > 0)
            {
                foreach (var t in open.Where(t => t.Slot != PlanSlot.Today))
                    (t.Slot, t.Order) = (PlanSlot.Today, NextOrder());
                continue;
            }

            SyncTemplate(repeat);
            var task = new TaskItem
            {
                Title = repeat.Title,
                Project = repeat.Project,
                Activity = repeat.Project is null ? null : repeat.Activity,
                Memo = repeat.Memo,
                Priority = repeat.Priority,
                EstimateMinutes = repeat.EstimateMinutes,
                GoalId = repeat.GoalId is { } g && FindGoal(g) is not null ? g : null,
                Slot = PlanSlot.Today,
                Order = NextOrder(),
                CreatedAt = Now,
                RepeatId = repeat.Id,
            };
            Data.Tasks.Add(task);
            created.Add(task);
        }
        if (changed) OnChanged();
        return created;
    }

    /// <summary>
    /// <paramref name="day"/> の次の平日（月〜金）までに回が出る繰り返し（作った順）。日報の「明日の予定」に載せる。
    /// 金曜なら土・日・月のどれかに出るもの。タイトルは次の回に使うもの（いちばん新しい回のタイトル）。
    /// </summary>
    public IReadOnlyList<(Repeat Repeat, string Title)> RepeatsComingAfter(DateOnly day)
    {
        var until = day.AddDays(1);
        while (until.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) until = until.AddDays(1);
        return Data.Repeats
            .Where(r => Enumerable.Range(1, until.DayNumber - day.DayNumber).Any(n => r.Pattern.Occurs(day.AddDays(n))))
            .Select(r => (r, Data.Tasks.Where(t => t.RepeatId == r.Id).MaxBy(t => t.CreatedAt)?.Title ?? r.Title))
            .ToList();
    }

    /// <summary>前の回を出した日より後、今日までに繰り返しの日があるか。さかのぼるのは1年まで。</summary>
    private static bool IsDue(Repeat repeat, DateOnly today)
    {
        var from = repeat.LastDay is { } last ? last.AddDays(1) : today;
        if (from < today.AddDays(-366)) from = today.AddDays(-366);
        for (var d = from; d <= today; d = d.AddDays(1))
            if (repeat.Pattern.Occurs(d)) return true;
        return false;
    }

    /// <summary>次の回の中身を、今あるいちばん新しい回に合わせる（回がなければそのまま）。</summary>
    private void SyncTemplate(Repeat repeat)
    {
        if (Data.Tasks.Where(t => t.RepeatId == repeat.Id).MaxBy(t => t.CreatedAt) is { } latest)
            CopyTemplate(latest, repeat);
    }

    private static void CopyTemplate(TaskItem task, Repeat repeat)
    {
        repeat.Title = task.Title;
        repeat.Project = task.Project;
        repeat.Activity = task.Activity;
        repeat.Memo = task.Memo;
        repeat.Priority = task.Priority;
        repeat.EstimateMinutes = task.EstimateMinutes;
        repeat.GoalId = task.GoalId;
    }

    /// <summary>タスクを外す前に、それが属する繰り返しの次の回の中身を写しておく（Delete・アーカイブ）。</summary>
    private void SyncTemplatesOf(IEnumerable<TaskItem> tasks)
    {
        foreach (var repeat in tasks.Select(RepeatOf).OfType<Repeat>().Distinct())
            SyncTemplate(repeat);
    }
}
