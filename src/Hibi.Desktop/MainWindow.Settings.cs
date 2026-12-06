using System.IO;
using System.Windows;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: 設定（C）。</summary>
public partial class MainWindow
{
    private void EditSettings()
    {
        var shown = _config.Clone();
        shown.DataDirectory = _savedDataDirectory;
        ShowModal(new SettingsWindow(shown, _configPath, (edited, owner) => ApplySettings(shown, edited, owner)) { Owner = DialogOwner() });
    }

    /// <summary>確かめた設定を保存して、すぐ効くものは効かせる。保存しなかったら false（窓を閉じない）。</summary>
    private bool ApplySettings(AppConfig shown, AppConfig edited, Window owner)
    {
        var dataChanged = !SamePath(edited.DataDirectoryPath, shown.DataDirectoryPath);
        if (dataChanged && !ConfirmDataDirectory(edited.DataDirectoryPath, owner)) return false;
        try
        {
            edited.Save(_configPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, $"設定を保存できませんでした: {ex.Message}", "設定", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        // データのフォルダは次の起動から。ほかはすぐに効く
        _savedDataDirectory = edited.DataDirectory;
        _config.ReportDirectory = edited.ReportDirectory;
        _config.DayBoundary = edited.DayBoundary;
        _config.ForgottenTimerWarningHours = edited.ForgottenTimerWarningHours;
        _config.AwayWarningMinutes = edited.AwayWarningMinutes;
        _config.ArchiveAfterDays = edited.ArchiveAfterDays;
        _config.DailyCapacityHours = edited.DailyCapacityHours;
        if (edited.DayBoundaryTime != _service.Calendar.Boundary)
        {
            _service.Calendar = new BusinessDayCalendar(edited.DayBoundaryTime);
            _day = _service.Today;
            _service.RunRepeats(); // 切り替わりを変えて業務日が進んだら、その日の回を出す
        }
        Refresh();
        ShowStatus(dataChanged ? "設定を保存しました（データのフォルダは次の起動から）" : "設定を保存しました");
        return true;
    }

    private bool ConfirmDataDirectory(string newDirectory, Window owner)
    {
        var next = new TaskStore(newDirectory);
        var what = File.Exists(next.DataPath)
            ? "そのフォルダの tasks.json を使います。"
            : "そのフォルダにはまだデータがないので、空の状態から始まります。\n" +
              $"今のデータを使い続けるなら、終了してから\n  {_store.DataPath}\nをそのフォルダにコピーしてください。";
        return MessageBox.Show(owner, $"次の起動から\n  {newDirectory}\nを使います。今のデータは移しません。\n{what}", "データのフォルダを変える",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}
