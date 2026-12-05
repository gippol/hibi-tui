namespace Hibi.Core.Tests;

public class CaptureLineTests
{
    [Fact]
    public void 記法をまとめて取り出す()
    {
        var r = CaptureLine.Parse("ログイン画面の入力チェック ~1h >認証まわり #app/設計 @今日");

        Assert.Equal("ログイン画面の入力チェック", r.Title);
        Assert.Equal(60, r.EstimateMinutes);
        Assert.Equal("認証まわり", r.Goal);
        Assert.Equal("app", r.Project);
        Assert.Equal("設計", r.Activity);
        Assert.Equal(PlanSlot.Today, r.Slot);
        Assert.True(r.IsValid);
    }

    [Theory]
    [InlineData("~30m", 30)]
    [InlineData("~1.5h", 90)]
    [InlineData("~1h30m", 90)]
    [InlineData("〜2H", 120)]
    [InlineData("~90m", 90)]
    public void 見積もりの書き方(string word, int minutes)
    {
        Assert.Equal(minutes, CaptureLine.Parse($"作業 {word}").EstimateMinutes);
    }

    [Theory]
    [InlineData("~")]
    [InlineData("~0m")]
    [InlineData("~abc")]
    public void 見積もりにならない語はタイトルに残す(string word)
    {
        var r = CaptureLine.Parse($"作業 {word}");

        Assert.Null(r.EstimateMinutes);
        Assert.Equal($"作業 {word}", r.Title);
    }

    [Fact]
    public void 全角の記号と全角スペースも使える()
    {
        var r = CaptureLine.Parse("資料　＞営業　〜30m");

        Assert.Equal("資料", r.Title);
        Assert.Equal("営業", r.Goal);
        Assert.Equal(30, r.EstimateMinutes);
    }

    [Fact]
    public void 四時間を超える見積もりとタイトルなしは正しくない()
    {
        Assert.Equal(CaptureLine.Problem.TooLarge, CaptureLine.Parse("大きい ~5h").Problem);
        Assert.Equal(CaptureLine.Problem.None, CaptureLine.Parse("ちょうど ~4h").Problem);
        Assert.Equal(CaptureLine.Problem.NoTitle, CaptureLine.Parse("~1h >認証").Problem);
    }

    [Fact]
    public void 複数行は1行が1つで空の行は飛ばす()
    {
        var lines = CaptureLine.ParseLines("A ~30m\r\n\r\n  \nB ~1h\n");

        Assert.Equal(["A", "B"], lines.Select(l => l.Title));
    }

    [Fact]
    public void タスクを一行記法に戻せる()
    {
        var t = new TaskItem { Title = "入力チェック", EstimateMinutes = 90, Project = "app", Activity = "設計" };

        var text = CaptureLine.Format(t, "認証 まわり");

        Assert.Equal("入力チェック ~1h30m >認証_まわり #app/設計", text);
        var back = CaptureLine.Parse(text);
        Assert.Equal(90, back.EstimateMinutes);
        Assert.Equal("app", back.Project);
        Assert.Equal("認証 まわり", back.Goal);
    }
}

public class EstimateTests
{
    [Theory]
    [InlineData(null, 1, 60)]
    [InlineData(60, 1, 90)]
    [InlineData(60, -1, 30)]
    [InlineData(45, 1, 60)]
    [InlineData(45, -1, 30)]
    [InlineData(240, 1, 240)]
    [InlineData(15, -1, 15)]
    public void 一段ずつ動いて端で止まる(int? from, int dir, int expected)
    {
        Assert.Equal(expected, Estimate.Bump(from, dir));
    }

    [Theory]
    [InlineData(30, "30m")]
    [InlineData(60, "1h")]
    [InlineData(90, "1h30m")]
    [InlineData(125, "2h05m")]
    public void 書き方(int minutes, string text)
    {
        Assert.Equal(text, Estimate.Format(minutes));
    }
}

