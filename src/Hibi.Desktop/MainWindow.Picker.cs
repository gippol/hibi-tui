using System.Windows;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: 付け替え（M: まとまり / P: プロジェクト）と、メモのリンクを選んで開く（O）。</summary>
public partial class MainWindow
{
    // ---------- メモのリンク（O） ----------

    /// <summary>メモのリンクを開く。1つならすぐ確認へ、いくつもあれば選ばせる。</summary>
    internal void OpenLinks(TaskItem task)
    {
        var links = MemoLinks.Extract(task.Memo);
        if (links.Count == 0)
        {
            ShowStatus("メモに開けるリンク（URL・ファイル・フォルダ）はありません");
            return;
        }
        if (links.Count == 1)
        {
            RunModal(() => LinkOpener.Open(DialogOwner(), links[0]));
            return;
        }
        if (!IsVisible)
        {
            // 選ぶ窓は見渡す画面にしかないので、小窓ではメモのリンクをクリックしてもらう
            ShowStatus($"リンクが {links.Count} 個あります。メモの中のリンクをクリックしてください");
            return;
        }
        OpenPicker(PickKind.Link, task);
    }

    // ---------- 付け替え（M: まとまり / P: プロジェクト） ----------

    private enum PickKind
    {
        Goal,
        Project,
        /// <summary>メモのリンクを選んで開く。</summary>
        Link,
    }

    private PickKind _pickKind;
    private TaskItem? _pickTask;
    private List<PickerItemVm> _pickItems = [];
    private int _pickIndex;

    private void OpenPicker(PickKind kind, TaskItem task)
    {
        if (task.IsCompleted) return;
        _pickKind = kind;
        _pickTask = task;
        PickerTitle.Text = kind switch
        {
            PickKind.Goal => "まとまりを付け替える",
            PickKind.Project => "プロジェクトを付け替える",
            _ => "メモのリンクを開く",
        };
        PickerTask.Text = task.Title;
        PickerHint.Text = kind switch
        {
            PickKind.Goal => "打って絞り込み。ない名前なら新しく作る",
            PickKind.Project => "打って絞り込み。「プロジェクト/作業分類」とも書ける。ない名前なら新しく作る",
            _ => "打って絞り込み。開く前に行き先を確かめます",
        };
        PickerInput.Text = "";
        Picker.Visibility = Visibility.Visible;
        UpdatePicker();
        PickerInput.Focus();
    }

    private void ClosePicker()
    {
        Picker.Visibility = Visibility.Collapsed;
        _pickTask = null;
        Keyboard.Focus(this);
    }

    private void UpdatePicker()
    {
        if (_pickTask is not { } task) return;
        var typed = PickerInput.Text.Trim();
        if (_pickKind == PickKind.Link)
        {
            ShowPickItems(MemoLinks.Extract(task.Memo)
                .Where(l => l.Text.Contains(typed, StringComparison.OrdinalIgnoreCase))
                .Select(l => new PickerItemVm
                {
                    Value = l.Target,
                    Label = l.Text,
                    Detail = l.Kind == MemoLinks.Kind.Url ? MemoLinks.HostOf(l.Target) : "ファイル・フォルダ",
                })
                .ToList());
            return;
        }
        var goal = _pickKind == PickKind.Goal;
        var names = goal ? _service.GoalNamesForSuggest() : _service.ProjectLabelsForSuggest();
        var current = goal ? _service.FindGoal(task.GoalId)?.Name : task.ProjectLabel;

        var items = NameSuggest.Filter(names, typed, 10).Select(n => PickItem(n, n == current)).ToList();
        if (typed.Length > 0 && !names.Contains(typed, StringComparer.Ordinal))
        {
            var similar = NameSuggest.Similar(names, typed);
            items.Add(new PickerItemVm
            {
                Value = typed,
                Label = "新しく作る: " + typed,
                Detail = similar is null ? "" : $"「{similar}」に似ています",
                IsWarn = similar is not null,
            });
        }
        if (typed.Length == 0 && current is not null)
            items.Add(new PickerItemVm { Value = null, Label = goal ? "まとまりから外す" : "プロジェクトを外す" });
        ShowPickItems(items);
    }

    private void ShowPickItems(List<PickerItemVm> items)
    {
        _pickItems = items;
        _pickIndex = 0;
        if (items.Count > 0) items[0].IsSelected = true;
        PickerList.ItemsSource = items;
        PickerEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private PickerItemVm PickItem(string name, bool isCurrent)
    {
        if (_pickKind == PickKind.Goal && _service.Data.Goals.Find(g => g.Name == name) is { } g)
        {
            return new PickerItemVm
            {
                Value = name,
                Label = name,
                Color = GoalPalette.Brush(GoalPalette.Of(_service, g.Id)),
                Detail = (isCurrent ? "今のまとまり・" : "") + Labels.GoalRemaining(_service, g.Id),
            };
        }
        var count = _service.Data.Tasks.Count(t => t.ProjectLabel == name && !t.IsCompleted);
        return new PickerItemVm
        {
            Value = name,
            Label = name,
            Detail = (isCurrent ? "今のプロジェクト・" : "") + $"未完了 {count}件",
        };
    }

    private void ApplyPick(PickerItemVm item)
    {
        if (_pickTask is not { } task) return;
        var kind = _pickKind;
        ClosePicker();
        _selectedId = task.Id;
        if (kind == PickKind.Link)
        {
            if (MemoLinks.Extract(task.Memo).FirstOrDefault(l => l.Target == item.Value) is { } link) RunModal(() => LinkOpener.Open(this, link));
            return;
        }
        Try(() =>
        {
            if (kind == PickKind.Goal) _service.SetGoal(task.Id, item.Value);
            else _service.SetProject(task.Id, item.Value);
        });
    }

    /// <summary>付け替えの窓が開いているときのキー。文字は入力欄に任せる（日本語入力の変換中のキーも）。</summary>
    private void OnPickerKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                ClosePicker();
                break;
            case Key.Down when _pickItems.Count > 0:
                MovePick(1);
                break;
            case Key.Up when _pickItems.Count > 0:
                MovePick(-1);
                break;
            case Key.Enter or Key.Tab when _pickItems.Count > 0:
                ApplyPick(_pickItems[_pickIndex]);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void MovePick(int delta)
    {
        _pickItems[_pickIndex].IsSelected = false;
        _pickIndex = (_pickIndex + delta + _pickItems.Count) % _pickItems.Count;
        _pickItems[_pickIndex].IsSelected = true;
    }

    private void OnPickerTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => UpdatePicker();

    private void OnPickerItemClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PickerItemVm item) ApplyPick(item);
        e.Handled = true;
    }

    private void OnPickerBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Picker) ClosePicker();
    }

    private void OnChipClick(object sender, MouseButtonEventArgs e)
    {
        if (TaskOf(sender) is { IsCompleted: false } t)
        {
            Select(t.Id);
            OpenPicker(PickKind.Goal, t);
            e.Handled = true;
        }
    }

    private void OnProjectClick(object sender, MouseButtonEventArgs e)
    {
        if (TaskOf(sender) is { IsCompleted: false } t)
        {
            Select(t.Id);
            OpenPicker(PickKind.Project, t);
            e.Handled = true;
        }
    }
}
