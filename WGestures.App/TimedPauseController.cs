using System;
using System.Threading;

namespace WGestures.App
{
    internal sealed class TimedPauseController : IDisposable
    {
        private readonly object _sync = new object();
        private readonly Action _pauseAction;
        private readonly Action _resumeAction;
        private readonly SynchronizationContext _uiSyncContext;
        private readonly Func<DateTime> _utcNow;

        private System.Threading.Timer _timer;
        private int _generation;
        private bool _disposed;

        public DateTime? ResumeAtUtc { get; private set; }

        public bool HasPendingResume
        {
            get
            {
                lock (_sync)
                {
                    return !_disposed && _timer != null && ResumeAtUtc.HasValue;
                }
            }
        }

        public TimedPauseController(
            Action pauseAction,
            Action resumeAction,
            SynchronizationContext uiSyncContext = null,
            Func<DateTime> utcNow = null)
        {
            _pauseAction = pauseAction ?? throw new ArgumentNullException(nameof(pauseAction));
            _resumeAction = resumeAction ?? throw new ArgumentNullException(nameof(resumeAction));
            _uiSyncContext = uiSyncContext;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public void PauseFor(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be positive.");
            }

            int token;
            lock (_sync)
            {
                if (_disposed) return;

                DisposeTimerLocked();
                token = ++_generation;
                ResumeAtUtc = _utcNow() + duration;
                _timer = new System.Threading.Timer(OnTimerElapsed, token, duration, Timeout.InfiniteTimeSpan);
            }

            _pauseAction();
        }

        public void CancelPendingResume()
        {
            lock (_sync)
            {
                _generation++;
                ResumeAtUtc = null;
                DisposeTimerLocked();
            }
        }

        private void OnTimerElapsed(object state)
        {
            var token = (int)state;
            lock (_sync)
            {
                if (_disposed || token != _generation)
                {
                    return;
                }

                ResumeAtUtc = null;
                DisposeTimerLocked();
            }

            if (_uiSyncContext != null)
            {
                _uiSyncContext.Post(_ => _resumeAction(), null);
            }
            else
            {
                _resumeAction();
            }
        }

        private void DisposeTimerLocked()
        {
            if (_timer != null)
            {
                _timer.Dispose();
                _timer = null;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _generation++;
                ResumeAtUtc = null;
                DisposeTimerLocked();
            }
        }
    }
}
