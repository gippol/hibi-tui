using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// TextBlock にメモを Markdown 風に色分けして出す（<see cref="MemoStyle"/>）。表示を変えるだけで、記号は消さない。
/// リンク（<see cref="MemoLinks"/> が拾うもの）はクリックで開ける（開く前に確認する）。
/// </summary>
public static class MemoText
{
    public static readonly DependencyProperty MemoProperty = DependencyProperty.RegisterAttached(
        "Memo", typeof(string), typeof(MemoText), new PropertyMetadata(null, OnChanged));

    /// <summary>出す行数の上限（元の行で数える）。超えた分は「あと N 行」と出す。0 なら全部。</summary>
    public static readonly DependencyProperty MaxLinesProperty = DependencyProperty.RegisterAttached(
        "MaxLines", typeof(int), typeof(MemoText), new PropertyMetadata(0, OnChanged));

    public static string? GetMemo(DependencyObject d) => (string?)d.GetValue(MemoProperty);

    public static void SetMemo(DependencyObject d, string? value) => d.SetValue(MemoProperty, value);

    public static int GetMaxLines(DependencyObject d) => (int)d.GetValue(MaxLinesProperty);

    public static void SetMaxLines(DependencyObject d, int value) => d.SetValue(MaxLinesProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextBlock block) Build(block, GetMemo(block), GetMaxLines(block));
    }

    private static void Build(TextBlock block, string? memo, int maxLines)
    {
        block.Inlines.Clear();
        if (string.IsNullOrEmpty(memo)) return;

        var lines = memo.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var tones = MemoStyle.Classify(memo);
        var count = maxLines > 0 && lines.Length > maxLines ? maxLines : lines.Length;
        for (var r = 0; r < count; r++)
        {
            if (r > 0) block.Inlines.Add(new LineBreak());
            var line = lines[r];
            var tone = tones[r];
            IReadOnlyList<MemoLinks.Link> lineLinks = Array.IndexOf(tone, MemoTone.Link) >= 0 ? MemoLinks.Extract(line) : [];
            for (var i = 0; i < line.Length;)
            {
                var j = i;
                while (j < line.Length && tone[j] == tone[i]) j++;
                block.Inlines.Add(Segment(block, line[i..j], tone[i], lineLinks));
                i = j;
            }
        }
        if (count < lines.Length)
        {
            block.Inlines.Add(new LineBreak());
            block.Inlines.Add(new Run($"…（あと {lines.Length - count} 行。E で全部見る）") { Foreground = Brush("Faint"), FontSize = 12 });
        }
    }

    private static Inline Segment(TextBlock block, string text, MemoTone tone, IReadOnlyList<MemoLinks.Link> lineLinks)
    {
        if (tone == MemoTone.Link && ResolveLink(text, lineLinks) is { } link)
        {
            var hyperlink = new Hyperlink(new Run(text)) { Focusable = false, Foreground = Brush("Link"), ToolTip = "開く（O）: " + link.Target };
            hyperlink.Click += (_, e) =>
            {
                e.Handled = true;
                if (Window.GetWindow(block) is { } owner)
                {
                    if (Application.Current?.MainWindow is MainWindow main) main.RunModal(() => LinkOpener.Open(owner, link));
                    else LinkOpener.Open(owner, link);
                }
            };
            return hyperlink;
        }
        var run = new Run(text);
        switch (tone)
        {
            case MemoTone.Heading:
            case MemoTone.Bold:
                run.FontWeight = FontWeights.Bold;
                break;
            case MemoTone.Marker:
                run.FontWeight = FontWeights.Bold;
                run.Foreground = Brush("Muted");
                break;
            case MemoTone.Done:
                run.Foreground = Brush("Faint");
                run.TextDecorations = TextDecorations.Strikethrough;
                break;
            case MemoTone.Muted:
                run.Foreground = Brush("Faint");
                break;
            case MemoTone.Code:
                run.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
                run.Background = Brush("Surface2");
                break;
        }
        return run;
    }

    /// <summary>
    /// 空白を含む引用符付きのパスは外側の " が落ちて渡されるため、行全体から拾ったリンクの Text と突き合わせる。
    /// </summary>
    internal static MemoLinks.Link? ResolveLink(string text, IReadOnlyList<MemoLinks.Link> lineLinks) =>
        lineLinks.FirstOrDefault(l => string.Equals(l.Text, text, StringComparison.Ordinal))
        ?? (MemoLinks.Extract(text) is [var first, ..] ? first : null);

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);
}
