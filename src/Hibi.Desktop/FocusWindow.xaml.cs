using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>作業中に画面の隅に出しておく小窓（常に手前）。今のタスクと今日の残りだけを出す。</summary>
public partial class FocusWindow : Window
{
    private readonly MainWindow _main;
    private readonly DispatcherTimer _statusTimer;
    private bool _placed;

    internal FocusWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusTimer.Tick += (_, _) =>
        {
            Status.Visibility = Visibility.Collapsed;
            _statusTimer.Stop();
        };
        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) => PlaceTopRight();
        Activated += (_, _) => Keyboard.Focus(this);
    }

    private TaskService Service => _main.Service;

    /// <summary>はじめて出すときは画面の右上に置く。</summary>
    private void PlaceTopRight()
    {
        if (_placed) return;
        _placed = true;
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 24;
        Top = area.Top + 24;
    }

    internal void Refresh()
    {
        var task = Service.FocusTask();
        Current.Visibility = task is null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = task is null ? Visibility.Visible : Visibility.Collapsed;
        if (task is not null)
        {
            TaskTitle.Text = task.Title;
            MemoText.SetMemo(MemoView, task.Memo);
            MemoBox.Visibility = string.IsNullOrWhiteSpace(task.Memo) ? Visibility.Collapsed : Visibility.Visible;
            if (Service.FindGoal(task.GoalId) is { } goal)
            {
                var c = GoalPalette.Of(Service, goal.Id);
                Chip.Visibility = Visibility.Visible;
                Chip.Background = GoalPalette.Tint(c);
                Chip.BorderBrush = GoalPalette.Brush(c);
                ChipText.Foreground = GoalPalette.Brush(c);
                ChipText.Text = goal.Name;
            }
            else
            {
                Chip.Visibility = Visibility.Collapsed;
            }
        }

        var today = Service.OpenIn(PlanSlot.Today);
        var next = today.Where(t => t != task).Take(3).Select(t => TaskRowVm.Create(Service, t)).ToList();
        Next.ItemsSource = next;
        NoNext.Visibility = next.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Remain.Text = $"残り {Estimate.Format(TaskService.EstimateTotal(today))}（{today.Count}件）";
        Tick();
    }

    /// <summary>時間の表示だけを出し直す。</summary>
    internal void Tick()
    {
        if (Service.FocusTask() is not { } task) return;
        var running = task.IsRunning;
        var spent = Service.TotalDuration(task);
        var estimate = task.EstimateMinutes is { } m ? TimeSpan.FromMinutes(m) : (TimeSpan?)null;
        var over = estimate is { } e && spent > e;

        Dot.Fill = running ? (Brush)FindResource("Accent") : (Brush)FindResource("Faint");
        State.Text = running ? "計測中" : "次にやること";
        ToggleText.Text = running ? "止める" : "開始";
        Timer.Text = DurationFormat.Clock(spent);
        Est.Text = estimate is { } est ? "/ " + Estimate.Format((int)est.TotalMinutes) : "/ 見積もりなし";
        Meter.Value = estimate is { } total && total > TimeSpan.Zero ? Math.Min(1.0, spent / total) : 0;
        Meter.Foreground = (Brush)FindResource(over ? "Warn" : "Accent");
        Over.Visibility = over ? Visibility.Visible : Visibility.Collapsed;
        Title = running ? $"{DurationFormat.Clock(spent)} {task.Title}" : "hibi フォーカス";
    }

    internal void ShowStatus(string message)
    {
        if (!IsVisible) return;
        Status.Text = message;
        Status.Visibility = Visibility.Visible;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private void Toggle()
    {
        if (Service.FocusTask() is { } t) _main.ToggleTimer(t);
    }

    private void CompleteNext() => _main.Try(() => Service.CompleteAndNext());

    private void Split()
    {
        if (Service.FocusTask() is { } t) _main.OpenCapture(CaptureMode.Split, t);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
        var key = KeyRead.Of(e);
        var task = Service.FocusTask();
        var handled = true;
        if (KeyRead.IsPlus(key) || KeyRead.IsMinus(key))
        {
            if (task is not null) _main.Try(() => Service.BumpEstimate(task.Id, KeyRead.IsPlus(key) ? 1 : -1));
        }
        else if (KeyRead.Digit(key) == 0)
        {
            Service.Stop();
        }
        else
        {
            switch (key)
            {
                case Key.Space when task is not null && (Keyboard.Modifiers & ModifierKeys.Shift) != 0: _main.StartOrStopAt(task); break;
                case Key.Space: Toggle(); break;
                case Key.T when task is not null: _main.EditWorkLogs(task); break;
                case Key.D: CompleteNext(); break;
                case Key.S: Split(); break;
                case Key.A: _main.OpenCapture(CaptureMode.Add); break;
                case Key.E when task is not null: _main.OpenCapture(CaptureMode.Edit, task); break;
                case Key.O when task is not null: _main.OpenLinks(task); break;
                case Key.F or Key.Escape: _main.ShowMain(); break;
                default: handled = false; break;
            }
        }
        e.Handled = handled;
    }

    private void OnToggle(object sender, RoutedEventArgs e) => Toggle();

    private void OnCompleteNext(object sender, RoutedEventArgs e) => CompleteNext();

    private void OnSplit(object sender, RoutedEventArgs e) => Split();

    private void OnShowMain(object sender, RoutedEventArgs e) => _main.ShowMain();

    private void OnStartNext(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TaskRowVm vm) _main.ToggleTimer(vm.Task);
    }
}
