using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Hibi.Core;

/// <summary>見積もり（分）の決まりごと。タスクは数時間で終わる大きさにする。</summary>
public static class Estimate
{
    /// <summary>これより大きい見積もりは付けられない（分ける）。</summary>
    public const int Max = 240;

    /// <summary>見積もりを書かなかったときに付ける値。</summary>
    public const int Default = 60;

    /// <summary>+ / - で1段ずつ動かすときの段。</summary>
    public static IReadOnlyList<int> Steps { get; } = [15, 30, 60, 90, 120, 180, 240];

    /// <summary>1段上げる（<paramref name="direction"/> &gt; 0）か下げる。null なら <see cref="Default"/>。端より先には動かさない。</summary>
    public static int Bump(int? minutes, int direction)
    {
        if (minutes is not { } m) return Default;
        if (direction > 0) return Steps.FirstOrDefault(s => s > m, Max);
        return Steps.LastOrDefault(s => s < m, Steps[0]);
    }

    /// <summary>`30m` / `1h` / `1h30m`。</summary>
    public static string Format(int minutes)
    {
        var h = minutes / 60;
        var m = minutes % 60;
        if (h == 0) return $"{m}m";
        return m == 0 ? $"{h}h" : $"{h}h{m:00}m";
    }
}

/// <summary>入れる先（今日・今週・あとで）の1つ。<see cref="Keywords"/> は <c>@</c> のあとに書ける言葉（先頭が表示名）。</summary>
public sealed record SlotInfo(PlanSlot Slot, string Label, IReadOnlyList<string> Keywords);

/// <summary>
/// 入れる先の一覧。画面の列・数字キー（1から順）・一行記法・候補はすべてこの並びから作る。
/// 入れる先を増やすときは <see cref="PlanSlot"/> に足して、ここに1行足す。
/// </summary>
public static class PlanSlots
{
    public static IReadOnlyList<SlotInfo> All { get; } =
    [
        new(PlanSlot.Today, "今日", ["今日", "きょう"]),
        new(PlanSlot.Week, "今週", ["今週", "こんしゅう"]),
        new(PlanSlot.Later, "あとで", ["あとで", "後で"]),
    ];

    public static SlotInfo Of(PlanSlot slot) => All.First(s => s.Slot == slot);

    public static string LabelOf(PlanSlot slot) => Of(slot).Label;

    /// <summary>並びの中の位置（0から）。</summary>
    public static int IndexOf(PlanSlot slot) => All.ToList().FindIndex(s => s.Slot == slot);

    /// <summary><c>@</c> のあとの言葉から。当てはまらなければ null。</summary>
    public static PlanSlot? FromKeyword(string word) =>
        All.FirstOrDefault(s => s.Keywords.Contains(word, StringComparer.Ordinal))?.Slot;
}

/// <summary>
/// さっと追加の一行記法。スペース（全角も）で区切った語のうち、次のものを取り出す。
/// <list type="bullet">
/// <item><c>~30m</c> / <c>~1h</c> / <c>~1.5h</c> / <c>~1h30m</c>（<c>〜</c> <c>～</c>、全角の数字も可）: 見積もり</item>
/// <item><c>&gt;名前</c>（<c>＞</c> も可）: まとまり</item>
/// <item><c>#名前</c> / <c>#名前/作業分類</c>（<c>＃</c> も可）: プロジェクトと作業分類</item>
/// <item>まとまり・プロジェクトの名前にスペースを入れるときは <c>_</c> で書く（<c>&gt;hibi_GUI化</c>）。<c>_</c> そのものは <c>\_</c></item>
/// <item><c>@今日</c> / <c>@今週</c> / <c>@あとで</c>（<see cref="PlanSlots"/>）: いつやるか</item>
/// <item><c>*毎日</c> / <c>*平日</c> / <c>*月水金</c> / <c>*毎月15日</c>（<see cref="RepeatPattern"/>）: 繰り返し</item>
/// </list>
/// 当てはまらない語はタイトルに残す。<c>\</c> で始めた語は記法として読まずにタイトルに残す（<c>\</c> は取る）。
/// 同じ種類を2回書いたら後のほうを使う。
/// </summary>
public static partial class CaptureLine
{
    public enum Problem
    {
        None,
        /// <summary>タイトルがない。</summary>
        NoTitle,
        /// <summary>見積もりが <see cref="Estimate.Max"/> を超える。</summary>
        TooLarge,
        /// <summary>まとまりかプロジェクトの名前が空（<c>&gt;_</c> など）。</summary>
        EmptyName,
    }

    /// <summary>取り出した結果。書かれていなかったものは null。</summary>
    public sealed record Result(string Title, int? EstimateMinutes, string? Project, string? Activity, string? Goal, PlanSlot? Slot,
        RepeatPattern? Repeat = null)
    {
        public Problem Problem =>
            Title.Length == 0 ? Problem.NoTitle
            : EstimateMinutes > Estimate.Max ? Problem.TooLarge
            : Goal is "" || Project is "" ? Problem.EmptyName
            : Problem.None;

        public bool IsValid => Problem == Problem.None;
    }

