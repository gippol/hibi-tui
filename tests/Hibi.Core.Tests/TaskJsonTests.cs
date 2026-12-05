namespace Hibi.Core.Tests;

public class TaskJsonTests
{
    private static readonly DateOnly Today = new(2026, 11, 6);

    private static TaskJson.ReadResult Read(string text) => TaskJson.Read(text, Today);

    [Fact]
    public void すべての項目を読む()
    {
        var r = Read("""
            [{ "title": "固有値の問題を解く", "estimate": "1.5h", "goal": "線形代数", "project": "E資格", "activity": "演習",
               "slot": "week", "due": "2026-12-20", "priority": "high", "memo": "- [ ] 3章\n- [ ] 4章" }]
            """);

        Assert.Null(r.Error);
        var item = Assert.Single(r.Items);
        Assert.True(item.IsValid);
        Assert.Equal(new CaptureLine.Result("固有値の問題を解く", 90, "E資格", "演習", "線形代数", PlanSlot.Week), item.Line);
        Assert.Equal(new TaskDetails("- [ ] 3章\n- [ ] 4章", new DateOnly(2026, 12, 20), TaskPriority.High), item.Details);
    }

    [Fact]
    public void 書いていない項目は既定のまま()
    {
        var item = Assert.Single(Read("""[{ "title": "本を読む" }]""").Items);

        Assert.True(item.IsValid);
        Assert.Equal(new CaptureLine.Result("本を読む", null, null, null, null, null), item.Line);
        Assert.Equal(new TaskDetails(null, null, TaskPriority.Normal), item.Details);
    }

    [Fact]
    public void コードブロックや前後の説明があっても読む()
    {
        var r = Read("""
            はい、作りました。

            ```json
            { "tasks": [ { "title": "A" }, { "title": "B" }, ] }
            ```

            がんばってください！
            """);

        Assert.Null(r.Error);
        Assert.Equal(["A", "B"], r.Items.Select(i => i.Line.Title));
    }

    [Fact]
    public void 囲みがなく前の説明にかっこがあっても読む()
    {
        var r = Read("""
            [注意] {重要} 以下がタスクです:
            [{ "title": "A", "memo": "- [ ] 手順" }]
            """);

        Assert.Null(r.Error);
        Assert.Equal("A", Assert.Single(r.Items).Line.Title);
    }

