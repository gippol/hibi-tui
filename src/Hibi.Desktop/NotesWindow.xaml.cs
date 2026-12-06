using System.Windows;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// その日のふり返り（課題・学び・所感）を書く窓。決めたら <see cref="Result"/> に入れて閉じる（キャンセルなら null のまま）。
/// TUI 版の「ふり返りを書く」・日報のダイアログの下半分と同じ3つの欄。
/// </summary>
public partial class NotesWindow : Window
{
    internal DayNotes? Result { get; private set; }

    private readonly DayNotes _initial;

    internal NotesWindow(string heading, string sub, DayNotes notes, string okLabel)
    {
        _initial = notes;
        InitializeComponent();
        Heading.Text = heading;
        Sub.Text = sub;
        Ok.Content = okLabel;
        Problem.Text = NormalizeNewlines(notes.Problem ?? "");
        Try.Text = NormalizeNewlines(notes.Try ?? "");
        Note.Text = NormalizeNewlines(notes.Note ?? "");
        foreach (var box in new[] { Problem, Try, Note })
            InputMethod.SetPreferredImeState(box, InputMethodState.On);

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Closing += OnClosing;
        Loaded += (_, _) =>
        {
            // 所感から書くことが多いので、まだ何もなければ所感に、書きかけならその続きに置く
            var start = notes.Note is not null || (notes.Problem is null && notes.Try is null) ? Note
                : notes.Try is not null ? Try : Problem;
            start.Focus();
            start.CaretIndex = start.Text.Length;
        };
    }

    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private void Commit()
    {
        Result = new DayNotes(NormalizeNewlines(Problem.Text), NormalizeNewlines(Try.Text), NormalizeNewlines(Note.Text));
        DialogResult = true;
    }

    private bool IsEdited =>
        NormalizeNewlines(Problem.Text) != NormalizeNewlines(_initial.Problem ?? "")
        || NormalizeNewlines(Try.Text) != NormalizeNewlines(_initial.Try ?? "")
        || NormalizeNewlines(Note.Text) != NormalizeNewlines(_initial.Note ?? "");

    /// <summary>決めずに閉じるとき（Esc・キャンセル・×）、書き変えていたら捨ててよいか聞く。</summary>
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Result is not null || !IsEdited) return;
        var answer = MessageBox.Show(this, "書いた内容を保存せずに閉じますか？", "ふり返り",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        e.Cancel = answer != MessageBoxResult.Yes;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 日本語入力の変換中の Esc / Enter は変換に使うので、ここでは受けない（e.Key が ImeProcessed になる）
        if (e.Key == Key.Escape)
            DialogResult = false;
        else if (e.Key == Key.Enter && KeyRead.Ctrl)
            Commit();
        else
            return;
        e.Handled = true;
    }

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
