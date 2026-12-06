using System;
using System.Collections.Generic;

namespace GilDelta.Diagnostics;

/// <summary>
/// Exception reporting for a path that runs every frame. The first exception of each type
/// is logged in full; repeats are only counted and summarised at most once an hour, so a
/// game update that breaks a read shows up in the log without flooding it.
/// After <see cref="BackoffAfter"/> failures in a row, <see cref="ShouldAttempt"/> lets one
/// attempt through per <see cref="BackoffInterval"/> until one succeeds.
/// </summary>
/// <remarks>Not thread-safe: one instance per path, used from the framework thread only.</remarks>
public sealed class FaultLog
{
    public const int BackoffAfter = 3;
    public static readonly TimeSpan BackoffInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan SummaryInterval = TimeSpan.FromHours(1);

    private readonly string _what;
    private readonly Action<Exception, string> _first;
    private readonly Action<string> _summary;
    private readonly Func<DateTimeOffset> _clock;

    private readonly HashSet<string> _seen = new();
    private readonly Dictionary<string, int> _repeats = new();
    private DateTimeOffset? _lastSummary;
    private DateTimeOffset? _nextAttempt;
    private int _consecutive;

    /// <param name="what">What failed, as it should read in the log line.</param>
    /// <param name="first">Logs the first exception of a type, with the exception attached.</param>
    /// <param name="summary">Logs the hourly count of repeats.</param>
    public FaultLog(string what, Action<Exception, string> first, Action<string> summary, Func<DateTimeOffset>? clock = null)
    {
        _what = what;
        _first = first;
        _summary = summary;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public bool ShouldAttempt() => _nextAttempt is not { } next || _clock() >= next;

    public void Succeeded()
    {
        _consecutive = 0;
        _nextAttempt = null;
    }

    public void Report(Exception e)
    {
        var now = _clock();
        if (++_consecutive >= BackoffAfter) _nextAttempt = now + BackoffInterval;

        var type = e.GetType().FullName ?? e.GetType().Name;
        if (_seen.Add(type))
        {
            _lastSummary ??= now;
            Safe(() => _first(e, $"GilDelta: {_what}失敗（{type}）；之後同類例外每小時只記一行次數"));
            return;
        }

        _repeats[type] = _repeats.GetValueOrDefault(type) + 1;
        if (_lastSummary is { } last && now - last < SummaryInterval) return;

        _lastSummary = now;
        foreach (var (name, count) in _repeats)
            Safe(() => _summary($"GilDelta: {_what}在過去一小時內又失敗 {count} 次（{name}）"));
        _repeats.Clear();
    }

    private static void Safe(Action log)
    {
        try
        {
            log();
        }
        catch
        {
            // Reporting must never be the thing that breaks the frame.
        }
    }
}
