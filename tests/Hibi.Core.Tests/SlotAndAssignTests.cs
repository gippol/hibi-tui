namespace Hibi.Core.Tests;

public class SlotAndAssignTests
{
    [Fact]
    public void 入れる先は一覧の言葉で読み_ひらがなや全角のアットマークも使える()
    {
        Assert.Equal(PlanSlot.Today, CaptureLine.Parse("A @きょう").Slot);
        Assert.Equal(PlanSlot.Later, CaptureLine.Parse("A ＠後で").Slot);
        Assert.Equal(PlanSlot.Week, CaptureLine.Parse("A @今週").Slot);
    }

    [Fact]
    public void 読めなかった入れる先は知らせる()
    {
        var line = "A @明日 @今日 メール@アドレス";

        Assert.Equal(["明日"], CaptureLine.UnknownSlotWords(line));
        Assert.Equal("A @明日 メール@アドレス", CaptureLine.Parse(line).Title);
    }

    [Fact]
    public void 入れる先を書いているところで候補にする()
    {
        var t = NameSuggest.TokenAt("A @こ", 4)!;

        Assert.Equal(NameKind.Slot, t.Kind);
        Assert.Equal("こ", t.Typed);
        Assert.Equal("A @今週 ", NameSuggest.Insert("A @こ", t, "今週").Text);
    }

    [Fact]
    public void 読めなかった入れる先を置き換える()
    {
        Assert.Equal("A @今日 #p", NameSuggest.ReplaceName("A @きょお #p", NameKind.Slot, "今日"));
    }

    [Fact]
    public void 一覧の並びが列と数字キーの順()
    {
        Assert.Equal([PlanSlot.Today, PlanSlot.Week, PlanSlot.Later], PlanSlots.All.Select(s => s.Slot));
        Assert.Equal(1, PlanSlots.IndexOf(PlanSlot.Week));
        Assert.Equal("あとで", PlanSlots.LabelOf(PlanSlot.Later));
    }

    [Fact]
    public void まとまりを付け替え_なければ作り_空なら外す()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("A >旧"), PlanSlot.Today);

        svc.SetGoal(t.Id, "新しい");
        Assert.Equal("新しい", svc.FindGoal(t.GoalId)?.Name);
        Assert.Equal(2, svc.Data.Goals.Count);

        svc.SetGoal(t.Id, null);
        Assert.Null(t.GoalId);
    }

    [Fact]
    public void プロジェクトは作業分類つきでも付け替えられ_空なら外す()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("A #old"), PlanSlot.Today);

        svc.SetProject(t.Id, "app/設計");
        Assert.Equal(("app", "設計"), (t.Project, t.Activity));

        svc.SetProject(t.Id, "app");
        Assert.Null(t.Activity);

        svc.SetProject(t.Id, " ");
        Assert.Null(t.Project);

        Assert.Throws<ArgumentException>(() => svc.SetProject(t.Id, "/設計"));
    }

    [Fact]
    public void プロジェクトの候補は作業分類つきで最近触った順()
    {
        var (svc, clock) = Fixture.Create();
        svc.Capture(CaptureLine.Parse("A #app/設計"), PlanSlot.Today);
        clock.Advance(TimeSpan.FromMinutes(5));
        svc.Capture(CaptureLine.Parse("B #app"), PlanSlot.Today);

        Assert.Equal(["app", "app/設計"], svc.ProjectLabelsForSuggest());
    }
}
