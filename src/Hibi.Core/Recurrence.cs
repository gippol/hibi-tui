using System.Globalization;

namespace Hibi.Core;

/// <summary>
/// iCalendar の繰り返し（RRULE）のうち、よく使う形だけ。<see cref="ICalendar"/> から使う。
/// FREQ=DAILY/WEEKLY/MONTHLY/YEARLY と INTERVAL・COUNT・UNTIL・BYDAY・BYMONTHDAY・WKST が分かる。
/// ほかの指定（BYSETPOS・BYMONTH・BYHOUR など）があれば <see cref="IsSupported"/> が false になり、最初の1回だけ出す。
/// </summary>
internal sealed class Recurrence
{
    private enum Frequency
    {
        Daily,
        Weekly,
        Monthly,
        Yearly,
    }

    /// <summary>BYDAY の1つ。<see cref="Ordinal"/> は `2TU` の 2 や `-1FR` の -1（なければ 0）。</summary>
    private readonly record struct WeekdayRule(int Ordinal, DayOfWeek Day);

    private Frequency _freq;
    private int _interval = 1;
    private int? _count;
    private string? _untilText;
    private List<WeekdayRule> _byDay = [];
    private List<int> _byMonthDay = [];
    private DayOfWeek _weekStart = DayOfWeek.Monday;
    private TimeZoneInfo _local = TimeZoneInfo.Local;

    public bool IsSupported { get; private set; } = true;

    /// <summary>
    /// 何周期先まで見るか。毎日の繰り返しを何十年分たどっても止まるように（10万日 ≒ 270年）。
    /// </summary>
    private const int MaxPeriods = 100_000;

    private static readonly string[] Known = ["FREQ", "INTERVAL", "COUNT", "UNTIL", "BYDAY", "BYMONTHDAY", "WKST"];

