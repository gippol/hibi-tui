namespace Hibi.Core.Tests;

public class ICalendarTests
{
    private static readonly TimeZoneInfo Jst = TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST");

    private static DateTimeOffset At(int y, int mo, int d, int h = 0, int mi = 0) => FakeClock.At(y, mo, d, h, mi);

    private static string Calendar(params string[] events) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:me@example.com\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";

    private static string Event(string body) => "BEGIN:VEVENT\r\n" + body.Replace("\n", "\r\n", StringComparison.Ordinal) + "END:VEVENT\r\n";

    private static IReadOnlyList<CalendarEvent> Read(string ics, DateTimeOffset from, DateTimeOffset to) =>
        ICalendar.Events(ics, from, to, Jst);

    [Fact]
    public void 時刻のある予定を読む_UTCとTZIDとタイムゾーンなし()
    {
        var ics = Calendar(
            Event("UID:a\nSUMMARY:定例\nDTSTART:20261207T010000Z\nDTEND:20261207T020000Z\n"),
            Event("UID:b\nSUMMARY:設計レビュー\nDTSTART;TZID=Asia/Tokyo:20261207T140000\nDTEND;TZID=Asia/Tokyo:20261207T153000\n"),
            Event("UID:c\nSUMMARY:1on1\nDTSTART:20261207T170000\nDURATION:PT30M\n"));

        var events = Read(ics, At(2026, 12, 7), At(2026, 12, 8));

        Assert.Equal(["定例", "設計レビュー", "1on1"], events.Select(e => e.Title));
        Assert.Equal(At(2026, 12, 7, 10), events[0].Start);
        Assert.Equal(TimeSpan.FromHours(1), events[0].Duration);
        Assert.Equal(At(2026, 12, 7, 14), events[1].Start);
        Assert.Equal(TimeSpan.FromMinutes(90), events[1].Duration);
        Assert.Equal(At(2026, 12, 7, 17), events[2].Start);
        Assert.Equal(TimeSpan.FromMinutes(30), events[2].Duration);
    }

    [Fact]
    public void 終日とキャンセルと断った予定は出さない()
    {
        var ics = Calendar(
            Event("UID:a\nSUMMARY:休み\nDTSTART;VALUE=DATE:20261207\nDTEND;VALUE=DATE:20261208\n"),
            Event("UID:b\nSUMMARY:中止\nSTATUS:CANCELLED\nDTSTART:20261207T010000Z\nDTEND:20261207T020000Z\n"),
            Event("UID:c\nSUMMARY:断った\nDTSTART:20261207T030000Z\nDTEND:20261207T040000Z\n"
                + "ATTENDEE;CN=me@example.com;PARTSTAT=DECLINED:mailto:me@example.com\n"),
            Event("UID:d\nSUMMARY:出る\nDTSTART:20261207T050000Z\nDTEND:20261207T060000Z\n"
                + "ATTENDEE;CN=other@example.com;PARTSTAT=DECLINED:mailto:other@example.com\n"));

        Assert.Equal(["出る"], Read(ics, At(2026, 12, 7), At(2026, 12, 8)).Select(e => e.Title));
    }

    [Fact]
    public void 折り返しとエスケープを戻す_中のVALARMは飛ばす()
    {
        var ics = Calendar(Event("UID:a\nSUMMARY:週次\\, 振り返り\n  と計画\nDTSTART:20261207T010000Z\nDTEND:20261207T020000Z\n"
            + "BEGIN:VALARM\nACTION:DISPLAY\nDESCRIPTION:x\nEND:VALARM\n"));

        Assert.Equal("週次, 振り返り と計画", Assert.Single(Read(ics, At(2026, 12, 7), At(2026, 12, 8))).Title);
    }

    [Fact]
    public void 毎週の繰り返しを展開し_EXDATEとRECURRENCE_IDを反映する()
    {
        var ics = Calendar(
            Event("UID:w\nSUMMARY:定例\nDTSTART;TZID=Asia/Tokyo:20261102T100000\nDTEND;TZID=Asia/Tokyo:20261102T110000\n"
                + "RRULE:FREQ=WEEKLY;BYDAY=MO,TH\nEXDATE;TZID=Asia/Tokyo:20261207T100000\n"),
            Event("UID:w\nSUMMARY:定例（時間変更）\nRECURRENCE-ID;TZID=Asia/Tokyo:20261210T100000\n"
                + "DTSTART;TZID=Asia/Tokyo:20261210T150000\nDTEND;TZID=Asia/Tokyo:20261210T160000\n"));

        var events = Read(ics, At(2026, 12, 7), At(2026, 12, 15));

        Assert.Equal(
            [(At(2026, 12, 10, 15), "定例（時間変更）"), (At(2026, 12, 14, 10), "定例")],
            events.Select(e => (e.Start, e.Title)));
    }

