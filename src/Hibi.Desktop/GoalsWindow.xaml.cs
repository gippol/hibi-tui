using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>まとまりの整理（Shift+G・カード右クリック）: 名前変更・複数まとめて統合・削除。</summary>
public partial class GoalsWindow : Window
{
    private readonly TaskService _service;
    private readonly HashSet<Guid> _checkedIds = [];
    private List<GoalManageRowVm> _rows = [];
    private string? _similarSuggestion;
    private bool _suppressTargetChanged;

    public GoalsWindow(
        TaskService service,
        Guid? initialRenameId = null,
        Guid? initialMergeId = null)
    {
        InitializeComponent();
        _service = service;

        if (initialMergeId is { } mergeId && _service.FindGoal(mergeId) is not null)
            _checkedIds.Add(mergeId);

        Reload(beginRenameId: initialRenameId);

        Loaded += (_, _) =>
        {
            if (initialMergeId is not null && _rows.Count > 0)
                MergeTarget.Focus();
        };
    }

    /// <summary>テストや呼び出し元から現在の行一覧を見るための補助。</summary>
    internal IReadOnlyList<GoalManageRowVm> CurrentRows => _rows;

    private void Reload(Guid? beginRenameId = null)
    {
        var activeIds = _service.ActiveGoals().Select(g => g.Id).ToHashSet();
        var ordered = _service.OrderedGoals();
        _checkedIds.IntersectWith(ordered.Select(g => g.Id));

        _rows = ordered.Select(g =>
        {
            var (open, done, repeats) = _service.GoalSummary(g.Id);
            var active = activeIds.Contains(g.Id);
            return new GoalManageRowVm
            {
                Id = g.Id,
                Name = g.Name,
                Color = GoalPalette.Brush(GoalPalette.Of(_service, g.Id)),
                Detail = FormatDetail(open, done, repeats, active),
                IsActive = active,
                OpenCount = open,
                DoneCount = done,
                RepeatCount = repeats,
                IsChecked = _checkedIds.Contains(g.Id),
                EditName = g.Name,
            };
        }).ToList();

        Rows.ItemsSource = _rows;
        CountText.Text = $"全 {_rows.Count} 件";
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MergePanel.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (beginRenameId is { } renameId && _rows.Find(r => r.Id == renameId) is { } target)
            BeginRename(target);

        UpdateMergePanel();
    }

    private static string FormatDetail(int open, int done, int repeats, bool active)
    {
        if (open == 0 && done == 0 && repeats == 0) return "使われていません";
        var parts = new List<string>(3);
        if (open > 0) parts.Add($"未完了 {open}");
        if (done > 0) parts.Add($"完了 {done}");
        if (repeats > 0) parts.Add($"繰り返し {repeats}");
        var text = string.Join("・", parts);
        return active ? text : text + "（過去）";
    }

    private void UpdateMergePanel()
    {
        var selected = _rows.Where(r => r.IsChecked).ToList();
        SelectedSummary.Text = selected.Count == 0 ? "選択なし" : $"{selected.Count} 件を選択中";

        var typed = MergeTarget.Text.Trim();
        MergePlaceholder.Visibility = MergeTarget.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 選択したまとまりを先頭にし、文字が入っていればそれで絞り込んで最大 12 件並べる
        var orderedRows = _rows.OrderByDescending(r => r.IsChecked).ToList();
        var rowByName = new Dictionary<string, GoalManageRowVm>(StringComparer.Ordinal);
        foreach (var r in orderedRows) rowByName.TryAdd(r.Name, r);
        var pickNames = typed.Length == 0
            ? rowByName.Keys.Take(12).ToList()
            : NameSuggest.Filter(rowByName.Keys, typed, 12);
        var picks = pickNames
            .Select(n => rowByName[n])
            .Select(r => new GoalQuickPickVm
            {
                Name = r.Name,
                Color = r.Color,
                IsSelectedSource = r.IsChecked,
            })
            .ToList();
        QuickPicks.ItemsSource = picks;
        QuickPicks.Visibility = picks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var allNames = _rows.Select(r => r.Name).ToList();
        var existing = _rows.Find(r => r.Name == typed);

        _similarSuggestion = typed.Length > 0 && existing is null
            ? NameSuggest.Similar(allNames, typed)
            : null;
        if (_similarSuggestion is { } sim)
        {
            SimilarText.Text = $"「{sim}」に似ています";
            SimilarRow.Visibility = Visibility.Visible;
        }
        else
        {
            SimilarRow.Visibility = Visibility.Collapsed;
        }

        if (selected.Count == 0)
        {
            MergeBtn.IsEnabled = false;
            MergePreview.Text = "統合したいまとまりにチェックを入れてください";
            return;
        }
        if (typed.Length == 0)
        {
            MergeBtn.IsEnabled = false;
            MergePreview.Text = "統合先の名前を上の候補から選ぶか、新しい名前を入力してください";
            return;
        }
        if (selected.Count == 1 && existing is not null && selected[0].Id == existing.Id)
        {
            MergeBtn.IsEnabled = false;
            MergePreview.Text = "同じまとまりです。別の名前を入れるか、2件以上選んでください";
            return;
        }

        MergeBtn.IsEnabled = true;
        MergePreview.Text = BuildMergeSummary(selected, typed, existing);
    }