    public static Recurrence? Parse(string value, TimeZoneInfo local)
    {
        var r = new Recurrence { _local = local };
        var hasFreq = false;
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            var key = part[..eq].ToUpperInvariant();
            var v = part[(eq + 1)..];
            if (!Known.Contains(key))
            {
                r.IsSupported = false;
                continue;
            }
            switch (key)
            {
                case "FREQ":
                    switch (v.ToUpperInvariant())
                    {
                        case "DAILY": r._freq = Frequency.Daily; break;
                        case "WEEKLY": r._freq = Frequency.Weekly; break;
                        case "MONTHLY": r._freq = Frequency.Monthly; break;
                        case "YEARLY": r._freq = Frequency.Yearly; break;
                        default: return null; // HOURLY など: 繰り返しとしては扱わない
                    }
                    hasFreq = true;
                    break;
                case "INTERVAL" when int.TryParse(v, CultureInfo.InvariantCulture, out var n) && n > 0 && n <= 1000:
                    r._interval = n;
                    break;
                case "COUNT" when int.TryParse(v, CultureInfo.InvariantCulture, out var c) && c > 0:
                    r._count = c;
                    break;
                case "UNTIL":
                    r._untilText = v;
                    break;
                case "BYDAY":
                    var days = v.Split(',').Select(ParseWeekday).ToList();
                    if (days.Any(d => d is null)) r.IsSupported = false;
                    else r._byDay = days.Select(d => d!.Value).ToList();
                    break;
                case "BYMONTHDAY":
                    var mds = v.Split(',').Select(s => int.TryParse(s, CultureInfo.InvariantCulture, out var d) && d != 0 && Math.Abs(d) <= 31 ? d : (int?)null).ToList();
                    if (mds.Any(d => d is null)) r.IsSupported = false;
                    else r._byMonthDay = mds.Select(d => d!.Value).ToList();
                    break;
                case "WKST" when ParseWeekday(v) is { Ordinal: 0 } w:
                    r._weekStart = w.Day;
                    break;
                default:
                    r.IsSupported = false;
                    break;
            }
        }
        return hasFreq ? r : null; // FREQ のない RRULE は正しくないので、繰り返しとしては扱わない
    }

    private static WeekdayRule? ParseWeekday(string s)
    {
        s = s.Trim().ToUpperInvariant();
        if (s.Length < 2) return null;
        DayOfWeek? day = s[^2..] switch
        {
            "SU" => DayOfWeek.Sunday,
            "MO" => DayOfWeek.Monday,
            "TU" => DayOfWeek.Tuesday,
            "WE" => DayOfWeek.Wednesday,
            "TH" => DayOfWeek.Thursday,
            "FR" => DayOfWeek.Friday,
            "SA" => DayOfWeek.Saturday,
            _ => null,
        };
        if (day is null) return null;
        var ord = s[..^2];
        if (ord.Length == 0) return new WeekdayRule(0, day.Value);
        return int.TryParse(ord, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n != 0 && Math.Abs(n) <= 5
            ? new WeekdayRule(n, day.Value) : null;
    }

    /// <summary>
    /// 各回の開始（ローカルの壁時計）を、<paramref name="start"/> から <paramref name="to"/> の手前まで順に返す。
    /// 繰り返しは <paramref name="zone"/> の壁時計で数える（夏時間をまたいでも同じ時刻に始まる）。
    /// </summary>
    public IEnumerable<DateTimeOffset> Expand(DateTimeOffset start, TimeZoneInfo zone, DateTimeOffset to)
    {
        if (!IsSupported)
        {
            yield return start;
            yield break;
        }

        var first = TimeZoneInfo.ConvertTime(start, zone).DateTime;
        var time = first.TimeOfDay;
        var firstDay = DateOnly.FromDateTime(first);
        var emitted = 0;
        for (var period = 0; period < MaxPeriods; period++)
        {
            foreach (var day in DaysIn(firstDay, period))
            {
                if (day < firstDay) continue;
                var wall = day.ToDateTime(TimeOnly.FromTimeSpan(time));
                var at = ICalendar.InZone(wall, zone, _local);
                if (IsAfterUntil(wall, at) || at >= to) yield break;
                yield return at;
                if (++emitted >= _count) yield break;
            }
        }
    }

    private bool IsAfterUntil(DateTime wall, DateTimeOffset at)
    {
        if (_untilText is not { } u) return false;
        if (u.Length == 8 && DateTime.TryParseExact(u, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return wall.Date > d;
        var utc = u.EndsWith('Z');
        if (!DateTime.TryParseExact(utc ? u[..^1] : u, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return false;
        return utc ? at.UtcDateTime > t : wall > t;
    }

    /// <summary><paramref name="period"/> 番目（0から）の周期に入る日を、早い順に。</summary>
    private IEnumerable<DateOnly> DaysIn(DateOnly first, int period)
    {
        var n = period * _interval;
        // 日付の上限（9999年）を越える周期は見ない
        var daysPerPeriod = _freq switch { Frequency.Daily => 1, Frequency.Weekly => 7, Frequency.Monthly => 31, _ => 366 };
        if ((long)n * daysPerPeriod > DateOnly.MaxValue.DayNumber - first.DayNumber - 7) yield break;
        switch (_freq)
        {
            case Frequency.Daily:
            {
                var day = first.AddDays(n);
                if (Matches(day)) yield return day;
                break;
            }
            case Frequency.Weekly:
            {
                var weekStart = first.AddDays(-(((int)first.DayOfWeek - (int)_weekStart + 7) % 7)).AddDays(n * 7);
                for (var i = 0; i < 7; i++)
                {
                    var day = weekStart.AddDays(i);
                    if (_byDay.Count == 0 ? day.DayOfWeek == first.DayOfWeek : _byDay.Any(b => b.Day == day.DayOfWeek))
                        yield return day;
                }
                break;
            }
            case Frequency.Monthly:
            {
                var month = new DateOnly(first.Year, first.Month, 1).AddMonths(n);
                foreach (var day in DaysInMonth(month, first)) yield return day;
                break;
            }
            case Frequency.Yearly:
            {
                var year = first.Year + n;
                if (first.Day <= DateTime.DaysInMonth(year, first.Month)) yield return new DateOnly(year, first.Month, first.Day);
                break;
            }
        }
    }

    private SortedSet<DateOnly> DaysInMonth(DateOnly month, DateOnly first)
    {
        var length = DateTime.DaysInMonth(month.Year, month.Month);
        var days = new SortedSet<DateOnly>();
        if (_byMonthDay.Count > 0)
        {
            foreach (var d in _byMonthDay)
            {
                var day = d > 0 ? d : length + d + 1;
                if (day >= 1 && day <= length) days.Add(new DateOnly(month.Year, month.Month, day));
            }
            if (_byDay.Count > 0) days.RemoveWhere(d => _byDay.All(b => b.Day != d.DayOfWeek));
        }
        else if (_byDay.Count > 0)
        {
            foreach (var b in _byDay)
            {
                var all = Enumerable.Range(1, length).Select(i => new DateOnly(month.Year, month.Month, i)).Where(d => d.DayOfWeek == b.Day).ToList();
                if (b.Ordinal == 0) days.UnionWith(all);
                else
                {
                    var i = b.Ordinal > 0 ? b.Ordinal - 1 : all.Count + b.Ordinal;
                    if (i >= 0 && i < all.Count) days.Add(all[i]);
                }
            }
        }
        else if (first.Day <= length)
        {
            days.Add(new DateOnly(month.Year, month.Month, first.Day));
        }
        return days;
    }

    /// <summary>毎日の繰り返しに BYDAY・BYMONTHDAY が付いていれば、それで絞る。</summary>
    private bool Matches(DateOnly day)
    {
        if (_byDay.Count > 0 && _byDay.All(b => b.Day != day.DayOfWeek)) return false;
        if (_byMonthDay.Count > 0)
        {
            var length = DateTime.DaysInMonth(day.Year, day.Month);
            if (!_byMonthDay.Any(d => (d > 0 ? d : length + d + 1) == day.Day)) return false;
        }
        return true;
    }
}
