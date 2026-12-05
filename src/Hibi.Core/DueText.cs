using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Hibi.Core;

/// <summary>
/// 期限の書き方（hibi-desktop の書き直す窓）。全角の数字・記号も読む。
/// <list type="bullet">
/// <item>空: 期限なし</item>
/// <item><c>今日</c> / <c>明日</c>（<c>きょう</c> <c>あした</c> も可）</item>
/// <item><c>12/8</c> / <c>12-8</c> / <c>12月8日</c>: 今年のその日。今日より前なら来年</item>
/// <item><c>2026-12-08</c> / <c>2026/12/8</c> / <c>2026年12月8日</c></item>
/// </list>
/// </summary>
public static partial class DueText
{
    /// <summary>読めれば true（空なら <paramref name="due"/> は null）。読めなければ false。</summary>
    public static bool TryParse(string? text, DateOnly today, out DateOnly? due)
    {
        due = null;
        var s = (text ?? "").Normalize(NormalizationForm.FormKC).Trim();
        if (s.Length == 0) return true;
        switch (s)
        {
            case "今日" or "きょう":
                due = today;
                return true;
            case "明日" or "あした":
                due = today.AddDays(1);
                return true;
        }

        var m = DatePattern().Match(s);
        if (!m.Success) m = KanjiPattern().Match(s);
        if (!m.Success) return false;
        var month = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture);
        if (m.Groups["y"].Success)
        {
            due = TryDate(int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture), month, day);
            return due is not null;
        }
        // 年がなければ今年。今日より前なら来年（これから先の期限を書くことが多いので）
        var thisYear = TryDate(today.Year, month, day);
        due = thisYear < today ? TryDate(today.Year + 1, month, day) : thisYear;
        return due is not null;
    }

    /// <summary>入力欄に入れる形。読み直して同じ日になるなら <c>12/8</c>、ならなければ（過ぎた日・来年より先）<c>2026-12-08</c>。</summary>
    public static string ToInput(DateOnly due, DateOnly today)
    {
        var shortText = $"{due.Month}/{due.Day}";
        return TryParse(shortText, today, out var back) && back == due
            ? shortText
            : due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>一覧に出す短い形: <c>今日</c> / <c>明日</c> / <c>12/8</c>（年が違えば <c>2027/1/5</c>）。</summary>
    public static string Label(DateOnly due, DateOnly today) =>
        due == today ? "今日"
        : due == today.AddDays(1) ? "明日"
        : due.Year == today.Year ? $"{due.Month}/{due.Day}"
        : $"{due.Year}/{due.Month}/{due.Day}";

    private static DateOnly? TryDate(int y, int m, int d) =>
        y is >= 1 and <= 9999 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d) : null;

    [GeneratedRegex(@"^(?:(?<y>[0-9]{4})[-/.])?(?<m>[0-9]{1,2})[-/.](?<d>[0-9]{1,2})$")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"^(?:(?<y>[0-9]{4})年)?(?<m>[0-9]{1,2})月(?<d>[0-9]{1,2})日?$")]
    private static partial Regex KanjiPattern();
}
