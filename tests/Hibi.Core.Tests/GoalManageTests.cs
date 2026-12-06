namespace Hibi.Core.Tests;

public class GoalManageTests
{
    [Fact]
    public void まとまりの名前を変更でき_同名や空名はエラーになる()
    {
        var (svc, _) = Fixture.Create();
        var t1 = svc.Capture(CaptureLine.Parse("A >旧A"), PlanSlot.Today);
        var t2 = svc.Capture(CaptureLine.Parse("B >旧B"), PlanSlot.Today);
        var g1 = t1.GoalId!.Value;
        var g2 = t2.GoalId!.Value;

        var changed = 0;
        svc.Changed += () => changed++;

        svc.RenameGoal(g1, "  新A  ");
        Assert.Equal("新A", svc.FindGoal(g1)?.Name);
        Assert.Equal(1, changed);

        // 同じ名前なら何もしない
        svc.RenameGoal(g1, "新A");
        Assert.Equal(1, changed);

        // 既存の別まとまりと同名はエラー
        Assert.Throws<ArgumentException>(() => svc.RenameGoal(g1, "旧B"));
        // 空文字はエラー
        Assert.Throws<ArgumentException>(() => svc.RenameGoal(g1, "   "));
        // 存在しない ID はエラー
        Assert.Throws<KeyNotFoundException>(() => svc.RenameGoal(Guid.NewGuid(), "別の名前"));
        Assert.Equal("旧B", svc.FindGoal(g2)?.Name);
    }

    [Fact]
    public void 複数のまとまりを既存のまとまりに統合するとタスクと繰り返しが移り元は消える()
    {
        var (svc, clock) = Fixture.Create();
        var openA = svc.Capture(CaptureLine.Parse("未完了A >認証A ~30m"), PlanSlot.Today);
        var doneA = svc.Capture(CaptureLine.Parse("完了A >認証A ~15m"), PlanSlot.Today);
        svc.Complete(doneA.Id);
        var repB = svc.Capture(CaptureLine.Parse("定例B >認証B *毎日"), PlanSlot.Today);
        var openC = svc.Capture(CaptureLine.Parse("未完了C >認証 ~1h"), PlanSlot.Week);

        var goalA = openA.GoalId!.Value;
        var goalB = repB.GoalId!.Value;
        var goalC = openC.GoalId!.Value;
        var repeatId = repB.RepeatId!.Value;

        clock.Advance(TimeSpan.FromDays(3));
        var updatedBefore = doneA.UpdatedAt;

        var merged = svc.MergeGoals([goalA, goalB], "認証");

        Assert.Equal(goalC, merged.Id);
        Assert.Single(svc.Data.Goals);
        Assert.Equal(goalC, openA.GoalId);
        Assert.Equal(goalC, doneA.GoalId);
        Assert.Equal(goalC, repB.GoalId);
        Assert.Equal(goalC, openC.GoalId);
        Assert.Equal(goalC, svc.Data.Repeats.Single(r => r.Id == repeatId).GoalId);
        // タスクの UpdatedAt は変えない
        Assert.Equal(updatedBefore, doneA.UpdatedAt);

        // 進捗（繰り返し回は数えない）が合算される: 完了1（doneA）/ 全体3（openA, doneA, openC）、残り 90分
        var (done, total, rem) = svc.GoalProgress(goalC);
        Assert.Equal((1, 3, 90), (done, total, rem));
    }

    [Fact]
    public void 選択の中に統合先自身が含まれていても安全に統合できる()
    {
        var (svc, _) = Fixture.Create();
        var t1 = svc.Capture(CaptureLine.Parse("A >まとまり1"), PlanSlot.Today);
        var t2 = svc.Capture(CaptureLine.Parse("B >まとまり2"), PlanSlot.Today);
        var g1 = t1.GoalId!.Value;
        var g2 = t2.GoalId!.Value;

        var merged = svc.MergeGoals([g1, g2], "まとまり1");

        Assert.Equal(g1, merged.Id);
        Assert.Single(svc.Data.Goals);
        Assert.Equal(g1, t1.GoalId);
        Assert.Equal(g1, t2.GoalId);
    }

