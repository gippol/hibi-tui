using System.Globalization;
using System.Text;

namespace Hibi.Core;

/// <summary>
/// 作業記録の1行を、日付・開始・終了の3つの欄から読む（GUI の作業記録の編集）。
/// <list type="bullet">
/// <item>日付: <c>2026-12-05</c> / <c>2026/12/5</c> / <c>12/5</c>（年を書かなければ、今日より後にならない年）</item>
/// <item>時刻: <c>9:30</c> / <c>09:30</c>。全角で書いてもよい</item>
/// <item>終了が開始より前なら翌日（<see cref="WorkLogText.MaxImplicitOvernight"/> まで）。終了が空なら計測中</item>
/// <item>終了は日付つき（<c>12/5 8:00</c>）でも書ける。それより長く日をまたぐ記録はこの形で出す</item>
/// </list>
/// </summary>
public static class WorkLogRow
{
    public static WorkLog Parse(string date, string start, string end, DateTimeOffset now, Func<DateTime, TimeSpan> offset)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        var day = ParseDate(date, today);
        var s = day.ToDateTime(ParseClock(start, "開始時刻"));
        DateTime? e = null;
        var endText = end.Normalize(NormalizationForm.FormKC).Trim();
        if (endText.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var endDate, var endClock])
        {
            var et = ParseDate(endDate, today).ToDateTime(ParseClock(endClock, "終了時刻"));
            if (et <= s) throw new FormatException("終了時刻を開始時刻より後にしてください。");
            e = et;
        }
        else if (endText.Length > 0)
        {
            var et = day.ToDateTime(ParseClock(endText, "終了時刻"));
            if (et == s) throw new FormatException("終了時刻を開始時刻より後にしてください。");
            if (et < s)
            {
                et = et.AddDays(1);
                if (et - s > WorkLogText.MaxImplicitOvernight)
                    throw new FormatException("終了時刻が開始時刻より前です。");
            }
            e = et;
        }
        return new WorkLog
        {
            Start = new DateTimeOffset(s, offset(s)),
            End = e is { } ev ? new DateTimeOffset(ev, offset(ev)) : null,
        };
    }

    /// <summary>
    /// 行の欄に出す形（日付・開始・終了）。計測中なら終了は空。
    /// 終了は時刻だけで、日をまたいで <see cref="WorkLogText.MaxImplicitOvernight"/> より長いときだけ日付をつける。
    /// </summary>
    public static (string Date, string Start, string End) Format(WorkLog log)
    {
        var end = log.End is not { } e ? ""
            : e.Date != log.Start.Date && e - log.Start > WorkLogText.MaxImplicitOvernight
                ? e.ToString("M/d HH:mm", CultureInfo.InvariantCulture)
                : e.ToString("HH:mm", CultureInfo.InvariantCulture);
        return (log.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), log.Start.ToString("HH:mm", CultureInfo.InvariantCulture), end);
    }

    private static DateOnly ParseDate(string text, DateOnly today)
    {
        var s = text.Normalize(NormalizationForm.FormKC).Trim();
        if (DateOnly.TryParseExact(s, ["yyyy-M-d", "yyyy/M/d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var full))
            return full;
        if (DateOnly.TryParseExact(s, ["M/d", "M-d"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var md))
        {
            var d = new DateOnly(today.Year, md.Month, md.Day);
            return d > today ? d.AddYears(-1) : d;
        }
        throw new FormatException("日付は 2026-12-05 か 12/5 の形で入力してください。");
    }

    private static TimeOnly ParseClock(string text, string what)
    {
        var s = text.Normalize(NormalizationForm.FormKC).Trim();
        return TimeOnly.TryParseExact(s, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t
            : throw new FormatException($"{what}は 9:30 の形で入力してください。");
    }
}
