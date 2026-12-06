using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: ふり返り・日報（R / N）、週報・月報（W）、アーカイブ（Shift+X）。</summary>
public partial class MainWindow
{
    /// <summary>古い完了タスクをアーカイブに移す（<see cref="TaskArchive"/>）。件数を見せて確認し、先にバックアップを取る。</summary>
    private void ArchiveOld()
    {
        var days = _config.ArchiveAfterDays;
        var plan = TaskArchive.Plan(_service, days);
        if (plan.Count == 0)
        {
            ShowStatus($"アーカイブに移すものはありません（完了してから {days} 日以上触っていないタスクを移します）");
            return;
        }
        var files = string.Join("\n", plan.Select(p => $"  {Path.GetFileName(_store.ArchivePath(p.Year))}  {p.Count} 件"));
        var message =
            $"完了してから {days} 日以上触っていないタスク {plan.Sum(p => p.Count)} 件を、\n" +
            $"{_store.ArchiveDirectory} に移しますか？\n\n{files}\n\n" +
            "プロジェクト・作業分類の候補と、まとまりの進み具合の数から外れます（まとまりの名前は残ります）。\n" +
            "過去の日報・週報・月報には今までどおり入ります。\n" +
            "移す前に tasks.json のバックアップを取ります。戻す機能はありません。";
        var answer = RunModal(() => MessageBox.Show(DialogOwner(), message, "古い完了タスクをアーカイブ",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No));
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            _store.Backup(_service.Now);
            var moved = TaskArchive.Archive(_service, _store, days); // tasks.json は Changed で保存される
            // tasks.json の保存に失敗しても、アーカイブと両方に残るだけ（tasks.json のほうが使われる）。成功の知らせで隠さない
            ShowStatus(_saveFailed
                ? $"{moved} 件をアーカイブに書きましたが、tasks.json を保存できませんでした（次に保存できたときに外れます）"
                : $"{moved} 件をアーカイブに移しました: {_store.ArchiveDirectory}");
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            RunModal(() => MessageBox.Show(DialogOwner(), $"アーカイブできませんでした（何も移していません）:\n{ex.Message}", "アーカイブ",
                MessageBoxButton.OK, MessageBoxImage.Warning));
        }
    }

    /// <summary>その日のふり返り（課題・学び・所感）を窓で書かせる。キャンセルなら null。</summary>
    private DayNotes? AskNotes(DateOnly day, string okLabel)
    {
        var window = new NotesWindow("ふり返り", BusinessDayCalendar.Key(day), _service.GetNotes(day), okLabel) { Owner = DialogOwner() };
        return ShowModal(window) == true ? window.Result : null;
    }

    /// <summary>過去の業務日を選ばせる（最初は前の日）。キャンセルなら null。</summary>
    private DateOnly? AskPastDay(string heading)
    {
        var today = _service.Today;
        var window = new DayPickWindow(heading, _service, from => TaskArchive.ViewFrom(_service, _store, from),
            _config.ReportDirectoryPath, today.AddDays(-1)) { Owner = DialogOwner() };
        return ShowModal(window) == true ? window.Result : null;
    }

    /// <summary>知らせに出す日の名前: 今日なら空、ほかは「12/5 の」（年が違えば「2025/12/5 の」）。</summary>
    private string DayLabel(DateOnly day)
    {
        var today = _service.Today;
        if (day == today) return "";
        return day.Year == today.Year ? $"{day.Month}/{day.Day} の" : $"{day.Year}/{day.Month}/{day.Day} の";
    }

    private void EditNotes(DateOnly day)
    {
        if (AskNotes(day, "保存") is not { } notes) return;
        _service.SetNotes(day, notes);
        ShowStatus($"{DayLabel(day)}ふり返りを保存しました");
    }

    private void EditPastNotes()
    {
        if (AskPastDay("ふり返りを書く日") is { } day) EditNotes(day);
    }

    private void PastReport()
    {
        if (AskPastDay("日報を書き出す日") is { } day) Report(day);
    }

    /// <summary>
    /// ふり返りを書かせてから、その日の日報を書き出してクリップボードにコピーする。
    /// 今日なら明日の予定を今日の列に残っているタスクにする。過去の日は、その日に決めた明日の予定をそのまま使う
    /// （今の列はその日の続きとは限らないので変えない）。
    /// </summary>
    private void Report(DateOnly day)
    {
        // 古い日はアーカイブを読み足す。読めなければ、書かせる前に知らせてやめる（足りない内容で出さないように）
        TaskService view;
        try
        {
            view = TaskArchive.ViewFrom(_service, _store, day);
        }
        catch (Exception ex) when (ex is DataLoadException or IOException or UnauthorizedAccessException)
        {
            ShowStatus($"アーカイブを読めないので日報を出せません: {ex.Message}");
            return;
        }

        if (AskNotes(day, "日報を書き出す") is not { } notes) return;
        var isToday = day == _service.Today;
        var previousTomorrow = _service.GetDay(day)?.TomorrowTaskIds?.ToList();
        // 日ごとの記録は view と同じものを指すので、ここで書けば日報に載る
        _service.SetNotes(day, notes);
        // 明日の予定 = 今日の列に残っているタスク
        if (isToday) _service.SetTomorrow(day, _service.OpenIn(PlanSlot.Today).Select(t => t.Id));
        var markdown = ReportGenerator.Generate(view, day);

        string? path = null;
        try
        {
            path = ReportWriter.Write(_config.ReportDirectoryPath, day, markdown);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"{DayLabel(day)}日報を保存できませんでした: {ex.Message}");
        }

        var copied = false;
        try
        {
            Clipboard.SetText(markdown);
            copied = true;
        }
        catch (ExternalException)
        {
        }

        if (path is not null)
            ShowStatus($"{DayLabel(day)}日報を書き出しました{(copied ? "（コピー済み）" : "")}: {path}");
        else if (copied)
            ShowStatus($"{DayLabel(day)}日報をクリップボードにコピーしました（ファイルには保存できませんでした）");
        else if (isToday)
        {
            // ファイルにもクリップボードにも出せなかったなら日報は出ていないので、選んだ予定は元に戻す。
            // 書いたふり返りは捨てない（もう一度 R を押せば、そのまま出せる）
            _service.SetTomorrow(day, previousTomorrow);
        }
    }

    // ---------- 週報・月報（W） ----------

    private void PeriodReport()
    {
        var window = new PeriodReportWindow(from => TaskArchive.ViewFrom(_service, _store, from), _config.ReportDirectoryPath,
            _service.Today, PeriodKind.Week) { Owner = DialogOwner() };
        if (ShowModal(window) == true && window.Message is { } message) ShowStatus(message);
    }
}
