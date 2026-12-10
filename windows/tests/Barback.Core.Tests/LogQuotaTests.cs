using Barback.Core;

namespace Barback.Core.Tests;

public class LogQuotaTests
{
    [Fact]
    public void PressureIsDebouncedWithinThirtySeconds()
    {
        long now = 1000;
        var quota = new LogQuota(10, tickSource: () => now);
        int count = 0;
        quota.Pressure += () => count++;
        for (int i = 0; i < 5; i++) Assert.False(quota.TryReserve(11));
        Assert.Equal(1, count);
        now += LogQuota.PressureIntervalMilliseconds - 1;
        quota.ReportPressure();
        Assert.Equal(1, count);
        now += 1;
        quota.ReportPressure();
        Assert.Equal(2, count);
        Assert.True(quota.TryReserve(10, reportPressure: false));
        Assert.False(quota.TryReserve(1, reportPressure: false));
        Assert.Equal(2, count);
    }

    [Fact]
    public void AThrowingSubscriberDoesNotBreakLaterReservations()
    {
        var quota = new LogQuota(10);
        quota.Pressure += () => throw new InvalidOperationException("subscriber");
        Assert.False(quota.TryReserve(11));
        Assert.True(quota.TryReserve(10));
        Assert.Equal(10, quota.UsedBytes);
    }

    [Fact]
    public void ConcurrentReservationsNeverExceedTheLimit()
    {
        var quota = new LogQuota(1000);
        Parallel.For(0, 32, _ => { while (quota.TryReserve(10, reportPressure: false)) { } });
        Assert.Equal(1000, quota.UsedBytes);
        Assert.False(quota.TryReserve(1, reportPressure: false));
        quota.Release(1000);
        Assert.Equal(0, quota.UsedBytes);
        Assert.True(quota.TryReserve(1, reportPressure: false));
    }

    [Fact]
    public void ReleaseClampsAtZeroAndReconcileResetsDrift()
    {
        var quota = new LogQuota(100, initialBytes: 25);
        quota.Release(500);
        Assert.Equal(0, quota.UsedBytes);
        quota.Reconcile(42);
        Assert.Equal(42, quota.UsedBytes);
        quota.Reconcile(-10);
        Assert.Equal(0, quota.UsedBytes);
    }
}
