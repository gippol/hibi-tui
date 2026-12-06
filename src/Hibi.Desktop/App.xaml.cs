using System.IO;
using System.Windows;
using System.Windows.Threading;
using Hibi.Core;

namespace Hibi.Desktop;

public partial class App : Application
{
    private AppConfig? _config;

    /// <summary>設定ファイルの場所。環境変数 HIBI_DESKTOP_CONFIG で差し替えられる（試験用）。</summary>
    private static string ConfigPath =>
        Environment.GetEnvironmentVariable("HIBI_DESKTOP_CONFIG") is { Length: > 0 } p
            ? Path.GetFullPath(p)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "hibi-desktop", "config.json");

    /// <summary>TUI 版の hibi とはデータを分ける（同時に動かしても上書きし合わない）。</summary>
    private static AppConfig Defaults() => new()
    {
        DataDirectory = @"%APPDATA%\hibi-desktop",
        ReportDirectory = @"%USERPROFILE%\Documents\hibi-desktop\reports",
    };

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        TaskStore store;
        TaskData data;
        try
        {
            _config = AppConfig.LoadOrCreate(ConfigPath, Defaults);
            store = new TaskStore(_config.DataDirectoryPath);
            data = store.Load();
            store.Backup(DateTimeOffset.Now);
        }
        catch (ConfigException ex)
        {
            Fail($"設定ファイルのエラー: {ex.Message}\n{ConfigPath}\n\nファイルを直すか、削除すると既定値で作り直します。");
            return;
        }
        catch (DataLoadException ex)
        {
            var s = new TaskStore(_config!.DataDirectoryPath);
            Fail($"データを読み込めませんでした: {ex.Message}\n{s.DataPath}\n\n" +
                 $"バックアップ（{s.BackupDirectory}）のいちばん新しいファイルを {s.DataPath} にコピーすると戻せます。");
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ほかのアプリ（同期・ウイルス対策など）がファイルを使っている、または権限がない
            Fail($"ファイルを読み書きできませんでした: {ex.Message}\n\nほかのアプリがファイルを使っていないか確かめて、もう一度起動してください。");
            return;
        }

        var service = new TaskService(data, new BusinessDayCalendar(_config.DayBoundaryTime), TimeProvider.System);
        var main = new MainWindow(service, store, _config, ConfigPath);
        MainWindow = main;
        main.Show();
    }

    private void Fail(string message)
    {
        MessageBox.Show(message, "hibi", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    /// <summary>予期しないエラーは記録して知らせ、そのまま続ける（データは変更のたびに保存済み）。起動前なら終了する。</summary>
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        string? log = null;
        try
        {
            if (_config is not null) log = ErrorLog.Append(_config.DataDirectoryPath, DateTimeOffset.Now, e.Exception);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        var hasWindow = MainWindow is { IsLoaded: true };
        var tail = hasWindow ? "このまま使い続けられます。" : "起動を続けられないため終了します。";
        MessageBox.Show($"予期しないエラーが起きました: {e.Exception.Message}\n記録: {log ?? "（書けませんでした）"}\n{tail}",
            "hibi", MessageBoxButton.OK, hasWindow ? MessageBoxImage.Warning : MessageBoxImage.Error);
        e.Handled = true;
        if (!hasWindow) Shutdown(1);
    }
}
