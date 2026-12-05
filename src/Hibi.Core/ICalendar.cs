using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Hibi.Core;

/// <summary>カレンダーの予定1件（繰り返しは1回ずつに分けたもの）。時刻は読むときに渡したタイムゾーンの壁時計。</summary>
public sealed record CalendarEvent(string Uid, string Title, DateTimeOffset Start, DateTimeOffset End)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// iCalendar（.ics, RFC 5545）から、時刻のある予定を取り出す。Google カレンダーのエクスポート（.ics か、それをまとめた .zip）を読むためのもの。
/// <list type="bullet">
/// <item>終日の予定・キャンセルされた予定・自分が「いいえ」と答えた予定（カレンダー名がメールアドレスのとき）は出さない</item>
/// <item>繰り返し（RRULE）は FREQ=DAILY/WEEKLY/MONTHLY/YEARLY と INTERVAL・COUNT・UNTIL・BYDAY・BYMONTHDAY を展開する。
/// EXDATE で消した回と、RECURRENCE-ID で動かした回も反映する。それ以外の指定（BYSETPOS など）がある繰り返しは最初の1回だけ出す</item>
/// <item>TZID は Windows と IANA のどちらの名前でもよい。分からない名前と、タイムゾーンのない時刻は <c>local</c> の時刻として読む</item>
/// </list>
/// </summary>
public static partial class ICalendar
{
    /// <summary>.ics か、.ics をまとめた .zip（Google のエクスポート）を読んで、<see cref="Events"/> と同じものを返す。</summary>
    public static IReadOnlyList<CalendarEvent> ReadFile(string path, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo local)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return Events(File.ReadAllText(path), from, to, local);

