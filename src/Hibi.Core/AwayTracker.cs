namespace Hibi.Core;

/// <summary>離席（ロック・スリープ）から戻ったときに、止め忘れの確認へ渡す情報。</summary>
public sealed record AwayReturn(DateTimeOffset AwaySince, DateTimeOffset ReturnedAt, Guid TaskId, DateTimeOffset LogStart)
{
    public TimeSpan Duration => ReturnedAt - AwaySince;
}

/// <summary>
/// PC のロック・スリープからの復帰を追い、タイマーが動いたまま一定時間以上離れていたかを判定する。
/// ロック→スリープ→復帰→ロック解除のように複数の通知が重なっても、最初の離席時刻を保ち、復帰時は1回だけ返す。
/// </summary>
public sealed class AwayTracker
{
    private DateTimeOffset? _awaySince;
    private bool _locked;
    private bool _suspended;
    private DateTimeOffset? _lastHeartbeat;
    private DateTimeOffset? _lastReturnedAt;

    /// <summary>ロックやスリープで離席中か。</summary>
    public bool IsAway => _locked || _suspended;

    /// <summary>離席を始めた時刻（離席中でなければ null）。</summary>
    public DateTimeOffset? AwaySince => _awaySince;

    /// <summary>画面ロック・セッション切断を記録する。</summary>
    public void OnLock(DateTimeOffset now)
    {
        if (_lastReturnedAt is { } ret && now < ret) return;
        _locked = true;
        _awaySince ??= now;
    }

    /// <summary>スリープ・休止への移行を記録する。</summary>
    public void OnSuspend(DateTimeOffset now)
    {
        if (_lastReturnedAt is { } ret && now < ret) return;
        _suspended = true;
        _awaySince ??= now;
    }

    /// <summary>ロック解除・セッション再接続を処理する。確認が必要なら <see cref="AwayReturn"/> を返す。</summary>
    public AwayReturn? OnUnlock(DateTimeOffset now, (TaskItem Task, WorkLog Log)? running, TimeSpan threshold)
    {
        _locked = false;
        _suspended = false;
        _lastHeartbeat = now;
        return CompleteReturn(now, running, threshold);
    }

    /// <summary>スリープ・休止からの復帰を処理する。まだロック中ならロック解除まで待つ。</summary>
    public AwayReturn? OnResume(DateTimeOffset now, (TaskItem Task, WorkLog Log)? running, TimeSpan threshold)
    {
        _suspended = false;
        _lastHeartbeat = now;
        if (_locked) return null;
        return CompleteReturn(now, running, threshold);
    }

    /// <summary>
    /// 定期ティックから呼ぶ。Modern Standby などで Suspend / Resume が届かないまま長時間止まっていた場合や、
    /// Resume より先にタイマーが動いた場合のフォールバックとして復帰を拾う。
    /// </summary>
    public AwayReturn? OnHeartbeat(DateTimeOffset now, (TaskItem Task, WorkLog Log)? running, TimeSpan threshold)
    {
        var prev = _lastHeartbeat;
        _lastHeartbeat = now;
        if (_locked) return null;
        if (prev is null || threshold <= TimeSpan.Zero) return null;
        if (now - prev.Value < threshold) return null;
        _suspended = false;
        _awaySince ??= prev.Value;
        return CompleteReturn(now, running, threshold);
    }

    private AwayReturn? CompleteReturn(DateTimeOffset now, (TaskItem Task, WorkLog Log)? running, TimeSpan threshold)
    {
        var awaySince = _awaySince;
        _awaySince = null;
        if (_lastReturnedAt is null || now > _lastReturnedAt.Value) _lastReturnedAt = now;
        if (awaySince is null || running is not { } r || threshold <= TimeSpan.Zero) return null;
        if (now - awaySince.Value < threshold) return null;
        // 離席時刻より後に始まったタイマーは離席前からの止め忘れではない
        if (awaySince.Value < r.Log.Start) return null;
        return new AwayReturn(awaySince.Value, now, r.Task.Id, r.Log.Start);
    }
}
