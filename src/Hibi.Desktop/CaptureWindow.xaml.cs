using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

public enum CaptureMode
{
    /// <summary>新しいタスクを足す。</summary>
    Add,
    /// <summary>大きいタスクを小さく分ける。</summary>
    Split,
    /// <summary>1つのタスクを書き直す。</summary>
    Edit,
}

/// <summary>一行記法でタスクを足す・分ける・書き直す窓。読み取った結果を下に出してから確定する。</summary>
public partial class CaptureWindow : Window
{
    private readonly TaskService _service;
    private readonly CaptureMode _mode;
    private readonly TaskItem? _target;
    private PlanSlot _slot;
    private NameToken? _token;
    private List<SuggestVm> _suggestions = [];
    private int _suggestIndex;
    private bool _suggestDismissed;

    /// <summary>確定したとき。足した（分けた）タスク、書き直したならそのタスク。</summary>
    public event Action<IReadOnlyList<TaskItem>>? Committed;

    internal CaptureWindow(TaskService service, CaptureMode mode, TaskItem? target, PlanSlot slot)
    {
        if (mode != CaptureMode.Add) ArgumentNullException.ThrowIfNull(target);
        _service = service;
        _mode = mode;
        _target = target;
        _slot = slot;
        InitializeComponent();
        InputMethod.SetPreferredImeState(Input, InputMethodState.On);

        switch (mode)
        {
            case CaptureMode.Split:
                Title = Heading.Text = $"「{target!.Title}」を小さく分ける";
                Sub.Text = "このタスクがまとまりになり、1行ずつ小さなタスクになります";
                Hint.Text = "1行が1タスク。4h までの大きさで書いてください";
                break;
            case CaptureMode.Edit:
                Title = Heading.Text = "書き直す";
                Sub.Text = "タイトルは置き換え、記法で書いたものだけ変わります";
                Hint.Text = "1行で書いてください";
                Input.Text = CaptureLine.Format(target!, service.FindGoal(target!.GoalId)?.Name);
                Input.AcceptsReturn = false;
                SlotRow.Visibility = Visibility.Collapsed;
                break;
            default:
                Sub.Text = "どのアプリからでも Ctrl+Alt+Space で呼び出せます";
                break;
        }
        SlotLegend.Text = string.Join("  ", PlanSlots.All.Select(x => "@" + x.Label));
        UpdateSlotButtons();
        UpdatePreview();

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        // 候補の窓はウィンドウについて動かないので、動かしたり離れたりしたら閉じる
        LocationChanged += (_, _) => HideSuggest();
        Deactivated += (_, _) => HideSuggest();
        Loaded += (_, _) =>
        {
            Input.Focus();
            Input.CaretIndex = Input.Text.Length;
        };
    }

    /// <summary>区切りを書かなかった行に、選んでいる区切りを入れたもの。</summary>
    private List<CaptureLine.Result> Lines() => NumberedLines().Select(x => x.Line).ToList();

    /// <summary>空でない行と、それが入力欄の何行目か（書き違いを直すときに使う）。</summary>
    private List<(int Index, CaptureLine.Result Line)> NumberedLines() =>
        Input.Text.Split('\n')
            .Select((text, i) => (i, text))
            .Where(x => !string.IsNullOrWhiteSpace(x.text))
            .Select(x =>
            {
                var l = CaptureLine.Parse(x.text);
                return (x.i, _mode == CaptureMode.Edit ? l : l with { Slot = l.Slot ?? _slot });
            })
            .ToList();