    private static string BuildMergeSummary(List<GoalManageRowVm> selected, string targetName, GoalManageRowVm? existing)
    {
        var moving = selected.Where(r => existing is null || r.Id != existing.Id).ToList();
        var tasks = moving.Sum(r => r.OpenCount + r.DoneCount);
        var repeats = moving.Sum(r => r.RepeatCount);
        var names = moving.Count <= 3
            ? string.Join("", moving.Select(r => $"「{r.Name}」"))
            : $"「{moving[0].Name}」「{moving[1].Name}」ほか {moving.Count - 2} 件";
        var dest = existing is not null ? $"既存の「{targetName}」" : $"新しいまとまり「{targetName}」";
        var countParts = new List<string>(2);
        if (tasks > 0) countParts.Add($"タスク {tasks}件");
        if (repeats > 0) countParts.Add($"繰り返し {repeats}件");
        var moveText = countParts.Count == 0 ? "移るタスクはありません" : string.Join("・", countParts) + "を移動";
        return $"{names}を{dest}にまとめます（{moveText}）";
    }

    // ---------- 選択・名前変更・削除 ----------

    private static GoalManageRowVm? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as GoalManageRowVm;

    private void ToggleCheck(GoalManageRowVm row)
    {
        row.IsChecked = !row.IsChecked;
        if (row.IsChecked) _checkedIds.Add(row.Id);
        else _checkedIds.Remove(row.Id);
        ClearMessages();
        UpdateMergePanel();
    }

    private void BeginRename(GoalManageRowVm row)
    {
        CancelAllRenames();
        row.EditName = row.Name;
        row.IsEditing = true;
        ClearMessages();
    }

    private void CancelAllRenames()
    {
        foreach (var r in _rows)
        {
            if (r.IsEditing)
            {
                r.EditName = r.Name;
                r.IsEditing = false;
            }
        }
    }

    private void CommitRename(GoalManageRowVm row)
    {
        var next = row.EditName.Trim();
        if (next == row.Name)
        {
            row.IsEditing = false;
            ClearMessages();
            return;
        }
        try
        {
            var old = row.Name;
            _service.RenameGoal(row.Id, next);
            if (MergeTarget.Text.Trim() == old)
                SetMergeTargetQuiet(next);
            Reload();
            ShowNotice($"「{old}」を「{next}」に変えました");
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
        {
            ShowError(ex.Message);
        }
    }

    private void OnToggleCheck(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ToggleCheck(row);
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        if (e.ClickCount == 2)
        {
            // 1回目のクリックで切り替えたチェックを元に戻してから名前変更に入る
            ToggleCheck(row);
            BeginRename(row);
        }
        else
        {
            ToggleCheck(row);
        }
        e.Handled = true;
    }

    private void OnBeginRename(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) BeginRename(row);
    }

