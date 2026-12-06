using System.IO;
using System.Windows;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: カレンダーから取り込む（I / .ics・.zip のドロップ）と、JSON から取り込む（Shift+I / .json のドロップ）。</summary>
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
        if (RunModal(() => dialog.ShowDialog(DialogOwner())) == true) ImportCalendar(dialog.FileName);
    }

    private static string? CalendarFileIn(DragEventArgs e) => DroppedFile(e, ".ics", ".zip");

    private static string? JsonFileIn(DragEventArgs e) => DroppedFile(e, ".json");

    private static string? DroppedFile(DragEventArgs e, params string[] extensions) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.FirstOrDefault(f => extensions.Any(x => f.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
            : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = CalendarFileIn(e) is null && JsonFileIn(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        // ドロップの中で窓を出すと、閉じるまでドラッグ元（エクスプローラー）が固まるので、ドロップを終えてから出す
        if (CalendarFileIn(e) is { } path) Dispatcher.BeginInvoke(() => ImportCalendar(path));
        else if (JsonFileIn(e) is { } json) Dispatcher.BeginInvoke(() => ImportJsonFile(json));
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
        if (ShowModal(window) == true) ShowStatus($"カレンダーから {window.ImportedCount}件を取り込みました");
    }

    /// <summary>JSON を貼って取り込む窓を開く。<paramref name="text"/> が null ならクリップボードの JSON を使う。</summary>
    private void ImportJson(string? text = null, string? source = null)
    {
        var window = new JsonImportWindow(_service, text, source) { Owner = DialogOwner() };
        if (ShowModal(window) == true) ShowStatus($"JSON から {window.ImportedCount}件を取り込みました");
    }

    private void ImportJsonFile(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"JSON を読めませんでした: {ex.Message}");
            return;
        }
        ImportJson(text, Path.GetFileName(path));
    }
}
