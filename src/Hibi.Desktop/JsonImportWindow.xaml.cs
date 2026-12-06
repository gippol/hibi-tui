using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// JSON（LLM に作ってもらったタスク案など。<see cref="TaskJson"/>）を貼って、選んだものをタスクにする窓。
/// 入れる先を書いていないタスクは「あとで」へ。
/// </summary>
public partial class JsonImportWindow : Window
{
    private const PlanSlot DefaultSlot = PlanSlot.Later;

    private readonly TaskService _service;
    private List<JsonImportRowVm> _rows = [];
    private string? _readError;

    /// <summary>取り込んだタスクの数（閉じたあとに見る）。</summary>
    internal int ImportedCount { get; private set; }

    /// <param name="text">初めに入れておく文（ドロップしたファイルの中身など）。null ならクリップボードが JSON のときだけそれを入れる。</param>
    /// <param name="source">どこから読んだか（ファイル名など。見出しの横に出す）。</param>
    internal JsonImportWindow(TaskService service, string? text, string? source)
    {
        _service = service;
        InitializeComponent();
        Sub.Text = source ?? "";
        Input.Text = text ?? (ClipboardText() is { } clip && TaskJson.Read(clip, service.Today).Items.Count > 0 ? clip : "");

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) =>
        {
            Input.Focus();
            Input.CaretIndex = 0;
            Reload();
        };
    }

    private static string? ClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (ExternalException)
        {
            return null;
        }
    }

    /// <summary>手でチェックを変えたタスクのキー（タイトルと何番目の出現か）と、変えたあとの状態（貼り直しても手で変えたとおりにする）。</summary>
    private readonly Dictionary<(string Title, int Occurrence), bool> _toggled = [];

    /// <summary>
    /// 貼った文を読み直す。チェックは、読めて重なりのないものに付ける（手で変えたものはそのとおり）。
    /// 重なり: 同じタイトルの未完了タスクがある、または同じ JSON の前のほうに同じタイトルがある。
    /// </summary>
    private void Reload()
    {
        _rows = [];
        _readError = null;
        if (Input.Text.Trim().Length > 0)
        {
            var read = TaskJson.Read(Input.Text, _service.Today);
            _readError = read.Error;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var i in read.Items)
            {
                var duplicate = i.IsValid && (_service.HasOpenTask(i.Line.Title) || !seen.Add(i.Line.Title));
                var title = i.Line.Title.Length > 0 ? i.Line.Title : "（タイトルなし）";
                var occurrence = counts.GetValueOrDefault(title);
                counts[title] = occurrence + 1;
                var row = new JsonImportRowVm(i, occurrence, Describe(i, duplicate), duplicate);
                row.IsChecked = i.IsValid && (_toggled.TryGetValue(row.ToggleKey, out var on) ? on : !duplicate);
                _rows.Add(row);
            }
        }
        Rows.ItemsSource = _rows;
        Update();
    }

    private string Describe(TaskJson.Item item, bool duplicate)
    {
        if (!item.IsValid) return item.Problem!;
        var line = item.Line;
        var parts = new List<string> { $"→ {PlanSlots.LabelOf(line.Slot ?? DefaultSlot)}", Estimate.Format(line.EstimateMinutes ?? Estimate.Default) };
        if (line.Goal is { } g) parts.Add($">{g}");
        if (line.Project is { } p) parts.Add(line.Activity is { } a ? $"#{p}/{a}" : $"#{p}");
        if (item.Details.Due is { } d) parts.Add($"〆{DueText.Label(d, _service.Today)}");
        if (item.Details.Priority == TaskPriority.High) parts.Add("高");
        if (item.Details.Priority == TaskPriority.Low) parts.Add("低");
        if (line.Repeat is { } r) parts.Add("↻ " + r.Label);
        if (item.Details.Memo is not null) parts.Add("メモあり");
        if (duplicate) parts.Add("（同じタイトルのタスクがあります）");
        return string.Join("  ", parts);
    }

    private void Update()
    {
        var count = _rows.Count(r => r.IsChecked);
        var invalid = _rows.Count(r => !r.IsValid);
        var error = _readError
            ?? (invalid > 0 ? $"{invalid}件は読めないので取り込みません（理由は各行に出しています）" : null);
        Error.Text = error ?? "";
        Error.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        Ok.Content = count == 0 ? "取り込む" : $"{count}件を取り込む";
        Ok.IsEnabled = count > 0;
    }

    private void Commit()
    {
        var items = _rows.Where(r => r.IsChecked).Select(r => r.Item).ToList();
        if (items.Count == 0) return;
        try
        {
            _service.ImportTasks(items, DefaultSlot);
            ImportedCount = items.Count;
            DialogResult = true;
        }
        catch (ArgumentException ex)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
    }

    private void OnCopyPrompt(object sender, RoutedEventArgs e)
    {
        var prompt = TaskJson.Prompt(_service.Today, _service.ActiveGoals().Select(g => g.Name), _service.ProjectNamesForSuggest());
        try
        {
            Clipboard.SetText(prompt);
            Copied.Text = "頼み方をコピーしました。LLM に貼り、「やりたいこと」を書き換えて送ってください";
        }
        catch (ExternalException)
        {
            Copied.Text = "クリップボードを使えませんでした。もう一度押してください";
        }
        Copied.Visibility = Visibility.Visible;
    }

    private void OnPaste(object sender, RoutedEventArgs e)
    {
        if (ClipboardText() is { } text) Input.Text = text;
        Input.Focus();
    }

    private void Toggle(object sender)
    {
        if ((sender as FrameworkElement)?.DataContext is not JsonImportRowVm { IsValid: true } row) return;
        row.IsChecked = !row.IsChecked;
        _toggled[row.ToggleKey] = row.IsChecked;
        Update();
    }

    private void OnToggle(object sender, RoutedEventArgs e) => Toggle(sender);

    private void OnTitleClick(object sender, MouseButtonEventArgs e) => Toggle(sender);

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) Reload();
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

/// <summary>JSON から取り込む窓の1行（タスク1件）。</summary>
public sealed class JsonImportRowVm : Observable
{
    private bool _isChecked;

    internal JsonImportRowVm(TaskJson.Item item, int occurrence, string note, bool duplicate)
    {
        Item = item;
        Occurrence = occurrence;
        Note = note;
        NoteBrush = (Brush)Application.Current.FindResource(!item.IsValid || duplicate ? "Warn" : "Faint");
    }

    internal TaskJson.Item Item { get; }
    internal int Occurrence { get; }
    internal (string Title, int Occurrence) ToggleKey => (Title, Occurrence);

    public string Title => Item.Line.Title.Length > 0 ? Item.Line.Title : "（タイトルなし）";

    public bool IsValid => Item.IsValid;

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    public string Note { get; }

    public Brush NoteBrush { get; }
}