    private void OnCommitRename(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) CommitRename(row);
    }

    private void OnCancelRename(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        row.EditName = row.Name;
        row.IsEditing = false;
        ClearMessages();
    }

    private void OnEditKeyDown(object sender, KeyEventArgs e)
    {
        // Escape は Window の PreviewKeyDown で先に拾って編集キャンセルする
        if (e.Key == Key.Enter && RowOf(sender) is { } row)
        {
            CommitRename(row);
            e.Handled = true;
        }
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        var tasks = row.OpenCount + row.DoneCount;
        var repeats = row.RepeatCount;
        if (tasks > 0 || repeats > 0)
        {
            var detail = new List<string>(2);
            if (tasks > 0) detail.Add($"タスク {tasks}件");
            if (repeats > 0) detail.Add($"繰り返し {repeats}件");
            var msg = $"まとまり「{row.Name}」を削除しますか？\n{string.Join("・", detail)}は「まとまりなし」になります（タスク自体は消えません）。";
            if (MessageBox.Show(this, msg, "まとまりの削除", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
        }
        try
        {
            var name = row.Name;
            _service.DeleteGoal(row.Id);
            _checkedIds.Remove(row.Id);
            Reload();
            ShowNotice($"まとまり「{name}」を削除しました");
        }
        catch (KeyNotFoundException ex)
        {
            ShowError(ex.Message);
            Reload();
        }
    }

    // ---------- 統合 ----------

    private void OnMergeTargetChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTargetChanged) return;
        ClearMessages();
        UpdateMergePanel();
    }

    private void SetMergeTargetQuiet(string text)
    {
        _suppressTargetChanged = true;
        try
        {
            MergeTarget.Text = text;
        }
        finally
        {
            _suppressTargetChanged = false;
        }
    }

    private void OnMergeTargetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && KeyRead.Ctrl && MergeBtn.IsEnabled)
        {
            ExecuteMerge(confirm: true);
            e.Handled = true;
        }
    }

    private void OnQuickPick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GoalQuickPickVm pick) return;
        MergeTarget.Text = pick.Name;
        MergeTarget.CaretIndex = MergeTarget.Text.Length;
        MergeTarget.Focus();
    }

    private void OnAcceptSimilar(object sender, RoutedEventArgs e)
    {
        if (_similarSuggestion is not { } sim) return;
        MergeTarget.Text = sim;
        MergeTarget.CaretIndex = MergeTarget.Text.Length;
        MergeTarget.Focus();
    }

    private void OnMerge(object sender, RoutedEventArgs e) => ExecuteMerge(confirm: true);

    internal bool ExecuteMerge(bool confirm)
    {
        var selected = _rows.Where(r => r.IsChecked).ToList();
        var targetName = MergeTarget.Text.Trim();
        var existing = _rows.Find(r => r.Name == targetName);
        if (selected.Count == 0 || targetName.Length == 0) return false;
        if (selected.Count == 1 && existing is not null && selected[0].Id == existing.Id) return false;

        var summary = BuildMergeSummary(selected, targetName, existing);
        if (confirm)
        {
            var msg = $"{summary}\n統合元のまとまりは削除されます。よろしいですか？";
            if (MessageBox.Show(this, msg, "まとまりの統合", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return false;
        }

        try
        {
            var sourceIds = selected.Select(r => r.Id).ToList();
            var merged = _service.MergeGoals(sourceIds, targetName);
            _checkedIds.Clear();
            SetMergeTargetQuiet("");
            Reload();
            ShowNotice($"「{merged.Name}」に統合しました");
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException)
        {
            ShowError(ex.Message);
            Reload();
            return false;
        }
    }

    // ---------- 共通 ----------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_rows.Any(r => r.IsEditing))
        {
            CancelAllRenames();
            ClearMessages();
            e.Handled = true;
            return;
        }
        Close();
        e.Handled = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void ShowError(string message)
    {
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
        Notice.Visibility = Visibility.Collapsed;
    }

    private void ShowNotice(string message)
    {
        Notice.Text = message;
        Notice.Visibility = Visibility.Visible;
        Error.Visibility = Visibility.Collapsed;
    }

    private void ClearMessages()
    {
        Error.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Collapsed;
    }
}
