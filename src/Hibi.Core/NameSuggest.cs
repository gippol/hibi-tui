using System.Text;
using System.Text.RegularExpressions;

namespace Hibi.Core;

/// <summary>一行記法で名前を書くところ。</summary>
public enum NameKind
{
    /// <summary><c>&gt;名前</c></summary>
    Goal,
    /// <summary><c>#名前</c></summary>
    Project,
    /// <summary><c>#プロジェクト/名前</c></summary>
    Activity,
    /// <summary><c>@入れる先</c></summary>
    Slot,
}

/// <summary>
/// カーソルのところで書いている名前。<see cref="Start"/> から <see cref="Length"/> 文字が名前の部分（記号は含まない）。
/// <see cref="Typed"/> はカーソルまでに打った名前（<c>_</c> はスペースに戻したもの）。
/// </summary>
public sealed record NameToken(NameKind Kind, int Start, int Length, string Typed);

/// <summary>さっと追加で、まとまり・プロジェクト・作業分類の名前を補う。</summary>
public static partial class NameSuggest
{
    /// <summary>カーソル（<paramref name="caret"/>）が名前を書いているところにあれば、その場所。なければ null。</summary>
    public static NameToken? TokenAt(string text, int caret)
    {
        if (caret < 1 || caret > text.Length) return null;
        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1])) start--;
        var end = caret;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        if (caret - start < 1) return null;

        var mark = text[start];
        if (mark is '>' or '＞') return Make(NameKind.Goal, start + 1, end);
        if (mark is '@' or '＠') return Make(NameKind.Slot, start + 1, end);
        if (mark is not ('#' or '＃')) return null;

        var slash = text.IndexOfAny(['/', '／'], start + 1, end - start - 1);
        if (slash < 0) return Make(NameKind.Project, start + 1, end);
        return caret > slash ? Make(NameKind.Activity, slash + 1, end) : Make(NameKind.Project, start + 1, slash);

        NameToken Make(NameKind kind, int from, int to) =>
            new(kind, from, to - from, Unescape(text[from..Math.Max(from, Math.Min(caret, to))]));
    }

    /// <summary>
    /// 打った文字に合う名前。先頭が合うもの、途中に含むものの順で、どちらも <paramref name="names"/> の並びのまま。
    /// 全角半角・大文字小文字・スペースの違いは無視する。
    /// </summary>
    public static IReadOnlyList<string> Filter(IEnumerable<string> names, string typed, int max = 8)
    {
        var key = LooseKey(typed);
        var list = names.Distinct(StringComparer.Ordinal).ToList();
        return list.Where(n => LooseKey(n).StartsWith(key, StringComparison.Ordinal))
            .Concat(list.Where(n => !LooseKey(n).StartsWith(key, StringComparison.Ordinal) && LooseKey(n).Contains(key, StringComparison.Ordinal)))
            .Take(max)
            .ToList();
    }

    /// <summary>
    /// <paramref name="name"/> が新しい名前で、書き違いらしい既存の名前があればそれ。まったく同じものがあれば null。
    /// 表記だけ違うもの（全角半角・大文字小文字・空白）、数文字だけ違うもの（4文字以上なら2文字、それより短ければ1文字まで）の順に探す。
    /// </summary>
    public static string? Similar(IEnumerable<string> names, string name)
    {
        var list = names.ToList();
        var n = name.Trim();
        if (n.Length == 0 || list.Contains(n, StringComparer.Ordinal)) return null;
        if (TaskService.FindSimilarName(list, n) is { } loose) return loose;

        var key = LooseKey(n);
        return list
            .Select(x => (Name: x, Distance: Distance(LooseKey(x), key), Min: Math.Min(LooseKey(x).Length, key.Length)))
            .Where(x => x.Min >= 2 && x.Distance <= (x.Min >= 4 ? 2 : 1))
            .OrderBy(x => x.Distance)
            .Select(x => x.Name)
            .FirstOrDefault();
    }

    /// <summary>名前を一行記法に書ける形にする（<c>_</c> は <c>\_</c>、スペースは <c>_</c>）。</summary>
    public static string Escape(string name) => CaptureLine.EscapeName(name);

    private static string Unescape(string name) => CaptureLine.UnescapeName(name);

    /// <summary>名前の部分を <paramref name="name"/> に置き換える。後ろが行の終わりならスペースを足す。新しい文と、カーソルを置く位置。</summary>
    public static (string Text, int Caret) Insert(string text, NameToken token, string name)
    {
        var escaped = Escape(name);
        var end = token.Start + token.Length;
        var atLineEnd = end >= text.Length || text[end] is '\r' or '\n';
        var insert = escaped + (atLineEnd && token.Kind != NameKind.Project ? " " : "");
        var result = string.Concat(text.AsSpan(0, token.Start), insert, text.AsSpan(end));
        return (result, token.Start + insert.Length);
    }

    /// <summary>
    /// 1行の中のまとまり（プロジェクト）の名前を置き換える。2つ書いてあれば後のほう（読み取りで使うほう）。
    /// 入れる先（<see cref="NameKind.Slot"/>）は、読めなかった <c>@言葉</c> を置き換える。
    /// </summary>
    public static string ReplaceName(string line, NameKind kind, string newName)
    {
        var parts = Words().Split(line);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var w = parts[i];
            if (kind == NameKind.Goal && w.Length > 1 && w[0] is '>' or '＞')
            {
                parts[i] = w[0] + Escape(newName);
                return string.Concat(parts);
            }
            if (kind == NameKind.Slot && w.Length > 1 && w[0] is '@' or '＠' && PlanSlots.FromKeyword(w[1..]) is null)
            {
                parts[i] = "@" + newName;
                return string.Concat(parts);
            }
            if (kind == NameKind.Project && w.Length > 1 && w[0] is '#' or '＃' && !w[1..].All(char.IsDigit))
            {
                var slash = w.IndexOfAny(['/', '／']);
                parts[i] = "#" + Escape(newName) + (slash > 1 ? w[slash..] : "");
                return string.Concat(parts);
            }
        }
        return line;
    }

    [GeneratedRegex(@"(\s+)")]
    private static partial Regex Words();

    private static string LooseKey(string s) =>
        string.Concat(Unescape(s).Normalize(NormalizationForm.FormKC).Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();

    /// <summary>何文字直せば同じになるか（レーベンシュタイン距離）。</summary>
    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
