namespace Hibi.Core.Tests;

public sealed class RepeatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hibi-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // 2026-11-06 は金曜日
    private static (TaskService Service, FakeClock Clock) Create() => Fixture.Create(FakeClock.At(2026, 11, 6, 9, 0));

    private static TaskItem AddRepeating(TaskService svc, string line) =>
        svc.Capture(CaptureLine.Parse(line), PlanSlot.Today);

    private static void NextDay(FakeClock clock, int days = 1) => clock.Advance(TimeSpan.FromDays(days));

    private static List<TaskItem> OpenOf(TaskService svc, TaskItem first) =>
        svc.OpenTasks().Where(t => t.RepeatId == first.RepeatId).ToList();

    // ---------- 記法 ----------

    [Theory]
    [InlineData("*毎日", "毎日")]
    [InlineData("*平日", "平日")]
    [InlineData("*月水金", "毎週 月・水・金")]
    [InlineData("*毎週土日", "毎週 日・土")]
    [InlineData("＊毎月15日", "毎月15日")]
    [InlineData("*毎月１", "毎月1日")]
    public void 繰り返しの書き方(string word, string label)
    {
        var r = CaptureLine.Parse($"日報を書く {word} ~15m");

        Assert.Equal("日報を書く", r.Title);
        Assert.Equal(label, r.Repeat?.Label);
        Assert.Equal(r.Repeat, RepeatPattern.Parse(r.Repeat!.Markup));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("*毎年")]
    [InlineData("*毎月32日")]
    [InlineData("*毎月0日")]
    [InlineData("*月月")]
    [InlineData("*重要*")]
    public void 繰り返しにならない語はタイトルに残して知らせる(string word)
    {
        var line = $"作業 {word}";
        var r = CaptureLine.Parse(line);

        Assert.Null(r.Repeat);
        Assert.Equal(line, r.Title);
        if (word.Length > 1) Assert.Equal([word], CaptureLine.UnknownRepeatWords(line));
    }

    [Fact]
    public void 書き直すときの一行に繰り返しが入り読み直すと同じになる()
    {
        var (svc, _) = Create();
        var t = AddRepeating(svc, @"\*毎日 を見直す ~15m *月水金");

        var text = CaptureLine.Format(t, null, svc.RepeatOf(t)?.Pattern);
        var again = CaptureLine.Parse(text);

        Assert.Equal(@"\*毎日 を見直す ~15m *月水金", text);
        Assert.Equal("*毎日 を見直す", again.Title);
        Assert.Equal(svc.RepeatOf(t)!.Pattern, again.Repeat);
    }

    [Theory]
    [InlineData(RepeatKind.Weekdays, 2026, 11, 6, true)] // 金
    [InlineData(RepeatKind.Weekdays, 2026, 11, 7, false)] // 土
    [InlineData(RepeatKind.Weekdays, 2026, 11, 8, false)] // 日
    public void 平日は月曜から金曜(RepeatKind kind, int y, int m, int d, bool occurs)
    {
        Assert.Equal(occurs, new RepeatPattern(kind).Occurs(new DateOnly(y, m, d)));
    }

    [Fact]
    public void 毎月の日がない月は末日()
    {
        var p = RepeatPattern.Monthly(31);

        Assert.True(p.Occurs(new DateOnly(2026, 2, 28)));
        Assert.False(p.Occurs(new DateOnly(2026, 3, 30)));
        Assert.True(p.Occurs(new DateOnly(2026, 3, 31)));
    }

    // ---------- 回を出す ----------

    [Fact]
    public void 完了したら次の日に今日へ新しい回が出る()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "メールを確認する ~15m >朝 #仕事/連絡 *毎日");
        svc.Update(t.Id, CaptureLine.Parse("メールを確認する ~15m *毎日"), new TaskDetails("受信箱を空に", null, TaskPriority.High));

        Assert.Empty(svc.RunRepeats()); // 付けた日はこのタスクが今日の回

        svc.Complete(t.Id);
        Assert.Empty(svc.RunRepeats()); // 同じ日のうちは出さない

        NextDay(clock);
        var next = Assert.Single(svc.RunRepeats());

        Assert.NotEqual(t.Id, next.Id);
        Assert.Equal("メールを確認する", next.Title);
        Assert.Equal(15, next.EstimateMinutes);
        Assert.Equal(t.GoalId, next.GoalId);
        Assert.Equal(("仕事", "連絡"), (next.Project, next.Activity));
        Assert.Equal("受信箱を空に", next.Memo);
        Assert.Equal(TaskPriority.High, next.Priority);
        Assert.Equal(PlanSlot.Today, next.Slot);
        Assert.Equal(t.RepeatId, next.RepeatId);
        Assert.False(next.IsCompleted);
        Assert.True(t.IsCompleted); // 前の回は完了のまま残る（日報に出る）
        Assert.Empty(svc.RunRepeats()); // 1日に1回だけ
    }

    [Fact]
    public void 終わっていなければ新しくは出さず今日へ持ち越す()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "日報を書く *毎日");
        svc.SetSlot(t.Id, PlanSlot.Later);

        NextDay(clock);
        Assert.Empty(svc.RunRepeats());

        Assert.Equal([t], OpenOf(svc, t));
        Assert.Equal(PlanSlot.Today, t.Slot);

        // 持ち越した日に終えても、その日のうちはもう出さない
        svc.Complete(t.Id);
        Assert.Empty(svc.RunRepeats());
        NextDay(clock);
        Assert.Single(svc.RunRepeats());
    }

    [Fact]
    public void 開かなかった日があっても出すのは1回だけ()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "ストレッチ *毎日");
        svc.Complete(t.Id);

        NextDay(clock, 5);
        Assert.Single(svc.RunRepeats());
        Assert.Single(OpenOf(svc, t));
    }

    [Fact]
    public void 平日の繰り返しは土日に出さない()
    {
        var (svc, clock) = Create(); // 金曜
        var t = AddRepeating(svc, "朝会 *平日");
        svc.Complete(t.Id);

        NextDay(clock); // 土
        Assert.Empty(svc.RunRepeats());
        NextDay(clock); // 日
        Assert.Empty(svc.RunRepeats());
        NextDay(clock); // 月
        Assert.Single(svc.RunRepeats());
    }

    [Fact]
    public void 決めた曜日を過ぎてから開いても出す()
    {
        var (svc, clock) = Create(); // 金曜
        var t = AddRepeating(svc, "週次レビュー *月");
        svc.Complete(t.Id);

        NextDay(clock, 4); // 火曜（月曜は開かなかった）
        Assert.Single(svc.RunRepeats());
        NextDay(clock); // 水曜
        Assert.Empty(svc.RunRepeats());
    }

    [Fact]
    public void 業務日の切り替わり時刻で日が変わる()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "日記 *毎日");
        svc.Complete(t.Id);

        clock.Set(FakeClock.At(2026, 11, 7, 3, 59)); // 切り替わり（4:00）の前はまだ 11/6
        Assert.Empty(svc.RunRepeats());
        clock.Set(FakeClock.At(2026, 11, 7, 4, 0));
        Assert.Single(svc.RunRepeats());
    }

    [Fact]
    public void 書き直した中身が次の回に使われる()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "読書 ~30m *毎日");
        svc.Update(t.Id, CaptureLine.Parse("読書（技術書） ~1h *毎日"));
        svc.Complete(t.Id);

        NextDay(clock);
        var next = Assert.Single(svc.RunRepeats());

        Assert.Equal("読書（技術書）", next.Title);
        Assert.Equal(60, next.EstimateMinutes);
    }

    [Fact]
    public void 書き直して繰り返しを消すと止まり今の回はふつうのタスクになる()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "散歩 *毎日");
        svc.Update(t.Id, CaptureLine.Parse("散歩"));

        Assert.Null(t.RepeatId);
        Assert.Empty(svc.Data.Repeats);
        svc.Complete(t.Id);
        NextDay(clock);
        Assert.Empty(svc.RunRepeats());
    }

    [Fact]
    public void 書き直して繰り返しの日を変えられる()
    {
        var (svc, clock) = Create(); // 金曜
        var t = AddRepeating(svc, "ゴミ出し *毎日");
        svc.Update(t.Id, CaptureLine.Parse("ゴミ出し *月木"));
        svc.Complete(t.Id);

        NextDay(clock); // 土
        Assert.Empty(svc.RunRepeats());
        NextDay(clock, 2); // 月
        Assert.Single(svc.RunRepeats());
        Assert.Single(svc.Data.Repeats);
    }

    [Fact]
    public void 今の回を消しても繰り返しは続く()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "英単語 ~15m *毎日");
        svc.Delete(t.Id);

        NextDay(clock);
        var next = Assert.Single(svc.RunRepeats());
        Assert.Equal("英単語", next.Title);
        Assert.Equal(15, next.EstimateMinutes);
    }

    [Fact]
    public void 繰り返しのタスクは分けられない()
    {
        var (svc, _) = Create();
        var t = AddRepeating(svc, "週次の振り返り ~2h *金");

        Assert.Throws<InvalidOperationException>(() => svc.Split(t.Id, CaptureLine.ParseLines("ログを見る\nまとめる")));
        Assert.Single(svc.Data.Tasks);
    }

    [Fact]
    public void まとまりが消えていたら付けずに出す()
    {
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "片付け >部屋 *毎日");
        svc.Complete(t.Id);
        svc.Data.Goals.Clear();

        NextDay(clock);
        Assert.Null(Assert.Single(svc.RunRepeats()).GoalId);
    }

    [Fact]
    public void まとまりの進み具合に繰り返しの回は数えない()
    {
        var (svc, clock) = Create();
        var a = svc.Capture(CaptureLine.Parse("設計する ~1h >アプリ"), PlanSlot.Today);
        svc.Capture(CaptureLine.Parse("実装する ~2h >アプリ"), PlanSlot.Week);
        var r = AddRepeating(svc, "進みを記録する ~15m >アプリ *毎日");
        var goal = svc.FindGoal(a.GoalId)!.Id;
        svc.Complete(a.Id);

        for (var i = 0; i < 3; i++)
        {
            foreach (var t in svc.OpenTasks().Where(t => t.RepeatId is not null)) svc.Complete(t.Id);
            NextDay(clock);
            svc.RunRepeats();
        }

        Assert.Equal((1, 2, 120), svc.GoalProgress(goal));

        // 止めても、完了した回は数えないまま。今の回はふつうのタスクとして数える
        var current = svc.OpenTasks().Single(t => t.RepeatId is not null);
        svc.Update(current.Id, CaptureLine.Parse("進みを記録する ~15m"));
        Assert.Equal((1, 3, 135), svc.GoalProgress(goal));
        Assert.All(svc.Data.Tasks.Where(t => t.Title == "進みを記録する" && t.IsCompleted), t => Assert.NotNull(t.RepeatId));
        Assert.Null(svc.RepeatOf(r));
    }

    [Fact]
    public void 何も出さない日は保存もしない()
    {
        var (svc, _) = Create();
        AddRepeating(svc, "日報を書く *毎日");
        var changed = 0;
        svc.Changed += () => changed++;

        svc.RunRepeats();

        Assert.Equal(0, changed);
    }

    // ---------- 日報の明日の予定 ----------

    private static string TomorrowSection(string report)
    {
        var start = report.IndexOf("## 明日の予定\n", StringComparison.Ordinal) + "## 明日の予定\n".Length;
        var end = report.IndexOf("\n\n", start, StringComparison.Ordinal);
        return (end < 0 ? report[start..] : report[start..end]).TrimEnd('\n');
    }

    [Fact]
    public void 日報の明日の予定に次の回が出る繰り返しを載せる()
    {
        var (svc, clock) = Create(); // 金曜
        clock.Set(FakeClock.At(2026, 11, 5, 9, 0)); // 木曜に付ける
        AddRepeating(svc, "メールを確認する *毎日");
        AddRepeating(svc, "朝会 *平日");
        AddRepeating(svc, "週次レビュー *金");
        AddRepeating(svc, "家賃を払う *毎月27日");
        var task = svc.Capture(CaptureLine.Parse("設計を書く"), PlanSlot.Today);
        foreach (var t in svc.OpenTasks().Where(t => t.RepeatId is not null)) svc.Complete(t.Id);
        svc.SetTomorrow(svc.Today, [task.Id]);

        var lines = TomorrowSection(ReportGenerator.Generate(svc, svc.Today));

        Assert.Equal("""
            - 設計を書く
            - メールを確認する（毎日）
            - 朝会（平日）
            - 週次レビュー（毎週 金）
            """.ReplaceLineEndings("\n"), lines);
    }

    [Fact]
    public void 金曜の日報には月曜までに出る繰り返しを載せる()
    {
        var (svc, _) = Create(); // 金曜
        AddRepeating(svc, "週次の計画 *月");
        AddRepeating(svc, "朝会 *平日");
        AddRepeating(svc, "水曜の定例 *水");
        foreach (var t in svc.OpenTasks()) svc.Complete(t.Id);
        svc.SetTomorrow(svc.Today, []);

        var lines = TomorrowSection(ReportGenerator.Generate(svc, svc.Today));

        Assert.Equal("- 週次の計画（毎週 月）\n- 朝会（平日）", lines);
    }

    [Fact]
    public void 予定に入っている持ち越しの回とは重ねない()
    {
        var (svc, _) = Create();
        var t = AddRepeating(svc, "日報を書く *毎日");
        svc.SetTomorrow(svc.Today, [t.Id]);

        Assert.Equal("- 日報を書く（毎日）", TomorrowSection(ReportGenerator.Generate(svc, svc.Today)));
    }

    [Fact]
    public void 予定を選んでいない日には繰り返しも載せない()
    {
        var (svc, _) = Create();
        AddRepeating(svc, "日報を書く *毎日");

        Assert.Equal("なし", TomorrowSection(ReportGenerator.Generate(svc, svc.Today)));
    }

    // ---------- JSON から取り込む ----------

    [Theory]
    [InlineData("毎日", "毎日")]
    [InlineData("*平日", "平日")]
    [InlineData("weekdays", "平日")]
    [InlineData("Daily", "毎日")]
    [InlineData("月水金", "毎週 月・水・金")]
    [InlineData("毎月1日", "毎月1日")]
    public void JSONの繰り返しを読む(string value, string label)
    {
        var item = Assert.Single(TaskJson.Read($$"""[{ "title": "朝会", "repeat": "{{value}}" }]""", new DateOnly(2026, 11, 6)).Items);

        Assert.True(item.IsValid);
        Assert.Equal(label, item.Line.Repeat?.Label);
    }

    [Fact]
    public void JSONの読めない繰り返しは理由を出す()
    {
        var item = Assert.Single(TaskJson.Read("""[{ "title": "朝会", "repeat": "毎年" }]""", new DateOnly(2026, 11, 6)).Items);

        Assert.False(item.IsValid);
        Assert.Contains("繰り返し「毎年」", item.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void JSONから取り込んだ繰り返しは次の回も出る()
    {
        var (svc, clock) = Create();
        var items = TaskJson.Read("""[{ "title": "朝会", "estimate": "15m", "priority": "high", "repeat": "毎日" }]""", svc.Today).Items;
        var t = Assert.Single(svc.ImportTasks(items, PlanSlot.Later));
        svc.Complete(t.Id);

        NextDay(clock);
        var next = Assert.Single(svc.RunRepeats());
        Assert.Equal(("朝会", 15, TaskPriority.High), (next.Title, next.EstimateMinutes, next.Priority));
    }

    // ---------- 保存 ----------

    [Fact]
    public void 保存して読み込むと繰り返しが残る()
    {
        var store = new TaskStore(_dir);
        var (svc, clock) = Create();
        var t = AddRepeating(svc, "朝会 *月水金");
        AddRepeating(svc, "家賃を払う *毎月27日");
        svc.Complete(t.Id);
        store.Save(svc.Data);

        var json = File.ReadAllText(store.DataPath);
        var loaded = new TaskService(store.Load(), svc.Calendar, clock);

        Assert.Contains("\"kind\": \"weekly\"", json);
        Assert.Contains("\"kind\": \"monthly\"", json);
        Assert.Equal(2, loaded.Data.Repeats.Count);
        Assert.Equal(RepeatPattern.Parse("*月水金"), loaded.RepeatOf(loaded.Find(t.Id)!)?.Pattern);

        NextDay(clock, 3); // 月曜
        Assert.Equal("朝会", Assert.Single(loaded.RunRepeats()).Title);
    }

    [Fact]
    public void 古いデータは繰り返しなしで読める()
    {
        Directory.CreateDirectory(_dir);
        var store = new TaskStore(_dir);
        File.WriteAllText(store.DataPath, """
            {
              "schemaVersion": 9,
              "tasks": [ { "id": "6f1c3a52-6ad3-4a3b-9a49-6a1f2b3c4d5e", "title": "古いタスク", "createdAt": "2026-11-01T09:00:00+09:00" } ]
            }
            """);

        var data = store.Load();

        Assert.Empty(data.Repeats);
        Assert.Null(Assert.Single(data.Tasks).RepeatId);
        Assert.Equal(TaskData.CurrentSchemaVersion, data.SchemaVersion);
    }
}