    [Fact]
    public void 複数のまとまりを新しい名前のまとまりに統合できる()
    {
        var (svc, _) = Fixture.Create();
        var t1 = svc.Capture(CaptureLine.Parse("A >旧1"), PlanSlot.Today);
        var t2 = svc.Capture(CaptureLine.Parse("B >旧2"), PlanSlot.Week);
        var g1 = t1.GoalId!.Value;
        var g2 = t2.GoalId!.Value;

        var merged = svc.MergeGoals([g1, g2], "統合後");

        Assert.Equal("統合後", merged.Name);
        Assert.Single(svc.Data.Goals);
        Assert.Equal(merged.Id, t1.GoalId);
        Assert.Equal(merged.Id, t2.GoalId);
        Assert.Null(svc.FindGoal(g1));
        Assert.Null(svc.FindGoal(g2));
    }

    [Fact]
    public void 自分自身への1件統合は何も変更せず_異常入力ではデータを壊さない()
    {
        var (svc, _) = Fixture.Create();
        var t = svc.Capture(CaptureLine.Parse("A >既存"), PlanSlot.Today);
        var g = t.GoalId!.Value;

        var changed = 0;
        svc.Changed += () => changed++;

        var same = svc.MergeGoals([g], "既存");
        Assert.Equal(g, same.Id);
        Assert.Equal(0, changed);

        Assert.Throws<ArgumentException>(() => svc.MergeGoals([], "新"));
        Assert.Throws<ArgumentException>(() => svc.MergeGoals([g], " "));
        Assert.Throws<KeyNotFoundException>(() => svc.MergeGoals([g, Guid.NewGuid()], "新名前"));

        // 失敗後に新名前が作られていないこと
        Assert.Single(svc.Data.Goals);
        Assert.Equal("既存", svc.Data.Goals[0].Name);
    }

    [Fact]
    public void まとまりを削除するとタスクと繰り返しはまとまりなしになる()
    {
        var (svc, _) = Fixture.Create();
        var t1 = svc.Capture(CaptureLine.Parse("A >消す"), PlanSlot.Today);
        var t2 = svc.Capture(CaptureLine.Parse("B >消す *平日"), PlanSlot.Today);
        var g = t1.GoalId!.Value;
        var repeatId = t2.RepeatId!.Value;

        svc.DeleteGoal(g);

        Assert.Empty(svc.Data.Goals);
        Assert.Equal(2, svc.Data.Tasks.Count);
        Assert.Null(t1.GoalId);
        Assert.Null(t2.GoalId);
        Assert.Null(svc.Data.Repeats.Single(r => r.Id == repeatId).GoalId);
        Assert.Throws<KeyNotFoundException>(() => svc.DeleteGoal(g));
    }

    [Fact]
    public void まとまりの件数集計と並び順が正しい()
    {
        var (svc, clock) = Fixture.Create();
        var tDoneOld = svc.Capture(CaptureLine.Parse("昔の完了 >過去"), PlanSlot.Today);
        svc.Complete(tDoneOld.Id);
        var gPast = tDoneOld.GoalId!.Value;

        clock.Advance(TimeSpan.FromDays(2));
        var tOpen = svc.Capture(CaptureLine.Parse("作業中 >現役"), PlanSlot.Today);
        var tRep = svc.Capture(CaptureLine.Parse("定例 >現役 *毎日"), PlanSlot.Today);
        var gActive = tOpen.GoalId!.Value;

        Assert.Equal((2, 0, 1), svc.GoalSummary(gActive));
        Assert.Equal((0, 1, 0), svc.GoalSummary(gPast));
        Assert.Equal([gActive, gPast], svc.OrderedGoals().Select(g => g.Id));
        Assert.Equal(["現役", "過去"], svc.GoalNamesForSuggest());
    }

    [Fact]
    public void 統合イベントはChangedより先に発火し_消えた統合元と統合先を知らせる()
    {
        var (svc, _) = Fixture.Create();
        var t1 = svc.Capture(CaptureLine.Parse("A >元1"), PlanSlot.Today);
        var t2 = svc.Capture(CaptureLine.Parse("B >元2"), PlanSlot.Today);
        var g1 = t1.GoalId!.Value;
        var g2 = t2.GoalId!.Value;

        var order = new List<string>();
        IReadOnlyCollection<Guid>? removed = null;
        Guid? target = null;
        svc.GoalsMerged += (r, dst) =>
        {
            order.Add("merged");
            removed = r;
            target = dst;
        };
        svc.Changed += () => order.Add("changed");

        var merged = svc.MergeGoals([g1, g2], "統合先");

        Assert.Equal(["merged", "changed"], order);
        Assert.Equal(merged.Id, target);
        Assert.Equal(2, removed!.Count);
        Assert.Contains(g1, removed);
        Assert.Contains(g2, removed);
    }
}
