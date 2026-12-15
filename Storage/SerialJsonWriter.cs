using System;
using System.Threading;
using System.Threading.Tasks;

namespace GilDelta.Storage;

/// <summary>
/// Last-write-wins background writer for one small file.
/// No lock is ever held across file I/O. At most one background write runs at a time;
/// payloads queued while a write is in flight replace each other, because for a
/// snapshot file only the newest one matters.
/// </summary>
/// <remarks>
/// A payload is either text serialized by the caller, or a render function that runs on
/// the writer's thread. A render function must only read data nobody mutates any more
/// (an array copied for it), never live framework-thread collections.
/// </remarks>
public sealed class SerialJsonWriter
{
    /// <summary>How long <see cref="Flush()"/> waits for a background write already running.</summary>
    public static readonly TimeSpan DefaultFlushWait = TimeSpan.FromSeconds(2);

    private sealed class Job(string? text, Func<string>? render, long generation)
    {
        public string? Text { get; } = text;
        public Func<string>? Render { get; } = render;
        public long Generation { get; } = generation;
    }

    private readonly string _path;
    private readonly Action<Exception>? _onError;
    private readonly Action<long>? _onWritten;

    private Job? _pending;
    private int _running;

    /// <param name="onWritten">
    /// Raised after every completed write attempt with the generation of the payload that
    /// was actually written, on whichever thread did the write - including failed ones.
    /// It fires unconditionally on purpose: a caller that suspends appends while a rewrite
    /// is in flight would otherwise suspend them forever if the rewrite failed.
    /// Payloads replaced before they were written never report.
    /// </param>
    public SerialJsonWriter(string path, Action<Exception>? onError = null, Action<long>? onWritten = null)
    {
        _path = path;
        _onError = onError;
        _onWritten = onWritten;
    }

    public string Path => _path;

    /// <summary>Schedules <paramref name="payload"/> to be written; returns immediately.</summary>
    public void Queue(string payload) => Enqueue(new Job(payload, null, 0));

    /// <summary>
    /// Schedules <paramref name="render"/> to run and its result to be written, off the
    /// calling thread; returns immediately.
    /// </summary>
    public void Queue(Func<string> render, long generation) => Enqueue(new Job(null, render, generation));

    private void Enqueue(Job job)
    {
        Interlocked.Exchange(ref _pending, job);
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        Task.Run(Drain);
    }

    /// <summary>
    /// Writes whatever is still queued, on the calling thread, after waiting up to
    /// <see cref="DefaultFlushWait"/> for a background write already running, so the newest
    /// payload is the one that lands last. Used from <c>Dispose()</c>.
    /// </summary>
    public void Flush() => Flush(DefaultFlushWait);

    /// <returns>false when the background write was still running after <paramref name="maxWait"/>.</returns>
    /// <remarks>The caller must not queue concurrently; it is meant for shutdown.</remarks>
    public bool Flush(TimeSpan maxWait) => FlushCore(null, maxWait);

    /// <summary>
    /// Like <see cref="Flush(TimeSpan)"/>, but drops whatever is queued and writes
    /// <paramref name="render"/>'s result instead.
    /// </summary>
    public bool WriteNow(Func<string> render, long generation, TimeSpan maxWait) =>
        FlushCore(new Job(null, render, generation), maxWait);

    private bool FlushCore(Job? replacement, TimeSpan maxWait)
    {
        var queued = Interlocked.Exchange(ref _pending, null);
        var idle = WaitIdle(maxWait);
        var job = replacement ?? queued;
        if (job is not null) Write(job);
        return idle;
    }

    private bool WaitIdle(TimeSpan maxWait)
    {
        var deadline = Environment.TickCount64 + (long)Math.Max(0, maxWait.TotalMilliseconds);
        while (Volatile.Read(ref _running) != 0)
        {
            if (Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(1);
        }
        return true;
    }

    private void Drain()
    {
        while (true)
        {
            var payload = Interlocked.Exchange(ref _pending, null);
            if (payload is null)
            {
                Volatile.Write(ref _running, 0);

                // A Queue() can land between the Exchange above and the flag reset;
                // that payload would otherwise sit unwritten forever because the
                // queueing thread saw _running == 1 and did not start a task.
                if (Volatile.Read(ref _pending) is null) return;
                if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
                continue;
            }

            Write(payload);
        }
    }

    private void Write(Job job)
    {
        try
        {
            AtomicFile.WriteAllText(_path, job.Text ?? job.Render!());
        }
        catch (Exception e)
        {
            try
            {
                _onError?.Invoke(e);
            }
            catch
            {
                // An error handler that throws would end Drain with _running stuck at 1.
            }
        }
        finally
        {
            try
            {
                _onWritten?.Invoke(job.Generation);
            }
            catch
            {
                // A completion handler must never take the writer down with it.
            }
        }
    }
}
