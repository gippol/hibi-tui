using System.Globalization;

namespace Hibi.Desktop;

/// <summary>題字の横に出す日付。新聞の日付欄のように、和暦を漢数字で書く（例: 令和八年十二月五日 土曜日）。</summary>
internal static class KanjiDate
{
    private static readonly string[] Digits = ["〇", "一", "二", "三", "四", "五", "六", "七", "八", "九"];
    private static readonly JapaneseCalendar Calendar = new();
    private static readonly DateTimeFormatInfo Ja = CreateFormat();

    // 画面を出し直すたびに呼ばれるので、カルチャは一度だけ作る
    private static DateTimeFormatInfo CreateFormat()
    {
        var format = (DateTimeFormatInfo)new CultureInfo("ja-JP", useUserOverride: false).DateTimeFormat.Clone();
        format.Calendar = Calendar;
        return DateTimeFormatInfo.ReadOnly(format);
    }

    public static string Format(DateOnly day)
    {
        var date = day.ToDateTime(TimeOnly.MinValue);
        var era = Ja.GetEraName(Calendar.GetEra(date));
        var year = Calendar.GetYear(date);
        var yearText = year == 1 ? "元" : Number(year);
        var week = Ja.GetDayName(date.DayOfWeek);
        return $"{era}{yearText}年{Number(day.Month)}月{Number(day.Day)}日 {week}";
    }

    /// <summary>1〜99 を「十二」「二十五」のように書く。</summary>
    internal static string Number(int n)
    {
        if (n < 10) return Digits[n];
        var tens = n / 10;
        var ones = n % 10;
        return (tens == 1 ? "" : Digits[tens]) + "十" + (ones == 0 ? "" : Digits[ones]);
    }
}
