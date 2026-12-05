using System.Globalization;

namespace Hibi.Core;

/// <summary>カレンダーの予定（<see cref="ICalendar"/>）をタスクとして取り込むときの決まりごと。</summary>
public sealed partial class TaskService
{
    /// <summary>
    /// 予定から作るタスクのタイトル: `定例会議（12/7 10:00〜11:00）`。
    /// 同じ予定を2回取り込まないように、このタイトルのタスクがあるかで見分ける（<see cref="IsImported"/>）。
    /// </summary>
    public static string EventTitle(CalendarEvent e)
    {
        var title = string.Join(' ', e.Title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var c = CultureInfo.InvariantCulture;
        return $"{title}（{e.Start.ToString("M/d HH:mm", c)}〜{e.End.ToString(e.End.Date == e.Start.Date ? "HH:mm" : "M/d HH:mm", c)}）";
    }

    /// <summary>予定の長さを見積もりにする。15分から <see cref="Estimate.Max"/> までに収める。</summary>
    public static int EventEstimate(CalendarEvent e) =>
        Math.Clamp((int)Math.Ceiling(e.Duration.TotalMinutes), Estimate.Steps[0], Estimate.Max);

    /// <summary>入れる先: 今日（業務日）の予定なら今日、ほかは今週。</summary>
    public PlanSlot EventSlot(CalendarEvent e) => Calendar.DayOf(e.Start) == Today ? PlanSlot.Today : PlanSlot.Week;

    /// <summary>もう取り込んだか（同じタイトルのタスクがある。完了したものも含む）。</summary>
    public bool IsImported(CalendarEvent e)
    {
        var title = EventTitle(e);
        return Data.Tasks.Any(t => t.Title == title);
    }

    /// <summary>
    /// 予定を取り込むときの一行（<see cref="CaptureAll"/> に渡す）。<paramref name="extra"/> は一行記法で書いた
    /// まとまり・プロジェクト・見積もり・入れる先（書いたものが予定から決めたものより優先）。
    /// </summary>
    public CaptureLine.Result EventLine(CalendarEvent e, CaptureLine.Result? extra = null) =>
        new(EventTitle(e),
            extra?.EstimateMinutes ?? EventEstimate(e),
            extra?.Project,
            extra?.Activity,
            extra?.Goal,
            extra?.Slot ?? EventSlot(e));
}
