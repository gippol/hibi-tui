using System.Globalization;
using System.Text;

namespace Hibi.Core;

/// <summary>日報（要件 4.4）・月報（要件 4.6）・週報の Markdown の生成。</summary>
public static class ReportGenerator
{
    public const string NoProject = "その他";

    /// <summary>作業分類のあるプロジェクトで、作業分類のないタスクをまとめる名前。</summary>
    public const string NoActivity = "その他";
    private const string None = "なし";

    // 手で書く欄（ふり返り）。日報・週報・月報で同じ見出しを使い、空なら欄ごと出さない。
    private const string ProblemHeading = "課題・困ったこと";
    private const string TryHeading = "学び・改善";
    private const string NoteHeading = "所感";

    // ---------- 日報 ----------

    public static string Generate(TaskService service, DateOnly day)
    {
        var completed = service.CompletedOn(day);
        var inProgress = service.InProgressOn(day);

        var total = service.TotalDurationOn(day);

        var record = service.GetDay(day);
        var tomorrow = (record?.TomorrowTaskIds ?? [])
            .Select(service.Find)
            .OfType<TaskItem>()
            .ToList();

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# 日報 {BusinessDayCalendar.Key(day)}（{BusinessDayCalendar.JaWeekday(day)}）\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"稼働合計: {DurationFormat.Compact(total)}\n\n");

        // 累計はその日まで（今日の日報なら全期間と同じ）
        TimeSpan UpToDay(TaskItem t) => service.DurationIn(t, DateOnly.MinValue, day);

        // その日の作業記録の時間帯
        string Slots(TaskItem t) => TimeSlots(service.LogsIn(t, day, day));

        sb.Append("## 完了\n");
        AppendGrouped(sb, completed, t => service.DurationOn(t, day), UpToDay, Slots);

        sb.Append("\n## 進行中\n");
        AppendGrouped(sb, inProgress, t => service.DurationOn(t, day), UpToDay, Slots);

        AppendText(sb, ProblemHeading, record?.Problem);
        AppendText(sb, TryHeading, record?.Try);

        // 予定を選んだ日は、次の平日までに回が出る繰り返しも載せる（持ち越して予定に入っている回とは重ねない）
        var planned = tomorrow.Select(t => t.RepeatId).OfType<Guid>().ToHashSet();
        var repeats = record?.TomorrowTaskIds is null ? []
            : service.RepeatsComingAfter(day).Where(r => !planned.Contains(r.Repeat.Id)).ToList();

        sb.Append("\n## 明日の予定\n");
        if (tomorrow.Count == 0 && repeats.Count == 0) sb.Append(None).Append('\n');
        foreach (var t in tomorrow)
            sb.Append(CultureInfo.InvariantCulture, $"- {t.Title}{(service.RepeatOf(t) is { } r ? $"（{r.Pattern.Label}）" : "")}\n");
        foreach (var (repeat, title) in repeats)
            sb.Append(CultureInfo.InvariantCulture, $"- {title}（{repeat.Pattern.Label}）\n");

        AppendText(sb, NoteHeading, record?.Note);

        return sb.ToString();
    }

    // ---------- 月報 ----------

    /// <summary><paramref name="month"/> を含む月（業務日の1日〜末日）の月報。</summary>
    public static string GenerateMonthly(TaskService service, DateOnly month) =>
        GeneratePeriod(service, "月報", ReportPeriod.MonthOf(month));

    // ---------- 週報 ----------

    /// <summary><paramref name="day"/> を含む週（業務日の月曜〜日曜）の週報。中身の形は月報と同じ。</summary>
    public static string GenerateWeekly(TaskService service, DateOnly day) =>
        GeneratePeriod(service, "週報", ReportPeriod.WeekOf(day));

    // ---------- 期間のまとめ（月報・週報） ----------

