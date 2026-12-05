using System.IO;
using System.Windows;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: カレンダーから取り込む（I / .ics・.zip のドロップ）。</summary>
public partial class MainWindow
{
    /// <summary>何日先までの予定を出すか（今日を含む）。</summary>
    private const int ImportDays = 7;

    private void PickCalendarFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "カレンダーのファイルを選ぶ（Google カレンダーのエクスポートなど）",
            Filter = "iCalendar（*.ics, *.zip）|*.ics;*.zip|すべてのファイル|*.*",
        };
        if (dialog.ShowDialog(DialogOwner()) == true) ImportCalendar(dialog.FileName);
    }

    private static string? CalendarFileIn(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(f => f.EndsWith(".ics", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = CalendarFileIn(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        // ドロップの中で窓を出すと、閉じるまでドラッグ元（エクスプローラー）が固まるので、ドロップを終えてから出す
        if (CalendarFileIn(e) is { } path) Dispatcher.BeginInvoke(() => ImportCalendar(path));
    }

    private void ImportCalendar(string path)
    {
        var from = _service.Calendar.StartOf(_service.Today, _service.Now.Offset);
        IReadOnlyList<CalendarEvent> events;
        try
        {
            events = ICalendar.ReadFile(path, from, from.AddDays(ImportDays), TimeZoneInfo.Local);
        }
        // ArgumentException: 範囲外の日付などで壊れたファイル
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            ShowStatus($"カレンダーを読めませんでした: {ex.Message}");
            return;
        }
        var window = new ImportWindow(_service, Path.GetFileName(path), events) { Owner = DialogOwner() };
        if (window.ShowDialog() == true) ShowStatus($"カレンダーから {window.ImportedCount}件を取り込みました");
    }
}