public class PlanningServiceTests
{
    [Fact]
    public void 一行記法で足すとまとまりを作り見積もりがなければ1時間にする()
    {
        var (svc, _) = Fixture.Create();

        var added = svc.CaptureAll(CaptureLine.ParseLines("A >認証\nB ~30m >認証 @今週"), PlanSlot.Today);

        var goal = Assert.Single(svc.Data.Goals);
        Assert.Equal("認証", goal.Name);
        Assert.All(added, t => Assert.Equal(goal.Id, t.GoalId));
        Assert.Equal(60, added[0].EstimateMinutes);
        Assert.Equal(PlanSlot.Today, added[0].Slot);
        Assert.Equal(PlanSlot.Week, added[1].Slot);
    }

    [Fact]
    public void 正しくない行が1つでもあれば何も足さない()
    {
        var (svc, _) = Fixture.Create();

        Assert.Throws<ArgumentException>(() =>
            svc.CaptureAll(CaptureLine.ParseLines("A ~1h\nB ~6h"), PlanSlot.Today));

        Assert.Empty(svc.Data.Tasks);
    }

    [Fact]
    public void 区切りごとに並び順で出し_移すと最後に並ぶ()
    {
        var (svc, _) = Fixture.Create();
        var a = svc.Capture(CaptureLine.Parse("A"), PlanSlot.Today);
        var b = svc.Capture(CaptureLine.Parse("B"), PlanSlot.Week);
        var c = svc.Capture(CaptureLine.Parse("C"), PlanSlot.Today);

        svc.SetSlot(b.Id, PlanSlot.Today);
        svc.SetSlot(a.Id, PlanSlot.Week);
        svc.SetSlot(a.Id, PlanSlot.Today);

        Assert.Equal([c, b, a], svc.OpenIn(PlanSlot.Today));
        Assert.Empty(svc.OpenIn(PlanSlot.Week));
    }

    [Fact]
    public void 見積もりの合計は未完了だけ()
    {
        var (svc, _) = Fixture.Create();
        var a = svc.Capture(CaptureLine.Parse("A ~30m"), PlanSlot.Today);
        svc.Capture(CaptureLine.Parse("B ~2h"), PlanSlot.Today);
        svc.Complete(a.Id);

        Assert.Equal(120, TaskService.EstimateTotal(svc.Data.Tasks));
    }

    [Fact]
    public void 分けると元のタスクがまとまりになり_同じ位置に並ぶ()
    {
        var (svc, _) = Fixture.Create();
        var first = svc.Capture(CaptureLine.Parse("先"), PlanSlot.Later);
        var big = svc.Capture(CaptureLine.Parse("GUI版を作る #hibi"), PlanSlot.Later);
        var last = svc.Capture(CaptureLine.Parse("後"), PlanSlot.Later);

        var parts = svc.Split(big.Id, CaptureLine.ParseLines("画面案 ~1h\n試作 ~3h @今週"));

        Assert.Null(svc.Find(big.Id)); // 作業記録がなければ消える
        var goal = Assert.Single(svc.Data.Goals);
        Assert.Equal("GUI版を作る", goal.Name);
        Assert.All(parts, p => Assert.Equal(goal.Id, p.GoalId));
        Assert.All(parts, p => Assert.Equal("hibi", p.Project));
        Assert.Equal([first, parts[0], last], svc.OpenIn(PlanSlot.Later));
        Assert.Equal(PlanSlot.Week, parts[1].Slot);
    }

    [Fact]
    public void 作業記録のあるタスクを分けると完了にして記録を残し_計測は最初の新しいタスクで続く()
    {
        var (svc, clock) = Fixture.Create();
        var goal = svc.FindOrAddGoal("認証");
        var big = svc.Capture(CaptureLine.Parse("API ~4h >認証"), PlanSlot.Today);
        svc.Start(big.Id);
        clock.Advance(TimeSpan.FromMinutes(30));

        var parts = svc.Split(big.Id, CaptureLine.ParseLines("設計 ~1h\n実装 ~2h"));

        Assert.True(big.IsCompleted);
        Assert.Equal(TimeSpan.FromMinutes(30), svc.TotalDuration(big));
        Assert.Single(svc.Data.Goals); // まとまりに入っていればそのまま使う
        Assert.All(parts, p => Assert.Equal(goal.Id, p.GoalId));
        Assert.True(parts[0].IsRunning);
    }

