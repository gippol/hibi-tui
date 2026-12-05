using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hibi.Core;

/// <summary>
/// タスクを JSON から取り込む（LLM に作ってもらったタスク案など）。形は <see cref="Prompt"/> に書いたとおり:
/// <code>
/// [ { "title": "登録 API を実装する", "estimate": "2h", "goal": "ユーザー登録", "project": "webapp", "activity": "実装",
///     "slot": "week", "due": "2027-01-10", "priority": "high", "repeat": "平日", "memo": "..." } ]
/// </code>
/// 配列のほか <c>{ "tasks": [...] }</c> も読む。前後の文や <c>```json</c> の囲みは飛ばす。
/// 書いていない項目は、見積もり <see cref="Estimate.Default"/>・入れる先は呼ぶ側の既定・期限なし・優先度は普通。
/// </summary>
public static class TaskJson
{
    /// <summary>1件分。読めなければ <see cref="Problem"/> に理由（そのときの <see cref="Line"/> は読めたところまで）。</summary>
    public sealed record Item(CaptureLine.Result Line, TaskDetails Details, string? Problem)
    {
        public bool IsValid => Problem is null;
    }

    /// <summary>全体を読んだ結果。JSON として読めなければ <see cref="Error"/>。</summary>
    public sealed record ReadResult(IReadOnlyList<Item> Items, string? Error);

