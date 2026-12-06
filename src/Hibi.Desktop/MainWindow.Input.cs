using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: キーとマウス。</summary>
public partial class MainWindow
{
    // ---------- キー ----------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Picker.Visibility == Visibility.Visible)
        {
            OnPickerKey(e);
            return;
        }
        if (FilterInput.IsKeyboardFocusWithin)
        {
            OnFilterKey(e);
            return;
        }
        var key = KeyRead.Of(e);
        if (Help.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape || KeyRead.IsHelp(key)) Help.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return;
        }
        if (KeyRead.HasCommandModifier) return;
        e.Handled = HandleKey(key);
    }

    private bool HandleKey(Key key)
    {
        var task = Selected();
        var digit = KeyRead.Digit(key);
        if (digit >= 1 && digit <= Slots.Length)
        {
            if (task is not null) MoveTo(task, Slots[digit - 1]);
            return true;
        }
        if (digit == 0)
        {
            _service.Stop();
            return true;
        }
        if (KeyRead.IsPlus(key) || KeyRead.IsMinus(key))
        {
            if (task is not null) Try(() => _service.BumpEstimate(task.Id, KeyRead.IsPlus(key) ? 1 : -1));
            return true;
        }
        if (KeyRead.IsFilter(key, KeyRead.Shift))
        {
            FocusFilter();
            return true;
        }
        if (KeyRead.IsHelp(key))
        {
            Help.Visibility = Visibility.Visible;
            return true;
        }

        switch (key)
        {
            case Key.A: OpenCapture(CaptureMode.Add); break;
            case Key.F: ShowFocus(); break;
            case Key.G when KeyRead.Shift: ManageGoals(); break;
            case Key.G: CycleGoal(); break;
            case Key.R when KeyRead.Shift: PastReport(); break;
            case Key.R: Report(_service.Today); break;
            case Key.N when KeyRead.Shift: EditPastNotes(); break;
            case Key.N: EditNotes(_service.Today); break;
            case Key.W: PeriodReport(); break;
            case Key.I when KeyRead.Shift: ImportJson(); break;
            case Key.I: PickCalendarFile(); break;
            case Key.C: EditSettings(); break;
            case Key.Escape when _filterText.Length > 0: FilterInput.Text = ""; break;
            case Key.Escape when _filterGoal is not null: SetFilter(null); break;
            case Key.Up or Key.K when KeyRead.Shift && task is not null: MoveWithin(task, -1); break;
            case Key.Down or Key.J when KeyRead.Shift && task is not null: MoveWithin(task, 1); break;
            case Key.Up or Key.K: MoveSelection(0, -1); break;
            case Key.Down or Key.J: MoveSelection(0, 1); break;
            case Key.Left or Key.H: MoveSelection(-1, 0); break;
            case Key.Right or Key.L: MoveSelection(1, 0); break;
            case Key.Space when task is not null && KeyRead.Shift: StartOrStopAt(task); break;
            case Key.Space when task is not null: ToggleTimer(task); break;
            case Key.T when task is not null: EditWorkLogs(task); break;
            case Key.D when task is not null: ToggleDone(task); break;
            case Key.S when task is not null: OpenCapture(CaptureMode.Split, task); break;
            case Key.M when task is not null: OpenPicker(PickKind.Goal, task); break;
            case Key.P when task is not null: OpenPicker(PickKind.Project, task); break;
            case Key.O when task is not null: OpenLinks(task); break;
            case Key.E or Key.Enter when task is not null: OpenCapture(CaptureMode.Edit, task); break;
            case Key.X when KeyRead.Shift: ArchiveOld(); break;
            case Key.Delete or Key.X when task is not null: Delete(task); break;
            case Key.Space or Key.T or Key.D or Key.S or Key.M or Key.P or Key.O or Key.E or Key.Enter or Key.Delete or Key.X: break;
            default: return false;
        }
        return true;
    }

    // ---------- マウス ----------

    private static TaskItem? TaskOf(object sender) => (sender as FrameworkElement)?.DataContext is TaskRowVm vm ? vm.Task : null;

    private void OnRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TaskOf(sender) is { IsCompleted: false } t) Select(t.Id);
        if (e.ClickCount == 2 && TaskOf(sender) is { } edit)
        {
            // 完了したタスクは書き直せないので、作業記録を開く
            if (edit.IsCompleted) EditWorkLogs(edit);
            else OpenCapture(CaptureMode.Edit, edit);
            e.Handled = true;
        }
        FocusList();
    }

    private void OnToggleDone(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) ToggleDone(t);
    }

    private void OnToggleTimer(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        Select(t.Id);
        ToggleTimer(t);
    }

    private void OnMoveLeft(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) MoveBy(t, -1);
    }

    private void OnMoveRight(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) MoveBy(t, 1);
    }

    private void OnSplit(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is { } t) OpenCapture(CaptureMode.Split, t);
    }

    private void OnGoalClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GoalVm g)
            SetFilter(g.Id is { } id && _filterGoal != id ? id : null);
    }

    private void OnGoalContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GoalVm { IsGoal: true })
            e.Handled = true;
    }

    private static GoalVm? GoalOfMenu(object sender) =>
        ((sender as MenuItem)?.Parent as ContextMenu)?.PlacementTarget is FrameworkElement fe && fe.DataContext is GoalVm g
            ? g
            : null;

    private void OnGoalRenameMenu(object sender, RoutedEventArgs e)
    {
        if (GoalOfMenu(sender)?.Id is { } id) ManageGoals(renameGoalId: id);
    }

    private void OnGoalMergeMenu(object sender, RoutedEventArgs e)
    {
        if (GoalOfMenu(sender)?.Id is { } id) ManageGoals(mergeGoalId: id);
    }

    private void OnManageGoals(object sender, RoutedEventArgs e) => ManageGoals();

    private void OnAdd(object sender, RoutedEventArgs e) => OpenCapture(CaptureMode.Add);

    private void OnReport(object sender, RoutedEventArgs e) => Report(_service.Today);

    private void OnPeriodReport(object sender, RoutedEventArgs e) => PeriodReport();

    private void OnStop(object sender, RoutedEventArgs e) => _service.Stop();

    private void OnStopAt(object sender, RoutedEventArgs e) => AskStopAt(forgotten: false);

    private void OnShowFocus(object sender, RoutedEventArgs e) => ShowFocus();

    private void OnSettings(object sender, RoutedEventArgs e) => EditSettings();

    private void OnHelp(object sender, RoutedEventArgs e) =>
        Help.Visibility = Help.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void OnHelpBackdrop(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Help) Help.Visibility = Visibility.Collapsed;
    }
}
