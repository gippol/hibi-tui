namespace Hibi.Core.Tests;

public class DueTextTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    [Theory]
    [InlineData("12/8", 2026, 12, 8)]
    [InlineData("12-8", 2026, 12, 8)]
    [InlineData("１２／８", 2026, 12, 8)]       // 全角
    [InlineData("12月8日", 2026, 12, 8)]
    [InlineData("12/6", 2026, 12, 6)]          // 今日は今年
    [InlineData("12/5", 2027, 12, 5)]          // 今日より前なら来年
    [InlineData("1/5", 2027, 1, 5)]
    [InlineData("2026-12-01", 2026, 12, 1)]    // 年を書けば過ぎた日も
    [InlineData("2026/1/5", 2026, 1, 5)]
    [InlineData("2027年2月3日", 2027, 2, 3)]
    [InlineData("今日", 2026, 12, 6)]
    [InlineData("明日", 2026, 12, 7)]
    [InlineData(" あした ", 2026, 12, 7)]
    public void 読める(string text, int y, int m, int d)
    {
        Assert.True(DueText.TryParse(text, Today, out var due));
        Assert.Equal(new DateOnly(y, m, d), due);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void 空なら期限なし(string? text)
    {
        Assert.True(DueText.TryParse(text, Today, out var due));
        Assert.Null(due);
    }

    [Theory]
    [InlineData("2/30")]
    [InlineData("13/1")]
    [InlineData("来週")]
    [InlineData("12/8/2026")]
    [InlineData("26-12-8")]
    public void 読めない(string text)
    {
        Assert.False(DueText.TryParse(text, Today, out _));
    }

    [Theory]
    [InlineData(2026, 12, 8, "12/8")]
    [InlineData(2027, 3, 1, "3/1")]            // 来年でも、短く書けば同じ日になる
    [InlineData(2026, 12, 1, "2026-12-01")]    // 過ぎた日は短く書くと来年になるので年を付ける
    [InlineData(2028, 1, 1, "2028-01-01")]
    public void 入力欄には読み直して同じ日になる形で出す(int y, int m, int d, string expected)
    {
        var due = new DateOnly(y, m, d);
        Assert.Equal(expected, DueText.ToInput(due, Today));
        Assert.True(DueText.TryParse(expected, Today, out var back));
        Assert.Equal(due, back);
    }

    [Theory]
    [InlineData(2026, 12, 6, "今日")]
    [InlineData(2026, 12, 7, "明日")]
    [InlineData(2026, 12, 20, "12/20")]
    [InlineData(2027, 1, 5, "2027/1/5")]
    public void 一覧の形(int y, int m, int d, string expected)
    {
        Assert.Equal(expected, DueText.Label(new DateOnly(y, m, d), Today));
    }
}