    [Fact]
    public void 完了して次へは今日の次のタスクの計測を始める()
    {
        var (svc, clock) = Fixture.Create();
        var a = svc.Capture(CaptureLine.Parse("A"), PlanSlot.Today);
        var b = svc.Capture(CaptureLine.Parse("B"), PlanSlot.Today);
        svc.Start(a.Id);
        clock.Advance(TimeSpan.FromMinutes(10));

        var next = svc.CompleteAndNext();

        Assert.True(a.IsCompleted);
        Assert.Same(b, next);
        Assert.True(b.IsRunning);
        Assert.Same(b, svc.FocusTask());

        Assert.Null(svc.CompleteAndNext());
        Assert.Null(svc.FocusTask());
        Assert.Null(svc.Running);
    }

    [Fact]
    public void 書き直すと書いたものだけ変わる()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("A ~30m #app >認証"), PlanSlot.Today);

        svc.Update(t.Id, CaptureLine.Parse("A2 ~1h"));

        Assert.Equal("A2", t.Title);
        Assert.Equal(60, t.EstimateMinutes);
        Assert.Equal("app", t.Project);
        Assert.Equal("認証", svc.FindGoal(t.GoalId)?.Name);
        Assert.Equal(PlanSlot.Today, t.Slot);
    }

    [Fact]
    public void 書き直すときにメモ_期限_優先度も置き換えられる()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("A"), PlanSlot.Today);

        svc.Update(t.Id, CaptureLine.Parse("A"), new TaskDetails("  ## 見出し\n- 項目  ", new DateOnly(2026, 11, 10), TaskPriority.High));
        Assert.Equal("## 見出し\n- 項目", t.Memo);
        Assert.Equal(new DateOnly(2026, 11, 10), t.Due);
        Assert.Equal(TaskPriority.High, t.Priority);

        // 渡さなければそのまま
        svc.Update(t.Id, CaptureLine.Parse("A2"));
        Assert.Equal(TaskPriority.High, t.Priority);

        // 空白だけのメモ・null の期限は「なし」
        svc.Update(t.Id, CaptureLine.Parse("A2"), new TaskDetails(" \n ", null, TaskPriority.Normal));
        Assert.Null(t.Memo);
        Assert.Null(t.Due);
        Assert.Equal(TaskPriority.Normal, t.Priority);
    }

    [Fact]
    public void まとまりの進み具合と_今日動きのあるまとまりだけを出す()
    {
        var (svc, clock) = Fixture.Create();
        var a = svc.Capture(CaptureLine.Parse("A ~30m >認証"), PlanSlot.Today);
        svc.Capture(CaptureLine.Parse("B ~1h >認証"), PlanSlot.Week);
        var c = svc.Capture(CaptureLine.Parse("C >日報"), PlanSlot.Week);
        svc.Complete(a.Id);
        svc.Complete(c.Id);

        var auth = svc.Data.Goals.Single(g => g.Name == "認証");
        Assert.Equal((1, 2, 60), svc.GoalProgress(auth.Id));
        Assert.Equal(2, svc.ActiveGoals().Count);

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(["認証"], svc.ActiveGoals().Select(g => g.Name));
    }

    [Fact]
    public void 見積もりと区切りとまとまりを保存して読み込める()
    {
        var dir = Path.Combine(Path.GetTempPath(), "hibi-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var (svc, _) = Fixture.Create();
            var t = svc.Capture(CaptureLine.Parse("A ~1h30m >認証 @今週"), PlanSlot.Today);
            var store = new TaskStore(dir);

            store.Save(svc.Data);
            var json = File.ReadAllText(store.DataPath);
            var loaded = Assert.Single(store.Load().Tasks);

            Assert.Contains("\"slot\": \"week\"", json);
            Assert.Equal(90, loaded.EstimateMinutes);
            Assert.Equal(PlanSlot.Week, loaded.Slot);
            Assert.Equal(t.GoalId, loaded.GoalId);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
