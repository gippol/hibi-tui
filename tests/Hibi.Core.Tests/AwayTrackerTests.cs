namespace Hibi.Core.Tests;

public sealed class AwayTrackerTests
{
    private static readonly TimeSpan Threshold = TimeSpan.FromMinutes(15);

    [Fact]
    public void ロック中にしきい値以上たって解除すると離席時刻を返す()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        clock.Advance(TimeSpan.FromHours(1)); // 12:00
        var lockedAt = svc.Now;
        tracker.OnLock(lockedAt);
        Assert.True(tracker.IsAway);

        clock.Advance(TimeSpan.FromMinutes(45)); // 12:45
        var ret = tracker.OnUnlock(svc.Now, svc.Running, Threshold);

        Assert.False(tracker.IsAway);
        Assert.NotNull(ret);
        Assert.Equal(lockedAt, ret.AwaySince);
        Assert.Equal(svc.Now, ret.ReturnedAt);
        Assert.Equal(TimeSpan.FromMinutes(45), ret.Duration);
        Assert.Equal(task.Id, ret.TaskId);
        Assert.Equal(svc.Running!.Value.Log.Start, ret.LogStart);
    }

    [Fact]
    public void 短い離席や計測していないときは返さない()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        tracker.OnLock(svc.Now);
        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Null(tracker.OnUnlock(svc.Now, svc.Running, Threshold));

        // 計測していないとき
        svc.Stop();
        tracker.OnLock(svc.Now);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(tracker.OnUnlock(svc.Now, svc.Running, Threshold));
    }

    [Fact]
    public void しきい値が0のときは確認しない()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        tracker.OnLock(svc.Now);
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(tracker.OnUnlock(svc.Now, svc.Running, TimeSpan.Zero));
    }

    [Fact]
    public void ロックからスリープして復帰してもロック解除まで待ち最初の離席時刻を1回だけ返す()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        clock.Advance(TimeSpan.FromMinutes(30)); // 11:30 ロック
        var lockedAt = svc.Now;
        tracker.OnLock(lockedAt);

        clock.Advance(TimeSpan.FromMinutes(10)); // 11:40 スリープ
        tracker.OnSuspend(svc.Now);

        clock.Advance(TimeSpan.FromHours(1)); // 12:40 スリープ復帰（まだロック中）
        Assert.Null(tracker.OnResume(svc.Now, svc.Running, Threshold));
        Assert.Null(tracker.OnHeartbeat(svc.Now, svc.Running, Threshold));

        clock.Advance(TimeSpan.FromMinutes(5)); // 12:45 ロック解除
        var ret = tracker.OnUnlock(svc.Now, svc.Running, Threshold);

        Assert.NotNull(ret);
        Assert.Equal(lockedAt, ret.AwaySince);
        Assert.Equal(TimeSpan.FromMinutes(75), ret.Duration);
        // 2回目は返さない
        Assert.Null(tracker.OnUnlock(svc.Now, svc.Running, Threshold));
    }

    [Fact]
    public void ロックなしのスリープ復帰はResumeで1回だけ返す()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();
        tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);

        clock.Advance(TimeSpan.FromMinutes(10)); // 11:10
        var suspendedAt = svc.Now;
        tracker.OnSuspend(suspendedAt);

        clock.Advance(TimeSpan.FromMinutes(30)); // 11:40
        var ret = tracker.OnResume(svc.Now, svc.Running, Threshold);

        Assert.NotNull(ret);
        Assert.Equal(suspendedAt, ret.AwaySince);
        // 直後のハートビートでは二重に返さない
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(tracker.OnHeartbeat(svc.Now, svc.Running, Threshold));
    }

    [Fact]
    public void SuspendやResumeが来なくてもハートビートの空きからスリープ復帰を拾う()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        var lastAlive = svc.Now;
        Assert.Null(tracker.OnHeartbeat(lastAlive, svc.Running, Threshold));

        // Modern Standby などで 40 分間タイマーが止まっていた想定
        clock.Advance(TimeSpan.FromMinutes(40));
        var ret = tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);

        Assert.NotNull(ret);
        Assert.Equal(lastAlive, ret.AwaySince);
        Assert.Equal(TimeSpan.FromMinutes(40), ret.Duration);
    }

    [Fact]
    public void SuspendのあとResumeより先にハートビートが来ても1回だけ検知する()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        clock.Advance(TimeSpan.FromMinutes(5)); // 11:05
        tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);
        var suspendedAt = svc.Now;
        tracker.OnSuspend(suspendedAt);

        clock.Advance(TimeSpan.FromMinutes(30)); // 11:35
        var ret = tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);
        Assert.NotNull(ret);
        Assert.Equal(suspendedAt, ret.AwaySince);

        // 遅れて Resume が届いても二重にならない
        Assert.Null(tracker.OnResume(svc.Now, svc.Running, Threshold));
    }

    [Fact]
    public void 離席時刻より後に始まったタイマーは対象外()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        var tracker = new AwayTracker();

        tracker.OnLock(svc.Now); // 11:00 ロック
        clock.Advance(TimeSpan.FromMinutes(20)); // 11:20
        svc.Start(task.Id);
        clock.Advance(TimeSpan.FromMinutes(10)); // 11:30

        Assert.Null(tracker.OnUnlock(svc.Now, svc.Running, Threshold));
    }

    [Fact]
    public void 時計が戻ったときは誤って検知しない()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);
        clock.Advance(TimeSpan.FromMinutes(-30));
        Assert.Null(tracker.OnHeartbeat(svc.Now, svc.Running, Threshold));
    }

    [Fact]
    public void ハートビートで先に復帰検知したあとに遅れてSuspendとResumeが届いても二重に返さない()
    {
        var (svc, clock) = Fixture.Create(FakeClock.At(2026, 12, 7, 11, 0));
        var task = svc.Add("API実装");
        svc.Start(task.Id);
        var tracker = new AwayTracker();

        tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);
        var suspendedAt = svc.Now.AddMinutes(1); // 11:01 に Suspend が発火してキュー待ちになった想定

        clock.Advance(TimeSpan.FromMinutes(40)); // 11:40 に復帰して先に OnHeartbeat が走った
        var first = tracker.OnHeartbeat(svc.Now, svc.Running, Threshold);
        Assert.NotNull(first);

        // 遅れてディスパッチされた 11:01 の Suspend と 11:40 の Resume は無視される
        tracker.OnSuspend(suspendedAt);
        Assert.False(tracker.IsAway);
        Assert.Null(tracker.OnResume(svc.Now, svc.Running, Threshold));
    }
}