    private void UpdatePreview()
    {
        var numbered = NumberedLines();
        var rawLines = Input.Text.Split('\n');
        var caretToken = NameSuggest.TokenAt(Input.Text, Input.CaretIndex);
        var caretLine = Input.Text.AsSpan(0, Math.Min(Input.CaretIndex, Input.Text.Length)).Count('\n');
        var lines = numbered.Select(x => x.Line).ToList();
        var nextColor = GoalPalette.Next(_service);
        var splitGoal = _mode == CaptureMode.Split ? _service.FindGoal(_target!.GoalId)?.Name ?? _target.Title : null;
        var goalNames = _service.GoalNamesForSuggest();
        var projectNames = _service.ProjectNamesForSuggest();

        Preview.ItemsSource = numbered.Select(x =>
        {
            var l = x.Line;
            var fixes = new List<NameFixVm>();
            if (l.Goal is { } typedGoal && NameSuggest.Similar(goalNames, typedGoal) is { } g2)
                fixes.Add(new NameFixVm(x.Index, NameKind.Goal, g2, $"まとまり「{g2}」のことですか？"));
            if (l.Project is { } typedProject && NameSuggest.Similar(projectNames, typedProject) is { } p2)
                fixes.Add(new NameFixVm(x.Index, NameKind.Project, p2, $"プロジェクト「{p2}」のことですか？"));
            foreach (var word in CaptureLine.UnknownSlotWords(rawLines[x.Index]))
            {
                // 打っている途中の言葉は候補で選ぶので、まだ知らせない
                if (caretToken is { Kind: NameKind.Slot } ct && caretLine == x.Index && ct.Typed == word) continue;
                // 入れる先は短い言葉が多い（今日・明日）ので、表記ゆれだけを似ているとみる
                var keyword = TaskService.FindSimilarName(PlanSlots.All.SelectMany(s => s.Keywords), word);
                var label = keyword is null ? null : PlanSlots.All.First(s => s.Keywords.Contains(keyword)).Label;
                fixes.Add(label is null
                    ? new NameFixVm(x.Index, NameKind.Slot, null, $"「@{word}」は入れる先として読めません（{SlotLegend.Text.Replace("  ", " ", StringComparison.Ordinal)}）")
                    : new NameFixVm(x.Index, NameKind.Slot, label, $"入れる先「{label}」のことですか？"));
            }
            var goalName = l.Goal ?? splitGoal;
            var goal = goalName is null ? null : _service.Data.Goals.Find(g => g.Name == goalName);
            var color = goal is null ? nextColor : GoalPalette.Of(_service, goal.Id);
            return new PreviewVm
            {
                SlotLabel = _mode == CaptureMode.Edit ? (l.Slot is { } s ? MainWindow.LabelOf(s) : "") : MainWindow.LabelOf(l.Slot ?? _slot),
                Title = l.Title.Length == 0 ? "（タイトルなし）" : l.Title,
                EstimateText = l.EstimateMinutes is { } e ? "~" + Estimate.Format(e)
                    : _mode == CaptureMode.Edit ? "" : $"~{Estimate.Format(Estimate.Default)}（仮）",
                EstimateWarn = l.Problem == CaptureLine.Problem.TooLarge,
                HasGoal = goalName is not null,
                GoalText = goalName is null ? "" : goalName + (goal is null ? "（新しく作る）" : ""),
                ChipForeground = GoalPalette.Brush(color),
                ChipBackground = GoalPalette.Tint(color),
                HasProject = l.Project is not null,
                ProjectText = "#" + l.Project + (l.Activity is null ? "" : "/" + l.Activity),
                Error = l.Problem switch
                {
                    CaptureLine.Problem.NoTitle => "タイトルがありません",
                    CaptureLine.Problem.TooLarge => $"{Estimate.Format(Estimate.Max)} を超えています。もっと小さく分けましょう",
                    CaptureLine.Problem.EmptyName => "まとまりかプロジェクトの名前が空です",
                    _ => "",
                },
                Fixes = fixes,
            };
        }).ToList();
        PreviewBox.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Ok.IsEnabled = lines.Count > 0 && lines.All(l => l.IsValid) && (_mode != CaptureMode.Edit || lines.Count == 1);
        Ok.Content = _mode switch
        {
            CaptureMode.Split => lines.Count > 0 ? $"{lines.Count} 件に分ける" : "分ける",
            CaptureMode.Edit => "保存",
            _ => lines.Count > 0 ? $"{lines.Count} 件を追加" : "追加",
        };
        Error.Visibility = Visibility.Collapsed;
    }

    private void Commit()
    {
        if (!Ok.IsEnabled) return;
        var lines = Lines();
        try
        {
            IReadOnlyList<TaskItem> result = _mode switch
            {
                CaptureMode.Split => _service.Split(_target!.Id, lines),
                CaptureMode.Edit => Edit(lines[0]),
                _ => _service.CaptureAll(lines, _slot),
            };
            Committed?.Invoke(result);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
    }

    private TaskItem[] Edit(CaptureLine.Result line)
    {
        _service.Update(_target!.Id, line);
        return [_target];
    }

    private void SetSlot(PlanSlot slot)
    {
        _slot = slot;
        UpdateSlotButtons();
        UpdatePreview();
    }

    private void UpdateSlotButtons() =>
        SlotOptions.ItemsSource = PlanSlots.All
            .Select((s, i) => new SlotOptionVm(s.Slot, s.Label, s.Slot == _slot, $"Ctrl+{i + 1}"))
            .ToList();

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        _suggestDismissed = false;
        UpdatePreview();
        UpdateSuggest();
    }