    [Fact]
    public void 毎月第2火曜と月末と隔日とCOUNTとUNTIL()
    {
        var ics = Calendar(
            Event("UID:m\nSUMMARY:月次\nDTSTART:20260908T010000Z\nDTEND:20260908T020000Z\nRRULE:FREQ=MONTHLY;BYDAY=2TU\n"),
            Event("UID:e\nSUMMARY:締め\nDTSTART:20260930T080000Z\nDTEND:20260930T083000Z\nRRULE:FREQ=MONTHLY;BYMONTHDAY=-1\n"),
            Event("UID:d\nSUMMARY:隔日\nDTSTART:20261201T000000Z\nDTEND:20261201T001500Z\nRRULE:FREQ=DAILY;INTERVAL=2;COUNT=4\n"),
            Event("UID:u\nSUMMARY:終わる\nDTSTART:20261201T000000Z\nDTEND:20261201T001500Z\nRRULE:FREQ=DAILY;UNTIL=20261202T235959Z\n"));

        var events = Read(ics, At(2026, 12, 1), At(2027, 1, 1));

        Assert.Equal([At(2026, 12, 8, 10)], events.Where(e => e.Title == "月次").Select(e => e.Start));
        Assert.Equal([At(2026, 12, 31, 17)], events.Where(e => e.Title == "締め").Select(e => e.Start));
        Assert.Equal([1, 3, 5, 7], events.Where(e => e.Title == "隔日").Select(e => e.Start.Day));
        Assert.Equal([1, 2], events.Where(e => e.Title == "終わる").Select(e => e.Start.Day));
    }

    [Fact]
    public void 分からない繰り返しは最初の1回だけ()
    {
        var ics = Calendar(Event("UID:x\nSUMMARY:謎\nDTSTART:20261207T010000Z\nDTEND:20261207T020000Z\nRRULE:FREQ=MONTHLY;BYDAY=MO;BYSETPOS=-1\n"));

        Assert.Single(Read(ics, At(2026, 12, 1), At(2027, 6, 1)));
    }

    [Fact]
    public void FREQのない繰り返しは1回だけ()
    {
        var ics = Calendar(Event("UID:x\nSUMMARY:壊れ\nDTSTART:20261207T010000Z\nDTEND:20261207T020000Z\nRRULE:INTERVAL=1\n"));

        Assert.Single(Read(ics, At(2026, 12, 1), At(2026, 12, 31)));
    }

    [Fact]
    public void 取り込みのタイトルと見積もりと入れる先()
    {
        var (service, _) = Fixture.Create(At(2026, 12, 7, 9));
        var today = new CalendarEvent("a", "定例\n会議", At(2026, 12, 7, 10), At(2026, 12, 7, 11, 30));
        var later = new CalendarEvent("b", "合宿", At(2026, 12, 9, 9), At(2026, 12, 9, 18));

        Assert.Equal("定例 会議（12/7 10:00〜11:30）", TaskService.EventTitle(today));
        Assert.Equal(90, TaskService.EventEstimate(today));
        Assert.Equal(Estimate.Max, TaskService.EventEstimate(later));
        Assert.Equal(PlanSlot.Today, service.EventSlot(today));
        Assert.Equal(PlanSlot.Week, service.EventSlot(later));
    }

    [Fact]
    public void 取り込むとまとまりとプロジェクトが付き_二度目は取り込み済み()
    {
        var (service, _) = Fixture.Create(At(2026, 12, 7, 9));
        var e = new CalendarEvent("a", "定例", At(2026, 12, 7, 10), At(2026, 12, 7, 11));
        Assert.False(service.IsImported(e));

        var task = service.CaptureAll([service.EventLine(e, CaptureLine.Parse(">認証まわり #app/会議"))], PlanSlot.Later)[0];

        Assert.Equal("定例（12/7 10:00〜11:00）", task.Title);
        Assert.Equal(60, task.EstimateMinutes);
        Assert.Equal(PlanSlot.Today, task.Slot);
        Assert.Equal("app", task.Project);
        Assert.Equal("会議", task.Activity);
        Assert.Equal("認証まわり", service.FindGoal(task.GoalId)!.Name);
        Assert.True(service.IsImported(e));
    }
}
