#nullable enable

using System;
using System.Threading;
using Microsoft.UI.Dispatching;
using Windows.Foundation;

namespace FineQ.Windows.Services;

/// <summary>
/// <see cref="IUiDispatcher"/> backed by a WinUI <see cref="DispatcherQueue"/>.
/// </summary>
internal sealed class UiDispatcher : IUiDispatcher
{
    private readonly DispatcherQueue _queue;

    public UiDispatcher(DispatcherQueue queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public bool HasThreadAccess => _queue.HasThreadAccess;

    public bool TryEnqueue(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return _queue.TryEnqueue(() => action());
    }

    /// <summary>
    /// Creates a repeating UI-thread timer. The first tick arrives one interval from now; the
    /// timer is stopped and detached when the returned handle is disposed.
    /// </summary>
    public IDisposable CreateTimer(TimeSpan interval, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        // DispatcherQueueTimer rejects a zero interval; clamp so a caller asking for "as soon
        // as possible" still gets a working timer.
        if (interval <= TimeSpan.Zero)
        {
            interval = TimeSpan.FromMilliseconds(1);
        }

        var timer = _queue.CreateTimer();
        timer.Interval = interval;
        timer.IsRepeating = true;

        TypedEventHandler<DispatcherQueueTimer, object> handler = (_, _) => callback();
        timer.Tick += handler;
        timer.Start();

        return new TimerHandle(_queue, timer, handler);
    }

    private sealed class TimerHandle : IDisposable
    {
        private readonly DispatcherQueue _queue;
        private readonly DispatcherQueueTimer _timer;
        private readonly TypedEventHandler<DispatcherQueueTimer, object> _handler;
        private int _disposed;

        public TimerHandle(
            DispatcherQueue queue,
            DispatcherQueueTimer timer,
            TypedEventHandler<DispatcherQueueTimer, object> handler)
        {
            _queue = queue;
            _timer = timer;
            _handler = handler;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_queue.HasThreadAccess)
            {
                Stop();
            }
            else
            {
                // The queue owns the timer, so stopping it from the wrong thread can throw.
                _queue.TryEnqueue(Stop);
            }
        }

        private void Stop()
        {
            _timer.Stop();
            _timer.Tick -= _handler;
        }
    }
}
