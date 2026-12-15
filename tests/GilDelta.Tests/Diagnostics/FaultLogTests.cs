using System.Collections.Generic;
using GilDelta.Diagnostics;

namespace GilDelta.Tests.Diagnostics;

public class FaultLogTests
{
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-06T18:00:00+08:00");
    private readonly List<string> _firsts = new();
    private readonly List<string> _summaries = new();

    private FaultLog New() => new("讀取測試", (_, m) => _firsts.Add(m), _summaries.Add, () => _now);

    [Fact]
    public void A_healthy_path_logs_nothing()
    {
        var log = New();
        for (var i = 0; i < 100; i++)
        {
            Assert.True(log.ShouldAttempt());
            log.Succeeded();
        }

        Assert.Empty(_firsts);
        Assert.Empty(_summaries);
    }

    [Fact]
    public void Each_exception_type_is_logged_once_then_counted_hourly()
    {
        var log = New();
        for (var i = 0; i < 60; i++)
        {
            log.Report(new InvalidOperationException());
            _now += TimeSpan.FromSeconds(1);
        }
        log.Report(new NullReferenceException());

        Assert.Equal(2, _firsts.Count);
        Assert.Empty(_summaries);

        _now += TimeSpan.FromHours(1);
        log.Report(new InvalidOperationException());

        var summary = Assert.Single(_summaries);
        Assert.Contains("60", summary);
        Assert.Contains(nameof(InvalidOperationException), summary);
    }

    [Fact]
    public void Repeated_failures_back_off_until_one_succeeds()
    {
        var log = New();
        for (var i = 0; i < FaultLog.BackoffAfter; i++) log.Report(new InvalidOperationException());

        Assert.False(log.ShouldAttempt());
        _now += FaultLog.BackoffInterval;
        Assert.True(log.ShouldAttempt());

        log.Succeeded();
        log.Report(new InvalidOperationException());
        Assert.True(log.ShouldAttempt());
    }
}