    private static string GeneratePeriod(TaskService service, string kind, ReportPeriod period)
    {
        var (from, to) = (period.From, period.To);

        var completed = service.CompletedIn(from, to);
        var completedIds = completed.Select(t => t.Id).ToHashSet();
        // 期間内に作業して、期間内には完了していないもの（あとで完了したものも、その時点では進行中）
        var inProgress = service.Data.Tasks
            .Where(t => !completedIds.Contains(t.Id) && service.WorkedIn(t, from, to))
            .OrderBy(t => service.LogsIn(t, from, to).Min(l => l.Start))
            .ToList();

        // 日別・プロジェクト別・作業分類別の合計（秒単位で足してから表示で切り捨てる, 4.4.3）
        var now = service.Now;
        var byDay = new SortedDictionary<DateOnly, TimeSpan>();
        var byProject = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        var byActivity = new Dictionary<(string Project, string? Activity), TimeSpan>();
        // プロジェクトをまたいだ作業分類ごとの合計。作業分類なし（プロジェクトなしも）は "" に入れる
        var byActivityOnly = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
        foreach (var t in service.Data.Tasks)
            foreach (var l in service.LogsIn(t, from, to))
            {
                var d = l.DurationAt(now);
                var day = service.Calendar.DayOf(l.Start);
                byDay[day] = byDay.GetValueOrDefault(day) + d;
                var key = t.Project ?? "";
                byProject[key] = byProject.GetValueOrDefault(key) + d;
                if (t.Project is { } p)
                    byActivity[(p, t.Activity)] = byActivity.GetValueOrDefault((p, t.Activity)) + d;
                var activityKey = t.Activity ?? "";
                byActivityOnly[activityKey] = byActivityOnly.GetValueOrDefault(activityKey) + d;
            }
        var total = byDay.Values.Aggregate(TimeSpan.Zero, (acc, d) => acc + d);

        var days = service.Data.Days
            .Select(kv => (Day: ParseKey(kv.Key), Record: kv.Value))
            .Where(x => x.Day is { } d && d >= from && d <= to)
            .Select(x => (Day: x.Day!.Value, x.Record))
            .OrderBy(x => x.Day)
            .ToList();

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# {kind} {period.Name}\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"期間: {Day(from, full: true)} 〜 {Day(to, full: true)}\n");
        sb.Append(CultureInfo.InvariantCulture, $"稼働合計: {DurationFormat.Compact(total)}（稼働 {byDay.Count}日）\n\n");

        sb.Append("## プロジェクト別\n");
        if (byProject.Count == 0) sb.Append(None).Append('\n');
        foreach (var key in OrderProjects(byProject.Keys.Select(k => k.Length == 0 ? null : k)))
        {
            sb.Append(CultureInfo.InvariantCulture, $"- {key ?? NoProject} — {DurationFormat.Compact(byProject[key ?? ""])}\n");
            // 作業分類の内訳は、そのプロジェクトに作業分類のある作業があったときだけ
            if (key is null) continue;
            var activities = byActivity.Keys.Where(k => k.Project == key).Select(k => k.Activity).ToList();
            if (activities.All(s => s is null)) continue;
            foreach (var activity in OrderActivities(activities))
                sb.Append(CultureInfo.InvariantCulture, $"  - {activity ?? NoActivity} — {DurationFormat.Compact(byActivity[(key, activity)])}\n");
        }

        // 作業分類別: 期間に作業分類のある作業がなければ欄ごと出さない（作業分類を使っていない人には要らない）
        if (byActivityOnly.Keys.Any(k => k.Length > 0))
        {
            sb.Append("\n## 作業分類別\n");
            foreach (var key in OrderActivities(byActivityOnly.Keys.Select(k => k.Length == 0 ? null : k)))
                sb.Append(CultureInfo.InvariantCulture, $"- {key ?? NoActivity} — {DurationFormat.Compact(byActivityOnly[key ?? ""])}\n");
        }

        sb.Append("\n## 完了\n");
        // 累計は期間の末日まで（作り直しても、あとの作業で数字が変わらない）
        TimeSpan UpToEnd(TaskItem t) => service.DurationIn(t, DateOnly.MinValue, to);
        AppendGrouped(sb, completed, t => service.DurationIn(t, from, to), UpToEnd);

        sb.Append("\n## 進行中\n");
        AppendGrouped(sb, inProgress, t => service.DurationIn(t, from, to), UpToEnd);

        sb.Append("\n## 日別\n");
        if (byDay.Count == 0) sb.Append(None).Append('\n');
        foreach (var (day, d) in byDay)
            sb.Append(CultureInfo.InvariantCulture, $"- {Day(day, full: false)} — {DurationFormat.Compact(d)}\n");

        AppendDailyTexts(sb, ProblemHeading, days, r => r.Problem);
        AppendDailyTexts(sb, TryHeading, days, r => r.Try);
        AppendDailyTexts(sb, NoteHeading, days, r => r.Note);

        return sb.ToString();
    }

