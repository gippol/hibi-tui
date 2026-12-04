namespace Hibi.Core.Tests;

public class ReviewFixTests
{
    [Theory]
    [InlineData("A ~99999999999m")]
    [InlineData("A ~99999999h")]
    [InlineData("A ~1.123456789h")]
    public void 大きすぎる数や長すぎる数の見積もりでも落ちない(string line)
    {
        var r = CaptureLine.Parse(line);

        Assert.Null(r.EstimateMinutes);
        Assert.Equal(line, r.Title);
    }

    [Fact]
    public void 範囲内でも上限を超える見積もりは知らせる()
    {
        Assert.Equal(CaptureLine.Problem.TooLarge, CaptureLine.Parse("A ~999h").Problem);
    }

    [Theory]
    [InlineData("資料 ～30m ＃認証", 30, "認証")]
    [InlineData("資料 〜１ｈ #app／設計", 60, "app")]
    public void 日本語入力の全角の記号や数字でも読む(string line, int minutes, string project)
    {
        var r = CaptureLine.Parse(line);

        Assert.Equal("資料", r.Title);
        Assert.Equal(minutes, r.EstimateMinutes);
        Assert.Equal(project, r.Project);
    }

    [Fact]
    public void 全角の数字だけのシャープはタイトルに残す()
    {
        Assert.Equal("A ＃１２", CaptureLine.Parse("A ＃１２").Title);
    }

    [Fact]
    public void 書き直しの初めの値はそのまま読み直すと同じ中身になる()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("x"), PlanSlot.Today);
        t.Title = "x >= y ~30m #tag @今日 \esc";
        svc.SetProject(t.Id, "my_proj/設 計");
        svc.SetGoal(t.Id, "snake_case goal");

        var line = CaptureLine.Format(t, svc.FindGoal(t.GoalId)?.Name);
        var r = CaptureLine.Parse(line);

        Assert.Equal(t.Title, r.Title);
        Assert.Equal("my_proj", r.Project);
        Assert.Equal("設 計", r.Activity);
        Assert.Equal("snake_case goal", r.Goal);
        Assert.Equal(t.EstimateMinutes, r.EstimateMinutes);
        Assert.Null(r.Slot);
    }

    [Fact]
    public void 名前の前後の空白は取り_空の名前は正しくない行()
    {
        var r = CaptureLine.Parse("A #hibi_ >_x_ #p/_");
        Assert.Equal(("p", null, "x"), (r.Project, r.Activity, r.Goal));

        Assert.Equal(CaptureLine.Problem.EmptyName, CaptureLine.Parse("A >_").Problem);
        Assert.Equal(CaptureLine.Problem.EmptyName, CaptureLine.Parse("A #__").Problem);
    }

    [Fact]
    public void 分けるときに空の名前があれば何も変えない()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("大きい"), PlanSlot.Today);
        svc.Start(t.Id);

        Assert.Throws<ArgumentException>(() =>
            svc.Split(t.Id, [CaptureLine.Parse("a"), CaptureLine.Parse("b >_")]));

        Assert.True(t.IsRunning);
        Assert.Empty(svc.Data.Goals);
        Assert.Single(svc.Data.Tasks);
    }

    [Fact]
    public void 記録のないタスクを分けるとメモ期限優先度を引き継ぐ()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("大きい"), PlanSlot.Today);
        t.Memo = "連絡先";
        t.Due = new DateOnly(2026, 12, 24);
        t.Priority = TaskPriority.High;

        var parts = svc.Split(t.Id, [CaptureLine.Parse("a"), CaptureLine.Parse("b")]);

        Assert.Equal("連絡先", parts[0].Memo);
        Assert.Null(parts[1].Memo);
        Assert.All(parts, p => Assert.Equal((new DateOnly(2026, 12, 24), TaskPriority.High), (p.Due, p.Priority)));
    }

    [Fact]
    public void 完了して次へで始めたタスクは保留でなくなる()
    {
        var (svc, _) = Fixture.Create();
        var a = svc.Capture(CaptureLine.Parse("a"), PlanSlot.Today);
        var b = svc.Capture(CaptureLine.Parse("b"), PlanSlot.Today);
        b.OnHold = true;
        svc.Start(a.Id);

        Assert.Equal(b, svc.CompleteAndNext());
        Assert.False(b.OnHold);
        Assert.True(b.IsRunning);
    }

    [Fact]
    public void 候補で入れる名前のアンダースコアは残る()
    {
        var t = NameSuggest.TokenAt("A >s", 4)!;
        var (text, _) = NameSuggest.Insert("A >s", t, "snake_case");

        Assert.Equal("snake_case", CaptureLine.Parse(text).Goal);
    }
}