        var all = new List<CalendarEvent>();
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".ics", StringComparison.OrdinalIgnoreCase)))
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            all.AddRange(Events(reader.ReadToEnd(), from, to, local));
        }
        return Sorted(all);
    }

    /// <summary>
    /// <paramref name="from"/> 以上 <paramref name="to"/> 未満に始まる予定を、始まる順に返す。
    /// 同じ予定（UID と開始時刻が同じ）が何度出てきても1つにする。読めない行は飛ばす。
    /// </summary>
    public static IReadOnlyList<CalendarEvent> Events(string ics, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo local)
    {
        var lines = Unfold(ics).Select(ContentLine.Parse).OfType<ContentLine>().ToList();
        var owner = lines.FirstOrDefault(l => l.Name == "X-WR-CALNAME")?.Value is { } name && name.Contains('@', StringComparison.Ordinal)
            ? name : null;

        var events = new List<RawEvent>();
        RawEvent? current = null;
        var depth = 0; // VEVENT の中の VALARM などを飛ばす
        foreach (var line in lines)
        {
            if (line.Name == "BEGIN")
            {
                if (current is not null) depth++;
                else if (line.Value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase)) current = new RawEvent();
            }
            else if (line.Name == "END")
            {
                if (current is null) continue;
                if (depth > 0) depth--;
                else
                {
                    events.Add(current);
                    current = null;
                }
            }
            else if (current is not null && depth == 0)
            {
                current.Lines.Add(line);
            }
        }

        var result = new List<CalendarEvent>();
        var moved = events.Where(e => e.Get("RECURRENCE-ID") is not null).ToList();
        // RECURRENCE-ID で動かした回（元の開始時刻）は、動かした先のほうを出す。UID ごとに元の開始時刻を集めておく
        var overriddenByUid = moved
            .Select(m => (Uid: m.Get("UID")?.Value, At: ParseTime(m.Get("RECURRENCE-ID")!, local)))
            .Where(x => x.Uid is not null && x.At is not null)
            .ToLookup(x => x.Uid!, x => x.At!.Value);
        foreach (var e in events.Except(moved))
        {
            if (Read(e, local, owner) is not { } ev) continue;
            var uid = ev.Uid;
            var overridden = overriddenByUid[uid].ToHashSet();
            foreach (var start in ev.Starts(to))
            {
                if (overridden.Contains(start)) continue;
                if (start >= from && start < to) result.Add(new CalendarEvent(uid, ev.Title, start, start + ev.Duration));
            }
        }
        foreach (var m in moved)
        {
            if (Read(m, local, owner) is not { } ev) continue;
            if (ev.Start >= from && ev.Start < to) result.Add(new CalendarEvent(ev.Uid, ev.Title, ev.Start, ev.Start + ev.Duration));
        }
        return Sorted(result);
    }

    private static List<CalendarEvent> Sorted(IEnumerable<CalendarEvent> events) =>
        events.DistinctBy(e => (e.Uid, e.Start)).OrderBy(e => e.Start).ThenBy(e => e.Title, StringComparer.Ordinal).ToList();

    // ---------- 1件の予定 ----------

    private sealed class RawEvent
    {
        public List<ContentLine> Lines { get; } = [];

        public ContentLine? Get(string name) => Lines.FirstOrDefault(l => l.Name == name);
    }

    /// <summary>読み取った予定。繰り返しなら <see cref="Starts"/> で各回の開始を出す。</summary>
    private sealed record Parsed(string Uid, string Title, DateTimeOffset Start, TimeSpan Duration, Recurrence? Rule, HashSet<DateTimeOffset> Excluded, TimeZoneInfo Zone)
    {
        public IEnumerable<DateTimeOffset> Starts(DateTimeOffset to) =>
            Rule is null ? [Start] : Rule.Expand(Start, Zone, to).Where(s => !Excluded.Contains(s));
    }

    private static Parsed? Read(RawEvent e, TimeZoneInfo local, string? owner)
    {
        if (e.Get("DTSTART") is not { } dtStart || dtStart.IsDateOnly) return null; // 終日の予定は出さない
        if (e.Get("STATUS")?.Value.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase) == true) return null;
        if (owner is not null && e.Lines.Any(l => l.Name == "ATTENDEE"
                && l.Value.EndsWith(owner, StringComparison.OrdinalIgnoreCase)
                && l.Param("PARTSTAT")?.Equals("DECLINED", StringComparison.OrdinalIgnoreCase) == true))
            return null;
        if (ParseTime(dtStart, local) is not { } start) return null;

        var duration = TimeSpan.Zero;
        if (e.Get("DTEND") is { } dtEnd && ParseTime(dtEnd, local) is { } end) duration = end - start;
        else if (e.Get("DURATION") is { } d && ParseDuration(d.Value) is { } dur) duration = dur;
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;

        var title = Unescape(e.Get("SUMMARY")?.Value ?? "").Trim();
        if (title.Length == 0) title = "（タイトルなし）";

        var zone = ZoneOf(dtStart, local);
        var excluded = new HashSet<DateTimeOffset>();
        foreach (var ex in e.Lines.Where(l => l.Name == "EXDATE"))
        {
            foreach (var v in ex.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (ParseTime(ex with { Value = v }, local) is { } t) excluded.Add(t);
            }
        }
        var rule = e.Get("RRULE") is { } r ? Recurrence.Parse(r.Value, local) : null;
        return new Parsed(e.Get("UID")?.Value ?? $"{title}@{start:O}", title, start, duration, rule, excluded, zone);
    }

    // ---------- 時刻 ----------

    private static TimeZoneInfo ZoneOf(ContentLine line, TimeZoneInfo local)
    {
        if (line.Value.EndsWith('Z')) return TimeZoneInfo.Utc;
        if (line.Param("TZID") is not { } id) return local;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return local;
        }
    }

    /// <summary>DTSTART などの時刻を <paramref name="local"/> の壁時計で返す。日付だけなら 0 時。読めなければ null。</summary>
    private static DateTimeOffset? ParseTime(ContentLine line, TimeZoneInfo local)
    {
        var v = line.Value.Trim();
        if (DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return InZone(date, local, local);
        var utc = v.EndsWith('Z');
        if (!DateTime.TryParseExact(utc ? v[..^1] : v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            return null;
        return InZone(t, utc ? TimeZoneInfo.Utc : ZoneOf(line, local), local);
    }

    /// <summary><paramref name="zone"/> の壁時計 <paramref name="wall"/> を、<paramref name="local"/> の壁時計に直す。</summary>
    internal static DateTimeOffset InZone(DateTime wall, TimeZoneInfo zone, TimeZoneInfo local)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        var at = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        return TimeZoneInfo.ConvertTime(at, local);
    }

    /// <summary>`PT1H30M` / `P1D` / `PT45M` など。</summary>
    private static TimeSpan? ParseDuration(string value)
    {
        var m = DurationPattern().Match(value.Trim());
        if (!m.Success) return null;
        int N(string g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        var d = new TimeSpan(N("w") * 7 + N("d"), N("h"), N("m"), N("s"));
        return m.Groups["neg"].Success ? -d : d;
    }

    [GeneratedRegex(@"^(?<neg>-)?\+?P(?:(?<w>\d+)W)?(?:(?<d>\d+)D)?(?:T(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+)S)?)?$")]
    private static partial Regex DurationPattern();

    // ---------- 行 ----------

    /// <summary>折り返した行（次の行が空白で始まる）をつなげる。</summary>
    private static IEnumerable<string> Unfold(string ics)
    {
        var sb = new StringBuilder();
        foreach (var raw in ics.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t'))
            {
                sb.Append(raw, 1, raw.Length - 1);
                continue;
            }
            if (sb.Length > 0) yield return sb.ToString();
            sb.Clear().Append(raw.TrimEnd('\r'));
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>`\n` `\,` `\;` `\\` を元に戻す。</summary>
    private static string Unescape(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                i++;
                sb.Append(text[i] is 'n' or 'N' ? '\n' : text[i]);
            }
            else sb.Append(text[i]);
        }
        return sb.ToString();
    }

    /// <summary>`NAME;PARAM=値;PARAM="値":VALUE` の1行。</summary>
    private sealed record ContentLine(string Name, IReadOnlyDictionary<string, string> Params, string Value)
    {
        public string? Param(string name) => Params.TryGetValue(name, out var v) ? v : null;

        public bool IsDateOnly =>
            Param("VALUE")?.Equals("DATE", StringComparison.OrdinalIgnoreCase) == true || Value.Trim().Length == 8;

        public static ContentLine? Parse(string line)
        {
            var quoted = false;
            var colon = -1;
            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (line[i] == ':' && !quoted)
                {
                    colon = i;
                    break;
                }
            }
            if (colon <= 0) return null;

            var head = line[..colon].Split(';');
            var ps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in head.Skip(1))
            {
                var eq = p.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0) ps[p[..eq]] = p[(eq + 1)..].Trim('"');
            }
            return new ContentLine(head[0].ToUpperInvariant(), ps, line[(colon + 1)..]);
        }
    }
}