    // ---------- helpers ----------

    /// <summary>手で書いた欄を `## 見出し` の下に出す。空なら欄ごと出さない。</summary>
    private static void AppendText(StringBuilder sb, string heading, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        sb.Append(CultureInfo.InvariantCulture, $"\n## {heading}\n");
        sb.Append(text.ReplaceLineEndings("\n")).Append('\n');
    }

    /// <summary>期間の各日に手で書いた欄を、日ごとに `### MM-dd（曜）` を付けて出す。どの日も空なら欄ごと出さない。</summary>
    private static void AppendDailyTexts(StringBuilder sb, string heading,
        IReadOnlyList<(DateOnly Day, DayRecord Record)> days, Func<DayRecord, string?> text)
    {
        var written = days.Where(x => !string.IsNullOrWhiteSpace(text(x.Record))).ToList();
        if (written.Count == 0) return;
        sb.Append(CultureInfo.InvariantCulture, $"\n## {heading}\n");
        for (var i = 0; i < written.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append(CultureInfo.InvariantCulture, $"### {Day(written[i].Day, full: false)}\n");
            sb.Append(text(written[i].Record)!.ReplaceLineEndings("\n")).Append('\n');
        }
    }

    private static string Day(DateOnly d, bool full) =>
        $"{d.ToString(full ? "yyyy-MM-dd" : "MM-dd", CultureInfo.InvariantCulture)}（{BusinessDayCalendar.JaWeekday(d)}）";

    /// <summary>
    /// `09:00〜10:30, 13:00〜14:15` の形。開始の順に並べる。時刻は記録したときの壁時計（業務日の判定と同じ）。
    /// 計測中は終了を空けて `13:00〜` と書く。
    /// </summary>
    public static string TimeSlots(IEnumerable<WorkLog> logs) =>
        string.Join(", ", logs.OrderBy(l => l.Start).Select(l =>
            $"{Clock(l.Start)}〜{(l.End is { } e ? Clock(e) : "")}"));

    private static string Clock(DateTimeOffset t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static DateOnly? ParseKey(string key) =>
        DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>プロジェクト名の順。プロジェクトなし（null）は最後。</summary>
    private static IEnumerable<string?> OrderProjects(IEnumerable<string?> projects) =>
        projects.OrderBy(p => p is null ? 1 : 0).ThenBy(p => p, TaskService.ProjectOrder);

    /// <summary>作業分類もプロジェクトと同じ順。作業分類なし（null）は最後。</summary>
    private static IEnumerable<string?> OrderActivities(IEnumerable<string?> activities) => OrderProjects(activities);

    private static void AppendGrouped(StringBuilder sb, IReadOnlyList<TaskItem> tasks,
        Func<TaskItem, TimeSpan> duration, Func<TaskItem, TimeSpan> cumulative,
        Func<TaskItem, string>? suffix = null)
    {
        if (tasks.Count == 0)
        {
            sb.Append(None).Append('\n');
            return;
        }

        // グループ内は tasks の順を保つ。プロジェクトなし（null）は最後に「その他」として出す。
        // プロジェクトの中に作業分類のあるタスクがあれば `####` でもう1段分ける（作業分類なしは最後に「その他」）
        var groups = tasks.ToLookup(t => t.Project);
        foreach (var project in OrderProjects(groups.Select(g => g.Key)))
        {
            sb.Append(CultureInfo.InvariantCulture, $"### {project ?? NoProject}\n");
            var inProject = groups[project].ToList();
            // 作業分類のあるタスクがなければ、今までどおりプロジェクトの下にそのまま並べる
            if (inProject.All(t => t.Activity is null))
            {
                foreach (var t in inProject) AppendLine(t);
                continue;
            }
            var activities = inProject.ToLookup(t => t.Activity);
            foreach (var activity in OrderActivities(activities.Select(g => g.Key)))
            {
                sb.Append(CultureInfo.InvariantCulture, $"#### {activity ?? NoActivity}\n");
                foreach (var t in activities[activity]) AppendLine(t);
            }
        }

        void AppendLine(TaskItem t) =>
            sb.Append(CultureInfo.InvariantCulture, $"- {t.Title} — {DurationFormat.Compact(duration(t))}（累計 {DurationFormat.Compact(cumulative(t))}）{suffix?.Invoke(t)}\n");
    }
}