    public static Result Parse(string line)
    {
        int? estimate = null;
        string? project = null, activity = null, goal = null;
        PlanSlot? slot = null;
        RepeatPattern? repeat = null;
        var rest = new List<string>();

        foreach (var word in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length > 1 && word[0] == '\\') rest.Add(word[1..]);
            else if (AsEstimate(word) is { } e) estimate = e;
            else if (IsGoal(word)) goal = UnescapeName(word[1..]).Trim();
            else if (AsProject(word) is { } p)
                (project, activity) = (UnescapeName(p.Project).Trim(), p.Activity is null ? null : UnescapeName(p.Activity).Trim() is { Length: > 0 } a ? a : null);
            else if (AsSlot(word) is { } s) slot = s;
            else if (RepeatPattern.Parse(word) is { } r) repeat = r;
            else rest.Add(word);
        }
        return new Result(string.Join(' ', rest), estimate, project, activity, goal, slot, repeat);
    }

    /// <summary>1行に1つ。空の行は飛ばす。</summary>
    public static IReadOnlyList<Result> ParseLines(string text) =>
        text.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).Select(Parse).ToList();

    /// <summary>名前の <c>_</c> をスペースに、<c>\_</c> を <c>_</c> に戻す。</summary>
    internal static string UnescapeName(string name) => NameEscapes().Replace(name, m => m.Value == "_" ? " " : "_");

    /// <summary>名前を一行記法に書ける形にする（<c>_</c> は <c>\_</c>、スペースは <c>_</c>）。</summary>
    internal static string EscapeName(string name) => name.Replace("_", "\\_", StringComparison.Ordinal).Replace(' ', '_');

    [GeneratedRegex(@"\\_|_")]
    private static partial Regex NameEscapes();

    /// <summary>
    /// タスクを一行記法に戻す（編集するときの初めの値）。そのまま読み直すと同じ中身になるように、
    /// 記法に見えるタイトルの語は <c>\</c> を付け、名前の <c>_</c> は <c>\_</c> にする。
    /// </summary>
    public static string Format(TaskItem task, string? goalName, RepeatPattern? repeat = null)
    {
        var title = string.Join(' ', task.Title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w[0] == '\\' || IsMarkup(w) ? "\\" + w : w));
        var parts = new List<string> { title };
        if (task.EstimateMinutes is { } e) parts.Add("~" + Estimate.Format(e));
        if (goalName is not null) parts.Add(">" + EscapeName(goalName));
        if (task.Project is { } p) parts.Add("#" + EscapeName(p) + (task.Activity is { } a ? "/" + EscapeName(a) : ""));
        if (repeat is not null) parts.Add(repeat.Markup);
        return string.Join(' ', parts);
    }

    private static bool IsMarkup(string word) =>
        AsEstimate(word) is not null || IsGoal(word) || AsProject(word) is not null || AsSlot(word) is not null
        || RepeatPattern.Parse(word) is not null;

    private static bool IsGoal(string word) => word.Length > 1 && word[0] is '>' or '＞';

    // 全角（～ や １ や ｈ）は NFKC で半角にしてから合わせる。桁数を抑えて大きすぎる数は読まない
    [GeneratedRegex(@"^[~〜](?:([0-9]{1,3}(?:\.[0-9]{1,2})?)h)?(?:([0-9]{1,4})m)?$", RegexOptions.IgnoreCase)]
    private static partial Regex EstimatePattern();

    private static int? AsEstimate(string word)
    {
        var m = EstimatePattern().Match(word.Normalize(NormalizationForm.FormKC));
        if (!m.Success || (!m.Groups[1].Success && !m.Groups[2].Success)) return null;
        var hours = 0.0;
        var minutes = 0;
        if (m.Groups[1].Success && !double.TryParse(m.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out hours)) return null;
        if (m.Groups[2].Success && !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minutes)) return null;
        var total = (int)Math.Round(hours * 60) + minutes;
        return total > 0 ? total : null;
    }

    private static (string Project, string? Activity)? AsProject(string word)
    {
        if (word.Length < 2 || word[0] is not ('#' or '＃') || word[1..].All(char.IsDigit)) return null;
        var body = word[1..];
        var slash = body.IndexOfAny(['/', '／']);
        if (slash < 0) return (body, null);
        if (slash == 0) return null;
        var activity = body[(slash + 1)..];
        return (body[..slash], activity.Length == 0 ? null : activity);
    }

    private static PlanSlot? AsSlot(string word) =>
        word.Length > 1 && word[0] is '@' or '＠' ? PlanSlots.FromKeyword(word[1..]) : null;

    /// <summary>入れる先として読めなかった <c>@言葉</c>（タイトルに残ったもの）。</summary>
    public static IReadOnlyList<string> UnknownSlotWords(string line) =>
        line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 1 && w[0] is '@' or '＠' && AsSlot(w) is null)
            .Select(w => w[1..])
            .ToList();

    /// <summary>繰り返しとして読めなかった <c>*言葉</c>（タイトルに残ったもの）。</summary>
    public static IReadOnlyList<string> UnknownRepeatWords(string line) =>
        line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(RepeatPattern.LooksLikeRepeat)
            .ToList();
}
