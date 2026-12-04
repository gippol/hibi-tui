namespace Hibi.Core.Tests;

public class WorkLogEditTests
{
    private static readonly DateTimeOffset Now = FakeClock.At(2026, 12, 5, 15, 0);

    private static WorkLog Row(string date, string start, string end) =>
        WorkLogRow.Parse(date, start, end, Now, _ => FakeClock.Jst);

    [Fact]
    public void 日付と時刻の欄から読む()
    {
        var l = Row("2026-12-05", "9:30", "10:15");

        Assert.Equal(FakeClock.At(2026, 12, 5, 9, 30), l.Start);
        Assert.Equal(FakeClock.At(2026, 12, 5, 10, 15), l.End);
    }

    [Fact]
    public void 年のない日付は今日より後にならない年_全角でもよい()
    {
        Assert.Equal(FakeClock.At(2026, 12, 4, 9, 0), Row("12/4", "９：００", "").Start);
        Assert.Equal(FakeClock.At(2025, 12, 24, 9, 0), Row("12/24", "9:00", "").Start);
    }

    [Fact]
    public void 終了が空なら計測中_開始より前なら翌日()
    {
        Assert.Null(Row("12/4", "9:00", " ").End);
        Assert.Equal(FakeClock.At(2026, 12, 5, 1, 0), Row("12/4", "23:00", "1:00").End);
    }

    [Theory]
    [InlineData("12/32", "9:00", "10:00")]
    [InlineData("12/4", "9時", "10:00")]
    [InlineData("12/4", "9:00", "9:00")]
    [InlineData("12/4", "10:00", "9:00")] // 23時間後になるので打ち間違いとみなす
    public void 読めない欄は知らせる(string date, string start, string end)
    {
        Assert.Throws<FormatException>(() => Row(date, start, end));
    }

    [Fact]
    public void 欄に出す形は読み直すと同じ()
    {
        var l = new WorkLog { Start = FakeClock.At(2026, 12, 4, 23, 0), End = FakeClock.At(2026, 12, 5, 0, 30) };

        var (d, s, e) = WorkLogRow.Format(l);
        var back = Row(d, s, e);

        Assert.Equal(("2026-12-04", "23:00", "00:30"), (d, s, e));
        Assert.Equal((l.Start, l.End), (back.Start, back.End));
    }

    [Fact]
    public void 長く日をまたぐ記録は終了を日付つきで出して読む()
    {
        var l = new WorkLog { Start = FakeClock.At(2026, 12, 3, 9, 0), End = FakeClock.At(2026, 12, 4, 8, 0) };

        var (d, s, e) = WorkLogRow.Format(l);
        var back = Row(d, s, e);

        Assert.Equal("12/4 08:00", e);
        Assert.Equal(l.End, back.End);
        Assert.Throws<FormatException>(() => Row("12/4", "9:00", "12/3 10:00"));
    }

    [Fact]
    public void ほかのタスクの記録やその中どうしの重なりを見つける()
    {
        var (svc, clock) = Fixture.Create(Now);
        var a = svc.Capture(CaptureLine.Parse("a"), PlanSlot.Today);
        var b = svc.Capture(CaptureLine.Parse("b"), PlanSlot.Today);
        svc.ReplaceWorkLogs(a.Id, [new WorkLog { Start = FakeClock.At(2026, 12, 5, 10, 0), End = FakeClock.At(2026, 12, 5, 11, 0) }]);

        var mine = new List<WorkLog>
        {
            Row("12/5", "10:30", "10:45"),
            Row("12/5", "11:00", "12:00"), // ちょうど続くのは重ならない
            Row("12/5", "11:30", "12:30"),
        };
        var overlaps = svc.OverlapsOf(b.Id, mine);

        Assert.Equal(2, overlaps.Count);
        Assert.Equal((mine[0], a), (overlaps[0].Log, overlaps[0].Task));
        Assert.Equal((mine[2], b, mine[1]), (overlaps[1].Log, overlaps[1].Task, overlaps[1].With));
    }

    [Fact]
    public void 同じ分に終わって始まった記録は重ならない()
    {
        var (svc, clock) = Fixture.Create(Now);
        var a = svc.Capture(CaptureLine.Parse("a"), PlanSlot.Today);
        var b = svc.Capture(CaptureLine.Parse("b"), PlanSlot.Today);
        svc.ReplaceWorkLogs(a.Id, [new WorkLog { Start = FakeClock.At(2026, 12, 5, 10, 0), End = FakeClock.At(2026, 12, 5, 10, 30, 40) }]);

        Assert.Empty(svc.OverlapsOf(b.Id, [new WorkLog { Start = FakeClock.At(2026, 12, 5, 10, 30, 10) }]));
    }

    [Fact]
    public void 止める時刻も同じ形で読み_全角でもよい()
    {
        Assert.Equal(FakeClock.At(2026, 12, 5, 14, 30), StartTimeText.Parse("－３０", Now));
        var ex = Assert.Throws<FormatException>(() => StartTimeText.Parse("x", Now, "終了時刻"));
        Assert.StartsWith("終了時刻", ex.Message, StringComparison.Ordinal);
    }
}
