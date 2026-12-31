using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FbAutoPoster.Models;
using Microsoft.Playwright;

namespace FbAutoPoster.Services
{
    public sealed class FacebookQueueSnapshot
    {
        public bool IsSharedSessionActive { get; init; }
        public PostingIdentity? ActiveIdentity { get; init; }
        public string? ExclusiveOwner { get; init; }
        public string? RunningFeatureLabel { get; init; }
        public string? RunningActionTitle { get; init; }
        public int QueuedCount { get; init; }
        public IReadOnlyList<string> ActiveFeatureLabels { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Bộ điều phối phiên Chrome Facebook dùng chung và hàng đợi tuần tự theo trọng số thời gian chờ
    /// cho 4 chức năng chạy đồng thời: Auto Poster, Đi dạo, Ghé thăm & Like, Đồng bộ theo tư cách.
    /// Nguyên tắc:
    /// - Chỉ mở 1 cửa sổ Chrome (fb_profile) dùng chung, không khởi chạy mới khi đang hoạt động.
    /// - Bắt buộc cùng 1 tư cách thực hiện (Cá nhân hoặc cùng 1 Fanpage); khác tư cách sẽ từ chối ngay.
    /// - Các hành động đơn vị xếp hàng tuần tự, chọn hành động kế tiếp theo mức sẵn sàng (ReadyAtUtc) và thời gian chờ.
    /// </summary>
    public sealed class FacebookSessionCoordinator
    {
        public static FacebookSessionCoordinator Shared { get; } = new();

        private sealed class QueuedAction
        {
            public Guid Id { get; } = Guid.NewGuid();
            public Guid LeaseId { get; init; }
            public string FeatureLabel { get; init; } = string.Empty;
            public string ActionTitle { get; init; } = string.Empty;
            public DateTimeOffset ReadyAtUtc { get; init; }
            public long Sequence { get; init; }
            public Func<IPage, CancellationToken, Task> ExecuteAsync { get; init; } = null!;
            public Action<string>? Log { get; init; }
            public Func<bool>? IsPausedProvider { get; init; }
            public CancellationToken CancellationToken { get; init; }
            public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public volatile bool Started;
        }

        private sealed class ExclusiveGuard : IDisposable
        {
            private readonly FacebookSessionCoordinator _owner;
            private readonly Guid _token;
            private int _disposed;

            public ExclusiveGuard(FacebookSessionCoordinator owner, Guid token)
            {
                _owner = owner;
                _token = token;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _owner.ReleaseExclusive(_token);
                }
            }
        }

        private readonly object _sync = new();
        private readonly Dictionary<Guid, string> _activeLeases = new();
        private readonly List<QueuedAction> _queue = new();
        private readonly SemaphoreSlim _signal = new(0, int.MaxValue);

        private PostingIdentity? _activeIdentity;
        private string _activeBrowserChannel = "chrome";
        private Guid? _exclusiveToken;
        private string? _exclusiveOwnerLabel;
        private QueuedAction? _runningAction;
        private long _nextSequence;
        private Task? _dispatcherTask;

        // Tài nguyên Playwright dùng chung — chỉ truy cập tuần tự bên trong dispatcher task
        private IPlaywright? _playwright;
        private IBrowserContext? _context;
        private IPage? _page;
        private bool _identityPrepared;
        private readonly FacebookPlaywrightService _browserHost = new();

        public event Action<FacebookQueueSnapshot>? StateChanged;

        private FacebookSessionCoordinator() { }

        public static bool AreSameIdentity(PostingIdentity? a, PostingIdentity? b)
        {
            if (a == null || b == null) return false;
            if (a.Type != b.Type) return false;

            if (a.Type == IdentityType.PersonalAccount)
                return true;

            if (!string.IsNullOrWhiteSpace(a.Id) && !string.IsNullOrWhiteSpace(b.Id) &&
                string.Equals(a.Id.Trim(), b.Id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string urlA = (a.ProfileUrl ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
            string urlB = (b.ProfileUrl ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(urlA) && !string.IsNullOrWhiteSpace(urlB) && urlA == urlB)
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(b.Name) &&
                   string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public FacebookQueueSnapshot GetSnapshot()
        {
            lock (_sync)
            {
                return BuildSnapshotLocked();
            }
        }

        public bool HasOtherActiveFeatures(Guid myLeaseId)
        {
            lock (_sync)
            {
                return _activeLeases.Keys.Any(k => k != myLeaseId);
            }
        }

        private FacebookQueueSnapshot BuildSnapshotLocked()
        {
            return new FacebookQueueSnapshot
            {
                IsSharedSessionActive = _activeLeases.Count > 0 || _runningAction != null,
                ActiveIdentity = _activeIdentity,
                ExclusiveOwner = _exclusiveOwnerLabel,
                RunningFeatureLabel = _runningAction?.FeatureLabel,
                RunningActionTitle = _runningAction?.ActionTitle,
                QueuedCount = _queue.Count,
                ActiveFeatureLabels = _activeLeases.Values.Distinct().ToList()
            };
        }

        private void NotifyStateChanged()
        {
            var snap = GetSnapshot();
            StateChanged?.Invoke(snap);
        }

        private void WakeDispatcher()
        {
            try { _signal.Release(); } catch (SemaphoreFullException) { }
        }

        /// <summary>
        /// Kiểm tra nhanh (không chiếm khóa) xem có được phép tham gia phiên Chrome dùng chung với tư cách này không.
        /// </summary>
        public bool ValidateCanJoin(string featureLabel, PostingIdentity? identity, out string errorMessage)
        {
            if (identity == null)
            {
                errorMessage = "Vui lòng chọn tư cách thực hiện (Tài khoản cá nhân hoặc Fanpage).";
                return false;
            }

            lock (_sync)
            {
                if (_exclusiveToken.HasValue)
                {
                    errorMessage = $"Hiện đang chạy '{_exclusiveOwnerLabel}'. Vui lòng đợi hoàn tất hoặc bấm Dừng trước khi chạy '{featureLabel}'.";
                    return false;
                }

                if (_activeLeases.Count > 0 || _runningAction != null)
                {
                    if (!AreSameIdentity(_activeIdentity, identity))
                    {
                        string runningNames = string.Join(", ", _activeLeases.Values.Distinct());
                        errorMessage =
                            $"Không được phép chạy song song khác tư cách!\n\n" +
                            $"• Phiên Chrome đang hoạt động với tư cách: {_activeIdentity!.DisplayName}\n" +
                            $"• Chức năng đang chạy: {(string.IsNullOrWhiteSpace(runningNames) ? "Phiên Facebook" : runningNames)}\n" +
                            $"• Bạn vừa chọn: {identity.DisplayName}\n\n" +
                            $"Vui lòng chọn đúng tư cách '{_activeIdentity.DisplayName}' để dùng chung Chrome, hoặc đợi phiên hiện tại kết thúc.";
                        return false;
                    }
                }
            }

            errorMessage = string.Empty;
            return true;
        }

        /// <summary>
        /// Kiểm tra nhanh (không chiếm khóa) xem có được phép chạy thao tác độc quyền không.
        /// </summary>
        public bool ValidateCanAcquireExclusive(string taskLabel, out string errorMessage)
        {
            lock (_sync)
            {
                if (_exclusiveToken.HasValue)
                {
                    errorMessage = $"Hiện đang chạy tác vụ '{_exclusiveOwnerLabel}'. Vui lòng chờ hoàn tất hoặc dừng trước khi chạy '{taskLabel}'.";
                    return false;
                }

                if (_activeLeases.Count > 0 || _runningAction != null)
                {
                    string activeFeatures = string.Join(", ", _activeLeases.Values.Distinct());
                    string idName = _activeIdentity?.DisplayName ?? "hiện tại";
                    errorMessage = $"Phiên Chrome Facebook đang chạy song song ({activeFeatures} — {idName}).\nKhông thể chạy '{taskLabel}' cùng lúc. Vui lòng đợi hoàn tất hoặc dừng các tác vụ đang chạy trước.";
                    return false;
                }
            }

            errorMessage = string.Empty;
            return true;
        }

        /// <summary>
        /// Xin quyền độc quyền cho các thao tác không chạy chung được (Đăng nhập, Đăng xuất, Đồng bộ tất cả tư cách, Unfollow, Rời nhóm).
        /// </summary>
        public bool TryAcquireExclusive(string taskLabel, [NotNullWhen(true)] out IDisposable? guard, out string errorMessage)
        {
            lock (_sync)
            {
                if (_exclusiveToken.HasValue)
                {
                    guard = null;
                    errorMessage = $"Hiện đang chạy tác vụ '{_exclusiveOwnerLabel}'. Vui lòng chờ hoàn tất hoặc dừng trước khi chạy '{taskLabel}'.";
                    return false;
                }

                if (_activeLeases.Count > 0 || _runningAction != null)
                {
                    string activeFeatures = string.Join(", ", _activeLeases.Values.Distinct());
                    string idName = _activeIdentity?.DisplayName ?? "hiện tại";
                    guard = null;
                    errorMessage = $"Phiên Chrome Facebook đang chạy song song ({activeFeatures} — {idName}).\nKhông thể chạy '{taskLabel}' cùng lúc. Vui lòng đợi hoàn tất hoặc dừng các tác vụ đang chạy trước.";
                    return false;
                }

                var token = Guid.NewGuid();
                _exclusiveToken = token;
                _exclusiveOwnerLabel = taskLabel;
                guard = new ExclusiveGuard(this, token);
                errorMessage = string.Empty;
            }

            NotifyStateChanged();
            return true;
        }

        private void ReleaseExclusive(Guid token)
        {
            lock (_sync)
            {
                if (_exclusiveToken == token)
                {
                    _exclusiveToken = null;
                    _exclusiveOwnerLabel = null;
                }
            }
            NotifyStateChanged();
        }

        /// <summary>
        /// Tham gia phiên Chrome Facebook dùng chung (Auto Poster, Đi dạo, Ghé thăm & Like, Đồng bộ theo tư cách).
        /// Nếu đã có phiên đang hoạt động thì bắt buộc phải CÙNG tư cách, nếu khác tư cách sẽ từ chối ngay.
        /// </summary>
        public bool TryJoinSharedSession(
            string featureLabel,
            PostingIdentity identity,
            string browserChannel,
            [NotNullWhen(true)] out FacebookSessionLease? lease,
            out string errorMessage)
        {
            if (identity == null)
            {
                lease = null;
                errorMessage = "Vui lòng chọn tư cách thực hiện (Tài khoản cá nhân hoặc Fanpage).";
                return false;
            }

            bool isReusingRunningSession = false;

            lock (_sync)
            {
                if (_exclusiveToken.HasValue)
                {
                    lease = null;
                    errorMessage = $"Hiện đang chạy '{_exclusiveOwnerLabel}'. Vui lòng đợi hoàn tất hoặc bấm Dừng trước khi chạy '{featureLabel}'.";
                    return false;
                }

                if (_activeLeases.Count > 0 || _runningAction != null)
                {
                    if (!AreSameIdentity(_activeIdentity, identity))
                    {
                        string runningNames = string.Join(", ", _activeLeases.Values.Distinct());
                        lease = null;
                        errorMessage =
                            $"Không được phép chạy song song khác tư cách!\n\n" +
                            $"• Phiên Chrome đang hoạt động với tư cách: {_activeIdentity!.DisplayName}\n" +
                            $"• Chức năng đang chạy: {(string.IsNullOrWhiteSpace(runningNames) ? "Phiên Facebook" : runningNames)}\n" +
                            $"• Bạn vừa chọn: {identity.DisplayName}\n\n" +
                            $"Vui lòng chọn đúng tư cách '{_activeIdentity.DisplayName}' để dùng chung Chrome, hoặc đợi phiên hiện tại kết thúc.";
                        return false;
                    }

                    isReusingRunningSession = true;
                }
                else
                {
                    _activeIdentity = identity;
                    _activeBrowserChannel = string.IsNullOrWhiteSpace(browserChannel) ? "chrome" : browserChannel;
                    _identityPrepared = false;
                }

                Guid leaseId = Guid.NewGuid();
                _activeLeases[leaseId] = featureLabel;
                lease = new FacebookSessionLease(this, leaseId, featureLabel, identity, isReusingRunningSession);
                errorMessage = string.Empty;

                if (_dispatcherTask == null || _dispatcherTask.IsCompleted)
                {
                    _dispatcherTask = Task.Run(RunDispatcherLoopAsync);
                }
            }

            WakeDispatcher();
            NotifyStateChanged();
            return true;
        }

        internal void SignalPauseStateChanged()
        {
            WakeDispatcher();
            NotifyStateChanged();
        }

        internal async Task EnqueueAndWaitAsync(
            Guid leaseId,
            string featureLabel,
            string actionTitle,
            TimeSpan waitBeforeReady,
            Func<IPage, CancellationToken, Task> executeAsync,
            Action<string>? log,
            Action<string>? waitingStatusCallback,
            TaskExecutionController? controller,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            DateTimeOffset readyAt = DateTimeOffset.UtcNow + (waitBeforeReady > TimeSpan.Zero ? waitBeforeReady : TimeSpan.Zero);
            var item = new QueuedAction
            {
                LeaseId = leaseId,
                FeatureLabel = featureLabel,
                ActionTitle = actionTitle,
                ReadyAtUtc = readyAt,
                Sequence = Interlocked.Increment(ref _nextSequence),
                ExecuteAsync = executeAsync,
                Log = log,
                IsPausedProvider = controller != null ? () => controller.IsPaused : null,
                CancellationToken = ct
            };

            bool hadOtherActivity;
            int initialPos;
            string? currentRunner;
            lock (_sync)
            {
                if (!_activeLeases.ContainsKey(leaseId))
                    throw new OperationCanceledException("Phiên hàng đợi đã kết thúc.");

                _queue.Add(item);
                hadOtherActivity = _runningAction != null || _queue.Count > 1;
                initialPos = ComputeQueuePositionLocked(item.Id);
                currentRunner = _runningAction?.FeatureLabel;
            }

            void OnPauseChanged(bool paused)
            {
                if (!paused) WakeDispatcher();
            }

            if (controller != null)
                controller.PauseStateChanged += OnPauseChanged;

            using var cancelReg = ct.Register(() =>
            {
                bool removed = false;
                lock (_sync)
                {
                    removed = _queue.Remove(item);
                }
                if (removed)
                {
                    item.Completion.TrySetCanceled(ct);
                    WakeDispatcher();
                    NotifyStateChanged();
                }
            });

            if (hadOtherActivity)
            {
                string waitHint = waitBeforeReady.TotalSeconds >= 1
                    ? $"sẵn sàng sau {(int)Math.Ceiling(waitBeforeReady.TotalSeconds)}s"
                    : "sẵn sàng ngay";
                log?.Invoke($"⏳ [{featureLabel}] Đã vào hàng đợi (#{initialPos}, {waitHint}) — Chrome đang bận: {currentRunner ?? "tác vụ khác"}.");
            }

            WakeDispatcher();
            NotifyStateChanged();

            try
            {
                // Cập nhật trạng thái chờ trực tiếp mỗi giây trong lúc nằm trong hàng đợi (chưa tới lượt chạy)
                while (!item.Started && !item.Completion.Task.IsCompleted)
                {
                    ct.ThrowIfCancellationRequested();

                    if (waitingStatusCallback != null)
                    {
                        bool pausedNow = controller?.IsPaused == true;
                        int pos;
                        string? runner;
                        lock (_sync)
                        {
                            pos = ComputeQueuePositionLocked(item.Id);
                            runner = _runningAction != null
                                ? $"{_runningAction.FeatureLabel}"
                                : null;
                        }

                        if (!item.Started && !item.Completion.Task.IsCompleted)
                        {
                            if (pausedNow)
                            {
                                waitingStatusCallback($"⏸ Đang tạm dừng (tạm nhường hàng đợi cho chức năng khác)...");
                            }
                            else
                            {
                                int remainSec = (int)Math.Ceiling((item.ReadyAtUtc - DateTimeOffset.UtcNow).TotalSeconds);
                                if (remainSec > 0)
                                {
                                    string busySuffix = !string.IsNullOrEmpty(runner) ? $" • Chrome đang chạy: {runner}" : string.Empty;
                                    string remainStr = remainSec >= 60 ? $"{remainSec / 60}p {remainSec % 60:D2}s" : $"{remainSec}s";
                                    waitingStatusCallback($"⏳ Chờ {remainStr} (vị trí #{pos}){busySuffix}");
                                }
                                else
                                {
                                    string busySuffix = !string.IsNullOrEmpty(runner) ? $" • Đang chạy: {runner}" : string.Empty;
                                    waitingStatusCallback($"⏳ Đang xếp hàng (vị trí #{pos}){busySuffix}");
                                }
                            }
                        }
                    }

                    var completed = await Task.WhenAny(item.Completion.Task, Task.Delay(500, ct));
                    if (completed == item.Completion.Task)
                        break;
                }

                await item.Completion.Task;
            }
            finally
            {
                if (controller != null)
                    controller.PauseStateChanged -= OnPauseChanged;
            }
        }

        private int ComputeQueuePositionLocked(Guid actionId)
        {
            var ordered = _queue
                .Where(q => !q.CancellationToken.IsCancellationRequested && !(q.IsPausedProvider?.Invoke() ?? false))
                .OrderBy(q => q.ReadyAtUtc)
                .ThenBy(q => q.Sequence)
                .ToList();

            int idx = ordered.FindIndex(x => x.Id == actionId);
            return idx >= 0 ? idx + 1 : _queue.Count;
        }

        internal async ValueTask ReleaseLeaseAsync(Guid leaseId)
        {
            Task? waitDispatcher = null;
            lock (_sync)
            {
                _activeLeases.Remove(leaseId);

                // Hủy các mục đang chờ trong hàng đợi thuộc lease này (không ảnh hưởng lease khác)
                for (int i = _queue.Count - 1; i >= 0; i--)
                {
                    if (_queue[i].LeaseId == leaseId)
                    {
                        var removed = _queue[i];
                        _queue.RemoveAt(i);
                        removed.Completion.TrySetCanceled();
                    }
                }

                if (_activeLeases.Count == 0 && _queue.Count == 0 && _dispatcherTask != null)
                {
                    waitDispatcher = _dispatcherTask;
                }
            }

            WakeDispatcher();
            NotifyStateChanged();

            if (waitDispatcher != null)
            {
                try { await waitDispatcher; } catch { }
            }
        }

        private async Task RunDispatcherLoopAsync()
        {
            try
            {
                while (true)
                {
                    QueuedAction? next = null;
                    int waitMs = -1;
                    bool shouldExit = false;

                    lock (_sync)
                    {
                        // Dọn các mục đã bị hủy
                        for (int i = _queue.Count - 1; i >= 0; i--)
                        {
                            if (_queue[i].CancellationToken.IsCancellationRequested)
                            {
                                var cancelled = _queue[i];
                                _queue.RemoveAt(i);
                                cancelled.Completion.TrySetCanceled(cancelled.CancellationToken);
                            }
                        }

                        var now = DateTimeOffset.UtcNow;
                        var candidates = _queue
                            .Where(q => !(q.IsPausedProvider?.Invoke() ?? false))
                            .ToList();

                        // Ưu tiên 1: Các hành động ĐÃ SẴN SÀNG (ReadyAtUtc <= now), sắp xếp theo trọng số thời gian chờ (ReadyAtUtc nhỏ nhất = đã chờ lâu nhất)
                        var ready = candidates
                            .Where(q => q.ReadyAtUtc <= now)
                            .OrderBy(q => q.ReadyAtUtc)
                            .ThenBy(q => q.Sequence)
                            .FirstOrDefault();

                        if (ready != null)
                        {
                            _queue.Remove(ready);
                            ready.Started = true;
                            _runningAction = ready;
                            next = ready;
                        }
                        else if (_activeLeases.Count == 0 && _queue.Count == 0)
                        {
                            shouldExit = true;
                        }
                        else if (candidates.Count > 0)
                        {
                            // Chưa có hành động nào sẵn sàng -> chờ đến mốc ReadyAtUtc sớm nhất (vẫn thức dậy ngay nếu có mục mới sẵn sàng)
                            var soonest = candidates.Min(q => q.ReadyAtUtc);
                            double ms = (soonest - now).TotalMilliseconds;
                            waitMs = Math.Clamp((int)Math.Ceiling(ms), 50, 1000);
                        }
                        else
                        {
                            // Có lease đang hoạt động (vd đang Tạm dừng hoặc đang chuẩn bị đẩy lượt kế) -> chờ tín hiệu
                            waitMs = 500;
                        }
                    }

                    if (shouldExit)
                    {
                        await CloseSharedBrowserAsync();
                        bool reallyDone;
                        lock (_sync)
                        {
                            if (_activeLeases.Count == 0 && _queue.Count == 0)
                            {
                                _activeIdentity = null;
                                _identityPrepared = false;
                                _dispatcherTask = null;
                                reallyDone = true;
                            }
                            else
                            {
                                reallyDone = false;
                            }
                        }

                        if (reallyDone)
                            break;
                        continue;
                    }

                    if (next == null)
                    {
                        await _signal.WaitAsync(waitMs);
                        continue;
                    }

                    NotifyStateChanged();

                    try
                    {
                        var page = await EnsureSharedPageReadyAsync(next.Log, next.CancellationToken);
                        await next.ExecuteAsync(page, next.CancellationToken);
                        next.Completion.TrySetResult(true);
                    }
                    catch (OperationCanceledException oce)
                    {
                        next.Completion.TrySetCanceled(oce.CancellationToken);
                    }
                    catch (Exception ex)
                    {
                        // Nếu cửa sổ Chrome bị người dùng tự đóng tay giữa chừng -> reset handle để lượt sau (nếu có) tự mở lại
                        if (ex.Message.Contains("Target page, context or browser has been closed", StringComparison.OrdinalIgnoreCase) ||
                            ex.Message.Contains("Target closed", StringComparison.OrdinalIgnoreCase))
                        {
                            await CloseSharedBrowserAsync();
                        }
                        next.Completion.TrySetException(ex);
                    }
                    finally
                    {
                        lock (_sync)
                        {
                            _runningAction = null;
                        }
                        NotifyStateChanged();
                    }
                }
            }
            finally
            {
                await CloseSharedBrowserAsync();
                lock (_sync)
                {
                    if (_activeLeases.Count == 0 && _queue.Count == 0)
                    {
                        _activeIdentity = null;
                        _identityPrepared = false;
                        _dispatcherTask = null;
                    }
                }
                NotifyStateChanged();
            }
        }

        private async Task<IPage> EnsureSharedPageReadyAsync(Action<string>? log, CancellationToken ct)
        {
            // Kiểm tra xem cửa sổ trình duyệt đang dùng chung còn sống không
            if (_context != null)
            {
                try
                {
                    if (_page != null && !_page.IsClosed)
                    {
                        if (_identityPrepared)
                            return _page;
                    }
                    else
                    {
                        var alive = _context.Pages.FirstOrDefault(p => !p.IsClosed);
                        if (alive != null)
                        {
                            _page = alive;
                            if (_identityPrepared)
                                return _page;
                        }
                        else
                        {
                            await CloseSharedBrowserAsync();
                        }
                    }
                }
                catch
                {
                    await CloseSharedBrowserAsync();
                }
            }

            PostingIdentity targetIdentity;
            string channel;
            lock (_sync)
            {
                targetIdentity = _activeIdentity ?? throw new InvalidOperationException("Chưa xác định tư cách cho phiên Chrome dùng chung.");
                channel = _activeBrowserChannel;
            }

            if (_context == null)
            {
                Action<string> safeLog = log ?? (_ => { });
                _playwright = await Playwright.CreateAsync();
                _context = await _browserHost.LaunchSharedPersistentBrowserAsync(_playwright, channel, safeLog);
                _page = _context.Pages.Count > 0 ? _context.Pages[0] : await _context.NewPageAsync();
                _identityPrepared = false;
            }

            if (!_identityPrepared && _page != null)
            {
                Action<string> safeLog = log ?? (_ => { });
                await _browserHost.PrepareSharedFacebookSessionAsync(_page, targetIdentity, safeLog, ct);
                _identityPrepared = true;
            }

            return _page!;
        }

        private async Task CloseSharedBrowserAsync()
        {
            if (_context != null)
            {
                try { await _context.DisposeAsync(); } catch { }
                _context = null;
            }

            _page = null;
            _identityPrepared = false;

            if (_playwright != null)
            {
                try { _playwright.Dispose(); } catch { }
                _playwright = null;
            }
        }
    }

    /// <summary>
    /// Quyền sử dụng phiên Chrome Facebook dùng chung cho một chức năng đang chạy.
    /// Khi tất cả lease được giải phóng, bộ điều phối mới tự đóng cửa sổ Chrome.
    /// </summary>
    public sealed class FacebookSessionLease : IAsyncDisposable
    {
        private readonly FacebookSessionCoordinator _coordinator;
        private int _disposed;

        public Guid LeaseId { get; }
        public string FeatureLabel { get; }
        public PostingIdentity Identity { get; }
        public bool IsReusingRunningBrowser { get; }

        internal FacebookSessionLease(
            FacebookSessionCoordinator coordinator,
            Guid leaseId,
            string featureLabel,
            PostingIdentity identity,
            bool isReusingRunningBrowser)
        {
            _coordinator = coordinator;
            LeaseId = leaseId;
            FeatureLabel = featureLabel;
            Identity = identity;
            IsReusingRunningBrowser = isReusingRunningBrowser;
        }

        public bool HasOtherActiveFeatures => _coordinator.HasOtherActiveFeatures(LeaseId);

        public Task EnqueueAndWaitAsync(
            string actionTitle,
            TimeSpan waitBeforeReady,
            Func<IPage, CancellationToken, Task> executeAsync,
            Action<string>? log,
            Action<string>? waitingStatusCallback,
            TaskExecutionController? controller,
            CancellationToken ct)
            => _coordinator.EnqueueAndWaitAsync(
                LeaseId,
                FeatureLabel,
                actionTitle,
                waitBeforeReady,
                executeAsync,
                log,
                waitingStatusCallback,
                controller,
                ct);

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                return _coordinator.ReleaseLeaseAsync(LeaseId);
            }
            return ValueTask.CompletedTask;
        }
    }
}
