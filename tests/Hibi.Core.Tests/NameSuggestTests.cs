namespace Hibi.Core.Tests;

public class NameSuggestTests
{
    [Fact]
    public void まとまりを書いているところを見つける()
    {
        var text = "ログアウト ~1h >認証";

        var t = NameSuggest.TokenAt(text, text.Length);

        Assert.NotNull(t);
        Assert.Equal(NameKind.Goal, t.Kind);
        Assert.Equal("認証", t.Typed);
        Assert.Equal(text.IndexOf('>', StringComparison.Ordinal) + 1, t.Start);
        Assert.Equal(2, t.Length);
    }

    [Fact]
    public void カーソルが名前の途中なら打ったところまでで絞り_置き換えは語の終わりまで()
    {
        var text = "作業 >認証まわり ~1h";
        var caret = text.IndexOf('ま', StringComparison.Ordinal);

        var t = NameSuggest.TokenAt(text, caret)!;

        Assert.Equal("認証", t.Typed);
        Assert.Equal(5, t.Length);
    }

    [Fact]
    public void プロジェクトと作業分類はスラッシュの前後で分ける()
    {
        var text = "作業 #app/設";

        var activity = NameSuggest.TokenAt(text, text.Length)!;
        var project = NameSuggest.TokenAt(text, text.IndexOf('/', StringComparison.Ordinal))!;

        Assert.Equal(NameKind.Activity, activity.Kind);
        Assert.Equal("設", activity.Typed);
        Assert.Equal(NameKind.Project, project.Kind);
        Assert.Equal("app", project.Typed);
        Assert.Equal(3, project.Length);
    }

    [Theory]
    [InlineData("作業 ~1h", 6)]
    [InlineData("作業 >認証 ", 7)] // スペースのあと
    [InlineData("#123", 4)]
    public void 名前を書いていないところでは何も出さない(string text, int caret)
    {
        var t = NameSuggest.TokenAt(text, caret);

        Assert.True(t is null || t.Kind == NameKind.Project && text == "#123");
    }

    [Fact]
    public void 打ったばかりの記号だけでも全部を候補にする()
    {
        var t = NameSuggest.TokenAt("作業 >", 4)!;

        Assert.Equal("", t.Typed);
        Assert.Equal(["a", "b"], NameSuggest.Filter(["a", "b"], t.Typed));
    }

    [Fact]
    public void 先頭が合うものを先に_途中に含むものを後に出す()
    {
        var names = new[] { "日報の自動化", "認証まわり", "自動テスト", "Auth" };

        Assert.Equal(["自動テスト", "日報の自動化"], NameSuggest.Filter(names, "自動"));
        Assert.Equal(["Auth"], NameSuggest.Filter(names, "ａｕ")); // 全角・大文字小文字は無視
    }

    [Fact]
    public void スペースのある名前は_で打っても合う()
    {
        Assert.Equal(["hibi GUI化"], NameSuggest.Filter(["hibi GUI化"], "hibi_G"));
    }

    [Fact]
    public void 選んだ名前で置き換え_行の終わりならスペースを足す()
    {
        var text = "作業 >認\n次の行";
        var t = NameSuggest.TokenAt(text, 5)!;

        var (result, caret) = NameSuggest.Insert(text, t, "認証 まわり");

        Assert.Equal("作業 >認証_まわり \n次の行", result);
        Assert.Equal(result.IndexOf('\n', StringComparison.Ordinal), caret);
    }

    [Fact]
    public void プロジェクトのあとにはスペースを足さない_続けて作業分類を書けるように()
    {
        var t = NameSuggest.TokenAt("作業 #ap", 6)!;

        Assert.Equal(("作業 #app", 7), NameSuggest.Insert("作業 #ap", t, "app"));
    }

    [Theory]
    [InlineData("認証周り", "認証まわり")]   // 2文字違い
    [InlineData("認証まわり ", null)]        // 同じ
    [InlineData("ＡＰＰ", "app")]            // 全角・大文字
    [InlineData("経理", null)]               // 似ていない
    [InlineData("設定", "設計")]             // 短い名前は1文字違いまで
    public void 書き違いらしい名前を見つける(string name, string? expected)
    {
        Assert.Equal(expected, NameSuggest.Similar(["認証まわり", "app", "設計"], name));
    }

    [Fact]
    public void 行の中の名前を置き換える_作業分類は残す()
    {
        Assert.Equal("A ~1h >認証まわり #app", NameSuggest.ReplaceName("A ~1h >認証周り #app", NameKind.Goal, "認証まわり"));
        Assert.Equal("A　#hibi_desktop/設計 >x", NameSuggest.ReplaceName("A　#hibi/設計 >x", NameKind.Project, "hibi desktop"));
    }

    [Fact]
    public void 候補の並び_動いているまとまりが先_プロジェクトは最近触った順()
    {
        var (svc, clock) = Fixture.Create();
        var old = svc.Capture(CaptureLine.Parse("A >古い #p1"), PlanSlot.Today);
        svc.Complete(old.Id);
        clock.Advance(TimeSpan.FromDays(2));
        svc.Capture(CaptureLine.Parse("B >今 #p2"), PlanSlot.Today);
        clock.Advance(TimeSpan.FromHours(1));
        svc.Capture(CaptureLine.Parse("C #p1"), PlanSlot.Today);

        Assert.Equal(["今", "古い"], svc.GoalNamesForSuggest());
        Assert.Equal(["p1", "p2"], svc.ProjectNamesForSuggest());
    }
}
