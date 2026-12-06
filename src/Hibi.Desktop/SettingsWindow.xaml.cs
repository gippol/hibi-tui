using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>
/// 設定（config.json）を画面で変える窓。値を確かめてから <c>save</c> に渡し、保存できたら閉じる。
/// おかしな値は窓の下に理由を出して、入れたままにする。
/// TUI 版の自動で保留（staleTaskDays）は GUI 版で使わないので出さない（値はそのまま残す）。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly AppConfig _current;
    private readonly Func<AppConfig, Window, bool> _save;

    internal SettingsWindow(AppConfig current, string configPath, Func<AppConfig, Window, bool> save)
    {
        _current = current;
        _save = save;
        InitializeComponent();
        PathText.Text = configPath;
        Capacity.Text = Number(current.DailyCapacityHours);
        Boundary.Text = current.DayBoundary;
        Forgotten.Text = Number(current.ForgottenTimerWarningHours);
        Away.Text = current.AwayWarningMinutes.ToString(CultureInfo.InvariantCulture);
        Archive.Text = current.ArchiveAfterDays.ToString(CultureInfo.InvariantCulture);
        Reports.Text = current.ReportDirectory;
        Data.Text = current.DataDirectory;
        // 数と時刻の欄は日本語入力を切っておく（フォルダの欄は日本語の名前もあるので今のまま）
        foreach (var box in new[] { Capacity, Boundary, Forgotten, Away, Archive })
            InputMethod.SetPreferredImeState(box, InputMethodState.Off);

        SourceInitialized += (_, _) => NativeMethods.UsePaperTitleBar(this);
        Loaded += (_, _) =>
        {
            Capacity.Focus();
            Capacity.SelectAll();
        };
    }

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>全角の数字・記号も読めるように半角にして、前後の空白を落とす。</summary>
    private static string Plain(string text) => text.Normalize(NormalizationForm.FormKC).Trim();

    private void Commit()
    {
        if (Read() is not { } edited) return;
        if (_save(edited, this)) DialogResult = true;
    }

    /// <summary>欄を読んで確かめる。おかしければ理由を出して null。</summary>
    private AppConfig? Read()
    {
        string? error = null;
        // 「4:00」も「04:00」として受け付ける
        var boundaryOk = TimeOnly.TryParseExact(Plain(Boundary.Text), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b);
        // 数の範囲は AppConfig.Validate でも確かめるが、そちらの文言は config.json の項目名なので、画面の名前で先に知らせる
        if (!double.TryParse(Plain(Capacity.Text), NumberStyles.Float, CultureInfo.InvariantCulture, out var capacity) || !(capacity is > 0 and <= 24))
            error = "使える時間は 0 より大きく 24 以下の時間を数で入れてください（例: 6、4.5）。";
        else if (!boundaryOk)
            error = "日の切り替わりは HH:mm の形で入れてください（例: 04:00）。";
        else if (!double.TryParse(Plain(Forgotten.Text), NumberStyles.Float, CultureInfo.InvariantCulture, out var forgotten) || !AppConfig.IsValidWarningHours(forgotten))
            error = "止め忘れの確認は 0 より大きい時間を数で入れてください（例: 8、1.5）。";
        else if (!int.TryParse(Plain(Away.Text), NumberStyles.Integer, CultureInfo.InvariantCulture, out var away) || away < 0)
            error = "離席の確認は 0 以上の分数を整数で入れてください（0 なら使わない）。";
        else if (!int.TryParse(Plain(Archive.Text), NumberStyles.Integer, CultureInfo.InvariantCulture, out var archive) || archive < 1)
            error = "アーカイブは 1 以上の日数を整数で入れてください。";
        else
        {
            var boundary = b.ToString("HH:mm", CultureInfo.InvariantCulture);

            var edited = _current.Clone();
            edited.DailyCapacityHours = capacity;
            edited.DayBoundary = boundary;
            edited.ForgottenTimerWarningHours = forgotten;
            edited.AwayWarningMinutes = away;
            edited.ArchiveAfterDays = archive;
            edited.ReportDirectory = Reports.Text.Trim();
            edited.DataDirectory = Data.Text.Trim();
            try
            {
                edited.Validate();
                Error.Visibility = Visibility.Collapsed;
                return edited;
            }
            catch (ConfigException ex)
            {
                error = ex.Message;
            }
        }
        Error.Text = error;
        Error.Visibility = Visibility.Visible;
        return null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 日本語入力の変換中の Esc / Enter は変換に使うので、ここでは受けない（e.Key が ImeProcessed になる）
        if (e.Key == Key.Escape)
            DialogResult = false;
        else if (e.Key == Key.Enter)
            Commit();
        else
            return;
        e.Handled = true;
    }

    private void OnOk(object sender, RoutedEventArgs e) => Commit();

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
