namespace Hibi.Core.Tests;

public class OrderTests
{
    private static string[] Titles(IEnumerable<TaskItem> ts) => ts.Select(t => t.Title).ToArray();

    [Fact]
    public void 追加した順に並び新しいものは最後()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A");
        svc.Add("B");
        svc.Add("C");
        Assert.Equal(["A", "B", "C"], Titles(svc.OpenTasks()));
    }

    [Fact]
    public void 上下に動かせて端では動かない()
    {
        var (svc, _) = Fixture.Create();
        var a = svc.Add("A");
        svc.Add("B");
        var c = svc.Add("C");
        var changed = 0;
        svc.Changed += () => changed++;

        Assert.True(svc.MoveOpen(c.Id, -1));
        Assert.Equal(["A", "C", "B"], Titles(svc.OpenTasks()));
        Assert.True(svc.MoveOpen(a.Id, +1));
        Assert.Equal(["C", "A", "B"], Titles(svc.OpenTasks()));

        Assert.False(svc.MoveOpen(c.Id, -1));
        Assert.Equal(2, changed);
    }

    [Fact]
    public void 範囲を絞ると見えている隣と入れ替わる()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A", "x");
        svc.Add("B", "y");
        var c = svc.Add("C", "x");

        // y を見えていないものとして C を上へ → A の前に来る
        Assert.True(svc.MoveOpen(c.Id, -1, t => t.Project == "x"));
        Assert.Equal(["C", "A", "B"], Titles(svc.OpenTasks()));
    }

    [Fact]
    public void 完了したタスクは動かさない()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A");
        var b = svc.Add("B");
        svc.Complete(b.Id);
        Assert.False(svc.MoveOpen(b.Id, -1));
    }

    [Fact]
    public void プロジェクトごとにまとめるとプロジェクト名の順でプロジェクトなしは最後()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("1", "web");
        svc.Add("2");
        svc.Add("3", "api");
        svc.Add("4", "web");
        svc.Add("5", "API");
        svc.Add("6", "api");

        Assert.True(svc.GroupOpenByProject());
        // 同じプロジェクトの中は元の手の並びのまま
        Assert.Equal(["5", "3", "6", "1", "4", "2"], Titles(svc.OpenTasks()));
    }

    [Fact]
    public void すでにまとまっていれば変えずに通知もしない()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A", "a");
        svc.Add("B", "b");
        svc.Add("C");
        var changed = 0;
        svc.Changed += () => changed++;

        Assert.False(svc.GroupOpenByProject());
        Assert.Equal(0, changed);
    }

    [Fact]
    public void 範囲を絞るとその中だけ並べ替えてほかの位置は動かさない()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A", "y");
        svc.Add("B", "z");
        svc.Add("C", "x");   // 見えていない
        svc.Add("D", "x");

        Assert.True(svc.GroupOpenByProject(t => t.Title != "C"));
        // A, B, D の席に x, y, z の順で入る。C は3番目のまま
        Assert.Equal(["D", "A", "C", "B"], Titles(svc.OpenTasks()));
    }

    [Fact]
    public void まとめても完了したタスクの並び順とは重ならない()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A", "b");
        var done = svc.Add("B");
        svc.Add("C", "a");
        svc.Complete(done.Id);

        svc.GroupOpenByProject();
        svc.Uncomplete(done.Id);
        Assert.Equal(3, svc.Data.Tasks.Select(t => t.Order).Distinct().Count());
        Assert.Equal(["C", "B", "A"], Titles(svc.OpenTasks()));
    }

    [Fact]
    public void 完了を取り消しても並び順は重ならない()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("A");
        var b = svc.Add("B");
        var c = svc.Add("C");
        svc.Complete(b.Id);
        svc.MoveOpen(c.Id, -1); // C, A
        svc.Uncomplete(b.Id);
        Assert.Equal(3, svc.OpenTasks().Select(t => t.Order).Distinct().Count());
    }
}

public class TaskFilterTests
{
    private static TaskItem T(string title, string? project = null) => new() { Title = title, Project = project };

    [Theory]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("api", true)]          // 大文字小文字を区別しない
    [InlineData("修正", true)]
    [InlineData("back", true)]         // プロジェクトにも当たる
    [InlineData("api 修正", true)]     // すべての語を含む
    [InlineData("api ログイン", false)]
    [InlineData("#back", true)]        // # はプロジェクトだけ
    [InlineData("#api", false)]
    [InlineData("#backend 修正", true)]
    public void タイトルとプロジェクトで絞り込む(string query, bool expected)
    {
        Assert.Equal(expected, TaskFilter.Matches(T("API修正", "backend"), query));
    }

    [Fact]
    public void プロジェクトなしは井桁の語に当たらない()
    {
        Assert.False(TaskFilter.Matches(T("API修正"), "#a"));
        Assert.True(TaskFilter.Matches(T("API修正"), "#"));
    }

    [Theory]
    [InlineData("認証", true)]         // まとまりの名前にも当たる
    [InlineData(">認", true)]          // > はまとまりだけ
    [InlineData("＞認", true)]         // 全角でも
    [InlineData(">api", false)]
    [InlineData("＃back", true)]
    [InlineData("メモの中身", false)]  // メモは探さない
    public void まとまりの名前でも絞り込みメモは探さない(string query, bool expected)
    {
        var task = new TaskItem { Title = "API修正", Project = "backend", Memo = "メモの中身" };
        Assert.Equal(expected, TaskFilter.Matches(task, query, "認証まわり"));
    }

    [Fact]
    public void まとまりがなければ山かっこの語に当たらない()
    {
        Assert.False(TaskFilter.Matches(T("API修正"), ">a"));
        Assert.True(TaskFilter.Matches(T("API修正"), ">"));
    }
}

public class ProjectListTests
{
    [Fact]
    public void 大文字小文字を区別せずに並ぶ()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("1", "Zeta");
        svc.Add("2", "alpha");
        svc.Add("3", "Beta");
        Assert.Equal(["alpha", "Beta", "Zeta"], svc.Projects());
    }

    [Fact]
    public void 大文字小文字だけ違う名前は別のプロジェクトで大文字が先()
    {
        var (svc, _) = Fixture.Create();
        svc.Add("1", "backend");
        svc.Add("2", "Backend");
        svc.Add("3", "backend");
        Assert.Equal(["Backend", "backend"], svc.Projects());
    }
}