    public static ReadResult Read(string text, DateOnly today)
    {
        string? firstError = null;
        foreach (var json in Candidates(text))
        {
            JsonDocument doc;
            try
            {
                // 値を1つだけ読む（後ろに説明の文が続いていてもよい）
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json),
                    new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                doc = JsonDocument.ParseValue(ref reader);
            }
            catch (JsonException ex)
            {
                firstError ??= $"JSON として読めません: {ex.Message}";
                continue;
            }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && TryGet(root, "tasks", out var tasks)) root = tasks;
                // タスクの配列に見えるもの（{ } を1つ以上含む配列）だけを採る。
                // 前の説明の「[注意]」や、壊れた JSON の中のメモの「- [ ]」を、タスクの配列と間違えないため
                if (root.ValueKind == JsonValueKind.Array && root.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object))
                    return new(root.EnumerateArray().Select(e => ReadItem(e, today)).ToList(), null);
                firstError ??= "タスクの配列（[ { ... } ]）が見つかりません";
            }
        }
        return new([], firstError ?? "JSON が見つかりません（[ で始まる配列を貼ってください）");
    }

    /// <summary>これより多くの [ { の位置は試さない（とても長い文を貼られたとき）。</summary>
    private const int MaxCandidates = 100;

    /// <summary>
    /// JSON の始まりかもしれない位置（[ か {）から後ろの文を、前から順に。
    /// ``` の囲みがあれば、[ か { を含む最初の囲みの中だけを見る。
    /// </summary>
    private static IEnumerable<string> Candidates(string text)
    {
        var body = FencedBlocks(text).FirstOrDefault(b => b.IndexOfAny(['[', '{']) >= 0) ?? text;
        var start = body.IndexOfAny(['[', '{']);
        for (var n = 0; start >= 0 && n < MaxCandidates; n++)
        {
            yield return body[start..];
            start = body.IndexOfAny(['[', '{'], start + 1);
        }
    }

    /// <summary>``` で囲んだ部分の中身（``` の行の残り、```json などは除く）。閉じていなければ最後まで。</summary>
    private static IEnumerable<string> FencedBlocks(string text)
    {
        const string Fence = "```";
        var at = 0;
        while (text.IndexOf(Fence, at, StringComparison.Ordinal) is var open and >= 0)
        {
            var bodyStart = text.IndexOf('\n', open);
            if (bodyStart < 0) yield break;
            var close = text.IndexOf(Fence, bodyStart, StringComparison.Ordinal);
            if (close < 0)
            {
                yield return text[bodyStart..];
                yield break;
            }
            yield return text[bodyStart..close];
            at = close + Fence.Length;
        }
    }

    private static Item ReadItem(JsonElement e, DateOnly today)
    {
        var empty = new CaptureLine.Result("", null, null, null, null, null);
        var none = new TaskDetails(null, null, TaskPriority.Normal);
        if (e.ValueKind != JsonValueKind.Object) return new(empty, none, "タスクは { ... } で書きます");

        var problems = new List<string>();
        var title = Collapse(Text(e, "title"));
        if (title.Length == 0) problems.Add("タイトル（title）がありません");

        int? estimate = null;
        // null や空の文字列は書いていないのと同じ
        if (TryGet(e, "estimate", out var est) && est.ValueKind != JsonValueKind.Null
            && !(est.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(est.GetString())))
        {
            estimate = ReadEstimate(est);
            if (estimate is null) problems.Add($"見積もり「{Raw(est)}」は読めません（30m・1h・1.5h のように書きます）");
            else if (estimate > Estimate.Max) problems.Add($"見積もりは {Estimate.Format(Estimate.Max)} までです（分けてください）");
        }

        var goal = Name(Text(e, "goal"));
        var project = Name(Text(e, "project"));
        var activity = Name(Text(e, "activity"));
        // "project": "webapp/実装" とも書ける
        if (project is { } label && activity is null && label.IndexOfAny(['/', '／']) is var slash and > 0)
            (project, activity) = (Name(label[..slash]), Name(label[(slash + 1)..]));
        if (project is null) activity = null;

        PlanSlot? slot = null;
        if (Text(e, "slot") is { Length: > 0 } s)
        {
            slot = ReadSlot(s);
            if (slot is null) problems.Add($"入れる先「{s}」は読めません（today・week・later）");
        }

        DateOnly? due = null;
        if (Text(e, "due") is { Length: > 0 } d && !DueText.TryParse(d, today, out due))
            problems.Add($"期限「{d}」は読めません（2027-01-10 のように書きます）");

        var priority = TaskPriority.Normal;
        if (Text(e, "priority") is { Length: > 0 } p)
        {
            if (ReadPriority(p) is { } pr) priority = pr;
            else problems.Add($"優先度「{p}」は読めません（high・normal・low）");
        }

        RepeatPattern? repeat = null;
        if (Text(e, "repeat") is { Length: > 0 } rp)
        {
            repeat = ReadRepeat(rp);
            if (repeat is null) problems.Add($"繰り返し「{rp}」は読めません（毎日・平日・月水金・毎月15日）");
        }

        var line = new CaptureLine.Result(title, estimate, project, activity, goal, slot, repeat);
        var details = new TaskDetails(Memo(e), due, priority);
        return new(line, details, problems.Count == 0 ? null : string.Join("。", problems));
    }

    private static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        // LLM が "Title" のように書いても読む
        foreach (var prop in e.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>文字列か数の値。なければ null。</summary>
    private static string? Text(JsonElement e, string name) =>
        TryGet(e, name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!.Trim(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        } : null;

    private static string Raw(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText();

    private static string Collapse(string? s) =>
        string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? Name(string? s) => Collapse(s) is { Length: > 0 } n ? n : null;

    /// <summary>メモ。文字列のほか、文字列の配列（1要素が1行）も読む。</summary>
    private static string? Memo(JsonElement e)
    {
        if (!TryGet(e, "memo", out var v)) return null;
        var text = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Array => string.Join("\n", v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())),
            _ => null,
        };
        text = text?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>
    /// 数なら分。文字列なら一行記法の見積もり（<c>30m</c> <c>1.5h</c> <c>~1h</c>）、<c>1時間30分</c> <c>45min</c>、
    /// 数だけなら分。
    /// </summary>
    private static int? ReadEstimate(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number)
            return e.TryGetDouble(out var n) && n > 0 && n <= 10000 ? (int)Math.Ceiling(n) : null;
        if (e.ValueKind != JsonValueKind.String) return null;
        var s = string.Concat(e.GetString()!.Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant()
            .Replace("時間", "h", StringComparison.Ordinal)
            .Replace("分", "m", StringComparison.Ordinal)
            .Replace("min", "m", StringComparison.Ordinal);
        if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
            return minutes > 0 ? minutes : null;
        if (s.StartsWith('~') || s.StartsWith('〜')) s = s[1..];
        return CaptureLine.Parse("~" + s).EstimateMinutes is > 0 and var m ? m : null;
    }

    private static PlanSlot? ReadSlot(string s) => s.ToLowerInvariant() switch
    {
        "today" => PlanSlot.Today,
        "week" or "thisweek" or "this week" => PlanSlot.Week,
        "later" => PlanSlot.Later,
        _ => PlanSlots.FromKeyword(s.TrimStart('@')),
    };

    /// <summary>一行記法の <c>*</c> のあと（毎日・平日・月水金・毎月15日。<c>*</c> を付けてもよい）か、daily・weekdays。</summary>
    private static RepeatPattern? ReadRepeat(string s) => s.ToLowerInvariant() switch
    {
        "daily" or "everyday" or "every day" => RepeatPattern.Daily,
        "weekdays" or "weekday" => RepeatPattern.Weekdays,
        _ => RepeatPattern.Parse(s[0] is '*' or '＊' ? s : "*" + s),
    };

    private static TaskPriority? ReadPriority(string s) => s.ToLowerInvariant() switch
    {
        "high" or "高" => TaskPriority.High,
        "normal" or "普通" or "medium" or "中" => TaskPriority.Normal,
        "low" or "低" => TaskPriority.Low,
        _ => null,
    };

    /// <summary>
    /// LLM に渡す頼み方。<paramref name="goals"/> と <paramref name="projects"/> は今あるまとまり・プロジェクトの名前
    /// （同じ名前を使ってもらうため。空でもよい）。
    /// </summary>
    public static string Prompt(DateOnly today, IEnumerable<string> goals, IEnumerable<string> projects)
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("## やりたいこと");
        sb.AppendLine("（ここに書く。例: ユーザー登録機能を作るタスクに分けて。リリースは 2027-01-15。1日にタスクに使えるのは5時間くらい）");
        sb.AppendLine();
        sb.AppendLine("## 出力の決まり");
        sb.AppendLine("上のやりたいことを、タスク管理アプリに取り込むタスクの一覧にしてください。");
        sb.AppendLine("出力は次の形の JSON の配列だけを、json のコードブロックで書いてください。説明の文は要りません。");
        sb.AppendLine();
        sb.AppendLine("```json");
        sb.AppendLine("""
            [
              {
                "title": "登録 API のバリデーションを実装する",
                "estimate": "2h",
                "goal": "ユーザー登録",
                "project": "webapp",
                "activity": "実装",
                "slot": "week",
                "due": "2027-01-10",
                "priority": "normal",
                "memo": "- [ ] メールアドレスの形式と重複を確かめる\n- [ ] エラーのときのレスポンスを決める"
              }
            ]
            """);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("- title（必須）: 何をするか。具体的に、終わったと分かる書き方で");
        sb.AppendLine("- estimate: 見積もり。15m・30m・1h・1.5h・2h・3h・4h のどれか。4h を超えるものは分ける");
        sb.AppendLine("- goal: まとまり（いくつかのタスクで終わらせる目標。例: 機能やリリース）");
        sb.AppendLine("- project / activity: プロジェクトと作業分類（例: 設計・実装・テスト・レビュー）");
        sb.AppendLine("- slot: いつやるか。today（今日）・week（今週）・later（あとで）。今週やれる量だけ week にし、残りは later");
        sb.AppendLine("- due: 期限（YYYY-MM-DD）。本当に締め切りのあるものだけ。なければ書かない");
        sb.AppendLine("- priority: high・normal・low。なければ書かない（普通）");
        sb.AppendLine("- repeat: 決まった日に繰り返しやるもの（毎朝の確認・週次の振り返りなど）だけ。毎日・平日・月水金（曜日を並べる）・毎月15日 のどれかの形。なければ書かない");
        sb.AppendLine("- memo: 手順・参考資料・URL など。Markdown（- [ ] のチェックも可）。改行は \\n");
        sb.AppendLine("- やる順に並べる（設計 → 実装 → テスト → レビューなど。前のタスクが終わらないとできないものは後ろに。取り込むとこの順に並ぶ）");
        sb.AppendLine(c, $"- 今日は {today.ToString("yyyy-MM-dd", c)}（{BusinessDayCalendar.JaWeekday(today)}）");

        var g = goals.Where(n => n.Length > 0).Distinct().ToList();
        var p = projects.Where(n => n.Length > 0).Distinct().ToList();
        if (g.Count > 0) sb.AppendLine(c, $"- 今あるまとまり（合うものはこの名前を使う）: {string.Join("、", g)}");
        if (p.Count > 0) sb.AppendLine(c, $"- 今あるプロジェクト（合うものはこの名前を使う）: {string.Join("、", p)}");
        return sb.ToString();
    }
}