    [Fact]
    public void 壊れたJSONの中のメモのかっこをタスクの配列と間違えない()
    {
        var r = Read("""[{ "title": "A", "memo": "- [ ] 手順", """);

        Assert.NotNull(r.Error);
        Assert.Empty(r.Items);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    [InlineData("null")]
    public void 空の見積もりは書いていないのと同じ(string estimate)
    {
        var item = Assert.Single(Read($$"""[{ "title": "A", "estimate": {{estimate}} }]""").Items);

        Assert.True(item.IsValid);
        Assert.Null(item.Line.EstimateMinutes);
    }

    [Theory]
    [InlineData("\"1時間\"", 60)]
    [InlineData("\"1時間30分\"", 90)]
    [InlineData("\"45分\"", 45)]
    [InlineData("\"45 min\"", 45)]
    [InlineData("\"30m\"", 30)]
    [InlineData("\"1h\"", 60)]
    [InlineData("\"~1h30m\"", 90)]
    [InlineData("\"１．５ｈ\"", 90)]
    [InlineData("\"45\"", 45)]
    [InlineData("120", 120)]
    public void 見積もりはいろいろな書き方で読む(string estimate, int minutes)
    {
        var item = Assert.Single(Read($$"""[{ "title": "A", "estimate": {{estimate}} }]""").Items);

        Assert.True(item.IsValid);
        Assert.Equal(minutes, item.Line.EstimateMinutes);
    }

    [Fact]
    public void 日本語の入れる先と優先度も読む_キーの大文字小文字は問わない()
    {
        var item = Assert.Single(Read("""[{ "Title": "A", "Slot": "今日", "Priority": "低" }]""").Items);

        Assert.True(item.IsValid);
        Assert.Equal(PlanSlot.Today, item.Line.Slot);
        Assert.Equal(TaskPriority.Low, item.Details.Priority);
    }

    [Fact]
    public void プロジェクトにスラッシュがあれば作業分類に分ける_プロジェクトがなければ作業分類は捨てる()
    {
        var r = Read("""[{ "title": "A", "project": "E資格/復習" }, { "title": "B", "activity": "復習" }, { "title": "C", "project": "E資格／演習" }]""");

        Assert.Equal(("E資格", "復習"), (r.Items[0].Line.Project, r.Items[0].Line.Activity));
        Assert.Equal((null, null), (r.Items[1].Line.Project, r.Items[1].Line.Activity));
        Assert.Equal(("E資格", "演習"), (r.Items[2].Line.Project, r.Items[2].Line.Activity));
    }

    [Fact]
    public void メモは文字列の配列でも読む()
    {
        var item = Assert.Single(Read("""[{ "title": "A", "memo": ["1行目", "2行目"] }]""").Items);

        Assert.Equal("1行目\n2行目", item.Details.Memo);
    }

    [Fact]
    public void 読めない項目はその件だけ理由を出す()
    {
        var r = Read("""
            [ { "title": "よい" },
              { "title": "大きすぎ", "estimate": "6h" },
              { "title": "変な値", "slot": "someday", "due": "いつか", "priority": "最優先" },
              { "estimate": "1h" },
              "文字だけ" ]
            """);

        Assert.Null(r.Error);
        Assert.True(r.Items[0].IsValid);
        Assert.Contains("4h まで", r.Items[1].Problem);
        Assert.Contains("someday", r.Items[2].Problem);
        Assert.Contains("いつか", r.Items[2].Problem);
        Assert.Contains("最優先", r.Items[2].Problem);
        Assert.Contains("タイトル", r.Items[3].Problem);
        Assert.NotNull(r.Items[4].Problem);
    }

    [Theory]
    [InlineData("タスクはありません")]
    [InlineData("[{ \"title\": ")]
    [InlineData("{ \"title\": \"A\" }")]
    public void JSONとして読めなければ全体のエラー(string text)
    {
        var r = Read(text);

        Assert.NotNull(r.Error);
        Assert.Empty(r.Items);
    }

    [Fact]
    public void 取り込むとメモ_期限_優先度も付いて並び順のとおりに足される()
    {
        var (service, _) = Fixture.Create();
        service.Capture(CaptureLine.Parse("前からある"), PlanSlot.Later);
        var items = Read("""
            [ { "title": "A", "estimate": "30m", "goal": "線形代数", "project": "E資格", "slot": "week",
                "due": "2026-12-01", "priority": "high", "memo": "メモ" },
              { "title": "B" } ]
            """).Items;

        var added = service.ImportTasks(items, PlanSlot.Later);

        var a = added[0];
        Assert.Equal(("A", 30, "E資格", PlanSlot.Week), (a.Title, a.EstimateMinutes, a.Project, a.Slot));
        Assert.Equal("線形代数", service.FindGoal(a.GoalId)!.Name);
        Assert.Equal(("メモ", new DateOnly(2026, 12, 1), TaskPriority.High), (a.Memo, a.Due, a.Priority));
        var b = added[1];
        Assert.Equal((Estimate.Default, PlanSlot.Later), (b.EstimateMinutes, b.Slot));
        Assert.True(a.Order < b.Order);
        Assert.Equal(3, service.Data.Tasks.Count);
        Assert.True(service.HasOpenTask("A"));
    }

    [Fact]
    public void 読めていない件があれば何も足さない()
    {
        var (service, _) = Fixture.Create();
        var items = Read("""[{ "title": "A" }, { "title": "B", "estimate": "8h" }]""").Items;

        Assert.Throws<ArgumentException>(() => service.ImportTasks(items, PlanSlot.Later));
        Assert.Empty(service.Data.Tasks);
    }

    [Fact]
    public void 頼み方には今日と今ある名前が入る()
    {
        var prompt = TaskJson.Prompt(Today, ["線形代数"], ["E資格"]);

        Assert.Contains("2026-11-06", prompt);
        Assert.Contains("線形代数", prompt);
        Assert.Contains("E資格", prompt);
        // 頼み方の中の例は、そのまま取り込める
        var example = TaskJson.Read(prompt[prompt.IndexOf("```json", StringComparison.Ordinal)..], Today);
        Assert.Null(example.Error);
        Assert.True(Assert.Single(example.Items).IsValid);
    }
}
