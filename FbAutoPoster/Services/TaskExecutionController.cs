using System;
using System.Threading;
using System.Threading.Tasks;

namespace FbAutoPoster.Services
{
    public sealed class TaskProgressSnapshot
    {
        public int Current { get; set; }
        public int Total { get; set; }
        public string Message { get; set; } = string.Empty;
        public bool IsIndeterminate { get; set; }
        public bool IsPaused { get; set; }
        public bool IsRunning { get; set; }

        public double Percent => Total > 0 ? Math.Clamp(Current * 100.0 / Total, 0, 100) : 0;
    }

    /// <summary>
    /// Bộ điều khiển tiến trình và trạng thái Tạm dừng / Tiếp tục cho các tác vụ tự động dài hơi.
    /// </summary>
    public sealed class TaskExecutionController
    {
        private readonly object _sync = new();
        private TaskCompletionSource<bool>? _pauseTcs;
        private bool _isPaused;
        private TaskProgressSnapshot _lastSnapshot = new();

        public event Action<TaskProgressSnapshot>? ProgressChanged;
        public event Action<bool>? PauseStateChanged;

        public bool IsPaused
        {
            get { lock (_sync) return _isPaused; }
        }

        public TaskProgressSnapshot LastSnapshot
        {
            get { lock (_sync) return _lastSnapshot; }
        }

        public void Pause()
        {
            TaskProgressSnapshot snap;
            lock (_sync)
            {
                if (_isPaused) return;
                _isPaused = true;
                _pauseTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                snap = new TaskProgressSnapshot
                {
                    Current = _lastSnapshot.Current,
                    Total = _lastSnapshot.Total,
                    Message = _lastSnapshot.Message,
                    IsIndeterminate = _lastSnapshot.IsIndeterminate,
                    IsRunning = _lastSnapshot.IsRunning,
                    IsPaused = true
                };
                _lastSnapshot = snap;
            }

            PauseStateChanged?.Invoke(true);
            ProgressChanged?.Invoke(snap);
        }

        public void Resume()
        {
            TaskCompletionSource<bool>? toRelease;
            TaskProgressSnapshot snap;
            lock (_sync)
            {
                if (!_isPaused) return;
                _isPaused = false;
                toRelease = _pauseTcs;
                _pauseTcs = null;
                snap = new TaskProgressSnapshot
                {
                    Current = _lastSnapshot.Current,
                    Total = _lastSnapshot.Total,
                    Message = _lastSnapshot.Message,
                    IsIndeterminate = _lastSnapshot.IsIndeterminate,
                    IsRunning = _lastSnapshot.IsRunning,
                    IsPaused = false
                };
                _lastSnapshot = snap;
            }

            toRelease?.TrySetResult(true);
            PauseStateChanged?.Invoke(false);
            ProgressChanged?.Invoke(snap);
        }

        public bool TogglePause()
        {
            if (IsPaused)
            {
                Resume();
                return false;
            }

            Pause();
            return true;
        }

        public void ReportProgress(int current, int total, string message, bool isIndeterminate = false, bool isRunning = true)
        {
            TaskProgressSnapshot snap;
            lock (_sync)
            {
                snap = new TaskProgressSnapshot
                {
                    Current = current,
                    Total = total,
                    Message = message,
                    IsIndeterminate = isIndeterminate,
                    IsRunning = isRunning,
                    IsPaused = _isPaused
                };
                _lastSnapshot = snap;
            }

            ProgressChanged?.Invoke(snap);
        }

        public async Task WaitIfPausedAsync(CancellationToken ct, Action<string>? log = null)
        {
            Task? waitTask = null;
            lock (_sync)
            {
                if (_isPaused && _pauseTcs != null)
                    waitTask = _pauseTcs.Task;
            }

            if (waitTask == null) return;

            log?.Invoke("⏸ Đã tạm dừng — bấm 'Tiếp tục' để chạy tiếp hoặc 'Dừng' để kết thúc.");
            using var reg = ct.Register(() =>
            {
                lock (_sync)
                {
                    _pauseTcs?.TrySetCanceled(ct);
                }
            });

            await waitTask;
            ct.ThrowIfCancellationRequested();
            log?.Invoke("▶ Đã tiếp tục chạy tác vụ.");
        }

        public async Task DelayAsync(int totalMs, CancellationToken ct, Action<string>? log = null)
        {
            int remaining = totalMs;
            while (remaining > 0)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(ct, log);
                int step = Math.Min(250, remaining);
                await Task.Delay(step, ct);
                remaining -= step;
            }
        }
    }
}
