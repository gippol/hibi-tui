using System.Text.RegularExpressions;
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
    private bool _applyingSuggest;

    // 書き直すときの期限・優先度・メモ
    private static readonly TaskPriority[] Priorities = [TaskPriority.High, TaskPriority.Normal, TaskPriority.Low];
    private TaskPriority _priority;
    private DateOnly? _due;
    private bool _dueOk = true;
    private string _initialLine = "";
    private string _initialDue = "";
    private bool _committed;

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
                Sub.Text = "タイトルと繰り返し（*）は置き換え、ほかは記法で書いたものだけ変わります";
                Hint.Text = "1行で書いてください。期限・優先度・メモは下の欄で";
                Input.Text = _initialLine = CaptureLine.Format(target!, service.FindGoal(target!.GoalId)?.Name, service.RepeatOf(target!)?.Pattern);
                Input.AcceptsReturn = false;
                Input.MinHeight = 0; // 1行なので、下の欄に場所を譲る
                SlotRow.Visibility = Visibility.Collapsed;
                Details.Visibility = Visibility.Visible;
                _priority = target.Priority;
                UpdatePriorityButtons();
                DueInput.Text = _initialDue = target.Due is { } due ? DueText.ToInput(due, service.Today) : "";
                UpdateDue();
                MemoInput.Text = NormalizeNewlines(target.Memo ?? "");
                InputMethod.SetPreferredImeState(MemoInput, InputMethodState.On);
                InputMethod.SetPreferredImeState(DueInput, InputMethodState.Off); // 12/8 のように数字で書くことが多い
                Closing += OnClosingEdit;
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
                    : new NameFixVm(x.Index, NameKind.Slot, label, $"「@{word}」は入れる先「{label}」のことですか？", word));
            }
            foreach (var word in CaptureLine.UnknownRepeatWords(rawLines[x.Index]))
                fixes.Add(new NameFixVm(x.Index, NameKind.Slot, null, $"「{word}」は繰り返しとして読めません（*毎日 *平日 *月水金 *毎月15日）"));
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
                RepeatText = l.Repeat is { } rp ? "↻ " + rp.Label : "",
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

        Ok.IsEnabled = lines.Count > 0 && lines.All(l => l.IsValid) && (_mode != CaptureMode.Edit || (lines.Count == 1 && _dueOk));
        Ok.Content = _mode switch
        {
            CaptureMode.Split => lines.Count > 0 ? $"{lines.Count} 件に分ける" : "分ける",
            CaptureMode.Edit => "保存",
            _ => lines.Count > 0 ? $"{lines.Count} 件を追加" : "追加",
        };
        if (_mode == CaptureMode.Edit && lines.Count > 1)
        {
            Error.Text = "書き直すときは 1 行で書いてください。";
            Error.Visibility = Visibility.Visible;
        }
        else
        {
            Error.Visibility = Visibility.Collapsed;
        }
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
            _committed = true;
            Committed?.Invoke(result);
            Close();
        }
        catch (KeyNotFoundException)
        {
            Error.Text = "対象のタスクが見つかりません（すでに削除されています）。";
            Error.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Error.Text = ex.Message;
            Error.Visibility = Visibility.Visible;
        }
    }

    private TaskItem[] Edit(CaptureLine.Result line)
    {
        if (_target!.IsCompleted) throw new InvalidOperationException("完了したタスクは書き直せません。");
        _service.Update(_target.Id, line, new TaskDetails(Memo(), _due, _priority));
        return [_target];
    }

    // ---------- 期限・優先度・メモ（書き直すとき） ----------

    /// <summary>改行コードを \n にそろえる。</summary>
    private static string NormalizeNewlines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>メモの欄の中身（改行は \n にそろえる）。</summary>
    private string Memo() => NormalizeNewlines(MemoInput.Text);

    private void OnDueChanged(object sender, TextChangedEventArgs e) => UpdateDue();

    /// <summary>期限の欄を読んで、読み取った日（または読めない理由）を横に出す。</summary>
    private void UpdateDue()
    {
        var today = _service.Today;
        _dueOk = DueText.TryParse(DueInput.Text, today, out _due);
        DueInfo.Foreground = (System.Windows.Media.Brush)FindResource(_dueOk ? "Muted" : "Warn");
        DueInfo.Text = !_dueOk ? "読めません"
            : _due is not { } d ? "期限なし"
            : $"{d.Month}月{d.Day}日（{"日月火水木金土"[(int)d.DayOfWeek]}）・" + (d.DayNumber - today.DayNumber) switch
            {
                0 => "今日",
                1 => "明日",
                > 1 and var n => $"あと {n} 日",
                var n => $"{-n} 日過ぎています",
            };
        UpdatePreview();
    }

    private void SetPriority(TaskPriority priority)
    {
        _priority = priority;
        UpdatePriorityButtons();
    }

    private void UpdatePriorityButtons() =>
        PriorityOptions.ItemsSource = Priorities
            .Select((p, i) => new PriorityOptionVm(p, Labels.Priority(p), p == _priority, $"Ctrl+{i + 1}"))
            .ToList();

    private void OnPriority(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PriorityOptionVm o) SetPriority(o.Priority);
    }

    private bool IsEdited =>
        Input.Text != _initialLine || DueInput.Text != _initialDue || _priority != _target!.Priority
        || Memo() != NormalizeNewlines(_target.Memo ?? "");

    /// <summary>アプリを終えるとき。書き変えていても聞かずに閉じる。</summary>
    internal void CloseWithoutAsking()
    {
        Closing -= OnClosingEdit;
        Close();
    }

    /// <summary>確定せずに閉じるとき（Esc・キャンセル・×）、書き変えていたら捨ててよいか聞く。</summary>
    private void OnClosingEdit(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_committed || !IsEdited) return;
        var answer = MessageBox.Show(this, "書き直した内容を保存せずに閉じますか？", "書き直す",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        e.Cancel = answer != MessageBoxResult.Yes;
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
        if (_applyingSuggest) return;
        _suggestDismissed = false;
        UpdatePreview();
        UpdateSuggest();
    }

    private void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_applyingSuggest) return;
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
            return new SuggestVm
            {
                Name = name,
                Color = GoalPalette.Brush(GoalPalette.Of(_service, goal.Id)),
                Detail = Labels.GoalRemaining(_service, goal.Id),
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
        _applyingSuggest = true;
        try
        {
            Input.Text = text;
            Input.CaretIndex = caret;
        }
        finally
        {
            _applyingSuggest = false;
        }
        // 確定直後に前方一致する別候補（例: App と AppWeb）でポップアップが開き直さないようにする
        _suggestDismissed = true;
        UpdatePreview();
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
        lines[fix.LineIndex] = fix.Kind == NameKind.Slot && fix.OldWord is { } oldWord
            ? ReplaceUnknownSlot(lines[fix.LineIndex], oldWord, fix.NewName!)
            : NameSuggest.ReplaceName(lines[fix.LineIndex], fix.Kind, fix.NewName!);
        Input.Text = string.Join('\n', lines);
        Input.CaretIndex = Input.Text.Length;
        Input.Focus();
    }

    private static string ReplaceUnknownSlot(string line, string oldWord, string newLabel)
    {
        var parts = WhitespaceSplit().Split(line);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var w = parts[i];
            if (w.Length > 1 && w[0] is '@' or '＠' && string.Equals(w[1..], oldWord, StringComparison.Ordinal))
            {
                parts[i] = "@" + newLabel;
                return string.Concat(parts);
            }
        }
        return line;
    }

    [GeneratedRegex(@"(\s+)")]
    private static partial Regex WhitespaceSplit();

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
        var ctrl = KeyRead.Ctrl;
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (ctrl || (_mode == CaptureMode.Edit && !MemoInput.IsKeyboardFocusWithin)))
        {
            // 書き直すときは、メモの欄の Enter は改行
            Commit();
            e.Handled = true;
        }
        else if (ctrl && _mode == CaptureMode.Edit && KeyRead.Digit(key) is var p && p >= 1 && p <= Priorities.Length)
        {
            SetPriority(Priorities[p - 1]);
            e.Handled = true;
        }
        else if (ctrl && KeyRead.Digit(key) is var d && d >= 1 && d <= PlanSlots.All.Count && _mode != CaptureMode.Edit)
        {
            SetSlot(MainWindow.Slots[d - 1]);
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
