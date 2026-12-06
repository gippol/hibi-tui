using System.Globalization;
using Hibi.Core;

namespace Hibi.Desktop;

/// <summary>見渡す画面: 作業時間（T: 作業記録を直す / Shift+Space: 時刻を指定して開始・止める / 止め忘れ）。</summary>
public partial class MainWindow
{
    /// <summary>止め忘れ: 長く動いたままのタイマーがあれば、止めた時刻を聞く。</summary>
    private void CheckForgottenTimer()
    {
        if (_service.Running is not { } r) return;
        if (_service.Now - r.Log.Start < _config.ForgottenTimerWarning) return;
        AskStopAt(forgotten: true);
    }

    internal void EditWorkLogs(TaskItem task)
    {
        if (!task.IsCompleted) _selectedId = task.Id;
        ShowModal(new WorkLogWindow(_service, task) { Owner = DialogOwner() });
    }

    /// <summary>計測中のタスクなら止める時刻を、そうでなければ始めた時刻を聞く。</summary>
    internal void StartOrStopAt(TaskItem task)
    {
        if (task.IsRunning) AskStopAt(forgotten: false);
        else AskStartAt(task);
    }

    private void Ask(TimeAsk ask) => ShowModal(new TimeAskWindow(ask, () => _service.Now) { Owner = DialogOwner() });

    /// <summary>
    /// 時刻の入力は分単位なので、開始と同じ分（例: 14:15:10 開始に対して 14:15）が指定されたときは、
    /// 同じ分の中で開始より後の時刻に補正する（1分未満のため記録は残らずタイマーだけ止まる）。
    /// </summary>
    internal static DateTimeOffset ResolveStopAt(DateTimeOffset at, DateTimeOffset start, DateTimeOffset now)
    {
        if (at <= start && now > start && SameMinute(at, start))
            return SameMinute(now, start) ? now : start.AddTicks(1);
        return at;
    }

    private static bool SameMinute(DateTimeOffset a, DateTimeOffset b) =>
        a.UtcTicks / TimeSpan.TicksPerMinute == b.UtcTicks / TimeSpan.TicksPerMinute;

    /// <summary>時刻の入力欄に入れる形。今日なら時刻だけ。</summary>
    private static string TimeInput(DateTimeOffset at, DateTimeOffset now) =>
        at.ToString(at.Date == now.Date ? "HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Ago(DateTimeOffset at, DateTimeOffset now) =>
        now - at < TimeSpan.FromMinutes(1) ? "今" : Estimate.Format((int)(now - at).TotalMinutes) + "前";

    private void AskStartAt(TaskItem task)
    {
        if (task.IsCompleted) return;
        _selectedId = task.Id;
        var now = _service.Now;
        var choices = new List<TimeChoice>();
        if (_service.LatestEnd(_service.Running?.Log) is { } le && le.At < now && now - le.At <= TimeSpan.FromHours(12))
            choices.Add(new($"前の作業の終わり {le.At:HH:mm}", TimeInput(le.At, now)));
        choices.AddRange([new("5分前", "-5"), new("15分前", "-15"), new("30分前", "-30"), new("1時間前", "-60")]);
        var other = _service.Running is { } r && r.Task != task ? r.Task : null;
        Ask(new TimeAsk(
            "さかのぼって開始",
            "何時から始めましたか？",
            $"「{task.Title}」" + (other is null ? "" : $"\n計測中の「{other.Title}」は、この時刻で止まります。"),
            "開始時刻",
            choices[0].Text,
            choices,
            (at, currentNow) => at > currentNow
                ? new TimePreview("未来の時刻は指定できません", IsError: true)
                : new TimePreview($"{at:M/d HH:mm} から計測する（{Ago(at, currentNow)}）"),
            at => _service.StartAt(task.Id, at),
            "この時刻から開始"));
    }

    private void AskStopAt(bool forgotten)
    {
        if (_service.Running is not { } r) return;
        var now = _service.Now;
        var start = r.Log.Start;
        var byEstimate = start + TimeSpan.FromMinutes(r.Task.EstimateMinutes ?? Estimate.Default);
        var choices = new List<TimeChoice> { new($"今 {now:HH:mm}", TimeInput(now, now)) };
        if (byEstimate < now) choices.Add(new($"見積もりの分 {byEstimate:HH:mm}", TimeInput(byEstimate, now)));
        choices.AddRange([new("5分前", "-5"), new("15分前", "-15"), new("30分前", "-30")]);
        Ask(new TimeAsk(
            forgotten ? "止め忘れ" : "時刻を指定して止める",
            forgotten ? "止め忘れていませんか？" : "何時に止めましたか？",
            forgotten
                ? $"「{r.Task.Title}」のタイマーが {Estimate.Format((int)(now - start).TotalMinutes)} 動いています（{start:M/d HH:mm} から）。止めた時刻を入れてください。"
                : $"「{r.Task.Title}」を {start:M/d HH:mm} から計測中",
            "終了時刻",
            TimeInput(forgotten && byEstimate < now ? byEstimate : now, now),
            choices,
            (at, currentNow) =>
            {
                var stopAt = ResolveStopAt(at, start, currentNow);
                if (stopAt > currentNow) return new TimePreview("未来の時刻は指定できません", IsError: true);
                if (stopAt <= start) return new TimePreview("開始より前の時刻です", IsError: true);
                var duration = stopAt - start;
                var detail = duration < TaskService.MinimumWorkLog
                    ? "1分未満のため記録は残りません"
                    : $"計測 {Estimate.Format((int)duration.TotalMinutes)}";
                return new TimePreview($"{stopAt:M/d HH:mm} で止める（{detail}）");
            },
            at => _service.StopAt(ResolveStopAt(at, start, _service.Now)),
            "この時刻で止める",
            forgotten ? "このまま続ける" : "キャンセル"));
    }
}