    private void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        UpdateSuggest();
        // カーソルが離れた @言葉 を知らせるため
        if (IsLoaded) UpdatePreview();
    }

    // ---------- 名前の候補 ----------

    /// <summary>カーソルが &gt; や # のあとの名前にあれば、合う名前を出す。</summary>
    private void UpdateSuggest()
    {
        if (!IsLoaded || _suggestDismissed || Input.SelectionLength > 0
            || NameSuggest.TokenAt(Input.Text, Input.CaretIndex) is not { } token)
        {
            HideSuggest();
            return;
        }
        var names = token.Kind switch
        {
            NameKind.Goal => _service.GoalNamesForSuggest(),
            NameKind.Project => _service.ProjectNamesForSuggest(),
            // 入れる先は読み（こんしゅう など）でも絞り込む
            NameKind.Slot => PlanSlots.All.Where(x => NameSuggest.Filter(x.Keywords, token.Typed).Count > 0).Select(x => x.Label).ToList(),
            _ => _service.Activities(),
        };
        var matches = token.Kind == NameKind.Slot ? names : NameSuggest.Filter(names, token.Typed);
        if (matches.Count == 0 || matches is [var only] && only == token.Typed)
        {
            HideSuggest();
            return;
        }

        _token = token;
        _suggestions = matches.Select(n => Candidate(token.Kind, n)).ToList();
        _suggestIndex = 0;
        _suggestions[0].IsSelected = true;
        SuggestList.ItemsSource = _suggestions;

        var at = Input.GetRectFromCharacterIndex(Math.Max(0, token.Start - 1));
        if (at.IsEmpty) return;
        Suggest.HorizontalOffset = at.Left;
        Suggest.VerticalOffset = at.Bottom + 4;
        Suggest.IsOpen = true;
    }

    private SuggestVm Candidate(NameKind kind, string name)
    {
        if (kind == NameKind.Goal && _service.Data.Goals.Find(g => g.Name == name) is { } goal)
        {
            var (_, total, remaining) = _service.GoalProgress(goal.Id);
            var open = _service.Data.Tasks.Count(t => t.GoalId == goal.Id && !t.IsCompleted);
            return new SuggestVm
            {
                Name = name,
                Color = GoalPalette.Brush(GoalPalette.Of(_service, goal.Id)),
                Detail = open > 0 ? $"残り {Estimate.Format(remaining)}・{open}件" : $"すべて完了・{total}件",
            };
        }
        if (kind == NameKind.Slot && PlanSlots.All.FirstOrDefault(x => x.Label == name) is { } slot)
        {
            var open = _service.OpenIn(slot.Slot);
            return new SuggestVm { Name = name, Detail = $"{open.Count}件・見積もり計 {Estimate.Format(TaskService.EstimateTotal(open))}" };
        }
        if (kind == NameKind.Project)
        {
            var open = _service.Data.Tasks.Count(t => t.Project == name && !t.IsCompleted);
            return new SuggestVm { Name = name, Detail = open > 0 ? $"未完了 {open}件" : "" };
        }
        return new SuggestVm { Name = name };
    }

    private void MoveSuggest(int delta)
    {
        _suggestions[_suggestIndex].IsSelected = false;
        _suggestIndex = (_suggestIndex + delta + _suggestions.Count) % _suggestions.Count;
        _suggestions[_suggestIndex].IsSelected = true;
    }

    private void AcceptSuggest(string name)
    {
        if (_token is null) return;
        var (text, caret) = NameSuggest.Insert(Input.Text, _token, name);
        HideSuggest();
        Input.Text = text;
        Input.CaretIndex = caret;
        Input.Focus();
    }

    private void HideSuggest()
    {
        Suggest.IsOpen = false;
        _token = null;
    }

    private void OnSuggestClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SuggestVm vm) AcceptSuggest(vm.Name);
        e.Handled = true;
    }

    /// <summary>書き違いらしい名前を、既存の名前に置き換える。</summary>
    private void OnFix(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NameFixVm { NewName: not null } fix) return;
        var lines = Input.Text.Split('\n');
        if (fix.LineIndex >= lines.Length) return;
        lines[fix.LineIndex] = NameSuggest.ReplaceName(lines[fix.LineIndex], fix.Kind, fix.NewName!);
        Input.Text = string.Join('\n', lines);
        Input.CaretIndex = Input.Text.Length;
        Input.Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 日本語入力の変換中の Esc / Enter / ↑↓ は変換に使うので、ここでは受けない（e.Key が ImeProcessed になる）
        if (Suggest.IsOpen)
        {
            switch (e.Key)
            {
                case Key.Down: MoveSuggest(1); e.Handled = true; return;
                case Key.Up: MoveSuggest(-1); e.Handled = true; return;
                case Key.Tab: AcceptSuggest(_suggestions[_suggestIndex].Name); e.Handled = true; return;
                case Key.Escape:
                    _suggestDismissed = true;
                    HideSuggest();
                    e.Handled = true;
                    return;
            }
        }
        var key = KeyRead.Of(e);
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (ctrl || _mode == CaptureMode.Edit))
        {
            Commit();
            e.Handled = true;
        }
        else if (ctrl && KeyRead.Digit(key) is var d && d >= 1 && d <= PlanSlots.All.Count && _mode != CaptureMode.Edit)
        {
            SetSlot(MainWindow.Slots[KeyRead.Digit(key) - 1]);
            e.Handled = true;
        }
    }

    private void OnSlot(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SlotOptionVm o) SetSlot(o.Slot);
        Input.Focus();
    }

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
