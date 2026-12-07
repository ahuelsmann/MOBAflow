// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using System.Runtime.ExceptionServices;

using AutomationScheduling;

using Interface;

/// <summary>
/// Deterministic, single-pump scheduler used by the isolated automation testbench.
/// Drains ready work, explicit same-time continuations, and due timers at the current virtual instant
/// without advancing virtual time or letting <c>ConfigureAwait(false)</c> escape onto arbitrary threads.
/// </summary>
internal sealed class DeterministicAutomationWorkScheduler(VirtualAutomationClock clock) : IAutomationWorkScheduler
{
    private readonly Lock _sync = new();
    private readonly VirtualAutomationClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly List<IDeterministicHandle> _handles = [];
    private readonly Queue<(IDeterministicHandle Handle, Action Step)> _readyQueue = [];
    private readonly List<TimerEntry> _timers = [];
    private readonly Dictionary<IDeterministicHandle, List<WaiterEntry>> _waiters = [];
    private readonly AsyncLocal<IDeterministicHandle?> _currentHandle = new();
    private long _nextSequence;
    private Exception? _pumpException;
    private bool _cancelling;

    /// <summary>Gets whether any registered handle has not yet reached <see cref="AutomationWorkState.Terminal"/>.</summary>
    public bool HasPendingWork
    {
        get
        {
            lock (_sync)
            {
                return _handles.Any(h => !h.Owner.IsCompleted);
            }
        }
    }

    /// <summary>Gets the owner identifier of the currently executing owned work handle, if any.</summary>
    internal Guid? CurrentOwnerId => _currentHandle.Value?.Owner.OwnerId;

    /// <summary>Gets the stable work key of the currently executing owned work handle, if any.</summary>
    internal string? CurrentStableWorkKey => _currentHandle.Value?.Owner.StableWorkKey;

    /// <summary>Gets an opaque identity token for the currently executing owned work handle, if any.</summary>
    internal object? CurrentWorkToken => _currentHandle.Value;

    /// <summary>Gets the earliest scheduled future timer deadline, or <c>null</c> when no timer is pending.</summary>
    public DateTimeOffset? NextTimerDeadlineUtc
    {
        get
        {
            lock (_sync)
            {
                return _timers.Count == 0
                    ? null
                    : _timers.Min(static t => t.DeadlineUtc);
            }
        }
    }

    /// <inheritdoc />
    public AutomationWorkHandle StartOwned(
        string stableWorkKey,
        Guid ownerId,
        Func<AutomationWorkHandle, CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var handle = new VoidHandle(stableWorkKey, ownerId, cancellationToken);
        EnqueueHandleStart(handle, () => StartHandleRoot(handle, work));
        return handle;
    }

    /// <inheritdoc />
    public AutomationWorkHandle<TResult> StartOwned<TResult>(
        string stableWorkKey,
        Guid ownerId,
        Func<AutomationWorkHandle, CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var handle = new ResultHandle<TResult>(stableWorkKey, ownerId, cancellationToken);
        EnqueueHandleStart(handle, () => StartHandleRoot(handle, work));
        return handle;
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable DeferTurnAsync(CancellationToken cancellationToken) =>
        new(new DeferTurnAwaiter(this, cancellationToken));

    /// <inheritdoc />
    public AutomationWorkAwaitable DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        delay <= TimeSpan.Zero || cancellationToken.IsCancellationRequested
            ? new AutomationWorkAwaitable(new ImmediateAwaiter(cancellationToken))
            : new AutomationWorkAwaitable(new DelayAwaiter(this, delay, cancellationToken));

    /// <inheritdoc />
    public AutomationWorkAwaitable JoinAsync(AutomationWorkHandle target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new AutomationWorkAwaitable(new JoinVoidAwaiter(this, AsDeterministic(target), ignoreFault: false, cancellationToken));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable<TResult> JoinAsync<TResult>(
        AutomationWorkHandle<TResult> target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new AutomationWorkAwaitable<TResult>(new JoinResultAwaiter<TResult>(this, (ResultHandle<TResult>)AsDeterministic(target), cancellationToken));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable JoinIgnoreFaultAsync(AutomationWorkHandle target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new AutomationWorkAwaitable(new JoinVoidAwaiter(this, AsDeterministic(target), ignoreFault: true, cancellationToken));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable WhenAllAsync(IReadOnlyList<AutomationWorkHandle> targets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0 || cancellationToken.IsCancellationRequested || targets.All(t => t.IsCompleted))
        {
            return new AutomationWorkAwaitable(new WhenAllImmediateAwaiter(targets, cancellationToken));
        }

        return new AutomationWorkAwaitable(new WhenAllAwaiter(this, targets.Select(AsDeterministic).ToArray(), cancellationToken));
    }

    /// <summary>
    /// Drains all ready continuations, due timers, and terminal notifications at the current virtual instant
    /// without advancing <see cref="VirtualAutomationClock"/>.
    /// </summary>
    public Task DrainCurrentInstantAsync()
    {
        var previousSyncContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            while (true)
            {
                PromoteDueTimers();

                (IDeterministicHandle Handle, Action Step)? next = null;
                lock (_sync)
                {
                    if (_pumpException is not null)
                    {
                        var failure = _pumpException;
                        _pumpException = null;
                        ExceptionDispatchInfo.Throw(failure);
                    }

                    if (_readyQueue.Count > 0)
                    {
                        next = _readyQueue.Dequeue();
                    }
                }

                if (next is null)
                {
                    PromoteDueTimers();
                    lock (_sync)
                    {
                        if (_pumpException is not null)
                        {
                            var failure = _pumpException;
                            _pumpException = null;
                            ExceptionDispatchInfo.Throw(failure);
                        }

                        if (_readyQueue.Count > 0)
                        {
                            continue;
                        }

                        if (_timers.Count == 0 && _handles.Any(h => h.Owner.State is AutomationWorkState.WaitingChildren or AutomationWorkState.Running))
                        {
                            throw new InvalidOperationException(
                                "Automation scheduler detected waiting work or cycle with no pending future timer deadline.");
                        }
                    }

                    return Task.CompletedTask;
                }

                ExecuteStep(next.Value.Handle, next.Value.Step);
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSyncContext);
        }
    }

    /// <summary>
    /// Computes the next virtual instant in relative ticks from <see cref="VirtualAutomationClock.EpochUtc"/>
    /// across <paramref name="nextInputTicks"/> and any pending owned timers, or <c>null</c> when none remain.
    /// </summary>
    public long? GetNextInstantTicks(long? nextInputTicks)
    {
        long? nextTimerTicks;
        lock (_sync)
        {
            nextTimerTicks = _timers.Count == 0
                ? null
                : _timers.Min(static t => t.DeadlineUtc).UtcTicks - VirtualAutomationClock.EpochUtc.UtcTicks;
        }

        if (nextInputTicks is { } inputTick && nextTimerTicks is { } timerTick)
        {
            return Math.Min(inputTick, timerTick);
        }

        return nextInputTicks ?? nextTimerTicks;
    }

    /// <summary>
    /// Advances to <paramref name="targetTicks"/> and settles that single virtual instant completely:
    /// existing due work, explicit ordered inputs with immediately runnable descendants,
    /// and all remaining same-time microtasks before returning.
    /// </summary>
    public async Task ProcessInstantAsync(
        long targetTicks,
        Func<bool> shouldContinue,
        Func<long, bool> tryDeliverNextInputForTick)
    {
        ArgumentNullException.ThrowIfNull(shouldContinue);
        ArgumentNullException.ThrowIfNull(tryDeliverNextInputForTick);

        if (!shouldContinue())
        {
            return;
        }

        var targetUtc = VirtualAutomationClock.EpochUtc + TimeSpan.FromTicks(targetTicks);
        _clock.AdvanceTo(targetUtc);

        if (!shouldContinue())
        {
            return;
        }

        await DrainCurrentInstantAsync().ConfigureAwait(false);

        while (shouldContinue() && tryDeliverNextInputForTick(targetTicks))
        {
            await DrainCurrentInstantAsync().ConfigureAwait(false);
        }

        if (shouldContinue())
        {
            await DrainCurrentInstantAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Drains the current instant, advances virtual time to the earliest pending timer if any,
    /// and drains that next instant.
    /// </summary>
    public async Task<bool> AdvanceToNextInstantAsync()
    {
        await DrainCurrentInstantAsync().ConfigureAwait(false);

        DateTimeOffset? nextDeadline;
        lock (_sync)
        {
            nextDeadline = _timers.Count == 0 ? null : _timers.Min(static t => t.DeadlineUtc);
        }

        if (nextDeadline is null)
        {
            return false;
        }

        _clock.AdvanceTo(nextDeadline.Value);
        await DrainCurrentInstantAsync().ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Requests cancellation on all active owned handles, cancels pending timers,
    /// and drains cleanup continuations until every handle reaches <see cref="AutomationWorkState.Terminal"/>.
    /// </summary>
    public Task CancelAndDrainAsync()
    {
        IDeterministicHandle[] active;
        TimerEntry[] timersToCancel;
        lock (_sync)
        {
            _cancelling = true;
            active = _handles.Where(h => !h.Owner.IsCompleted).ToArray();
            timersToCancel = [.. _timers];
        }

        foreach (var handle in active)
        {
            handle.RequestCancel();
        }

        foreach (var timer in timersToCancel)
        {
            CancelTimer(timer);
        }

        return DrainCurrentInstantAsync();
    }

    private void EnqueueHandleStart(IDeterministicHandle handle, Action startAction)
    {
        lock (_sync)
        {
            _handles.Add(handle);
            _readyQueue.Enqueue((handle, startAction));
        }
    }

    private void StartHandleRoot(IDeterministicHandle handle, Func<AutomationWorkHandle, CancellationToken, Task> work)
    {
        var baseHandle = handle.Owner;
        if (handle.EffectiveToken.IsCancellationRequested)
        {
            CompleteCancelled(handle);
            return;
        }

        baseHandle.State = AutomationWorkState.Running;
        _currentHandle.Value = handle;
        Task rootTask;
        try
        {
            rootTask = work(baseHandle, handle.EffectiveToken);
        }
        catch (OperationCanceledException) when (handle.EffectiveToken.IsCancellationRequested)
        {
            _currentHandle.Value = null;
            CompleteCancelled(handle);
            return;
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            _currentHandle.Value = null;
            CompleteFaulted(handle, ex);
            return;
        }

        _currentHandle.Value = null;
        handle.Data.RootTask = rootTask;
        ObserveAfterPumpStep(handle);
    }

    private void ExecuteStep(IDeterministicHandle handle, Action step)
    {
        var baseHandle = handle.Owner;
        if (baseHandle.IsCompleted)
        {
            return;
        }

        baseHandle.State = AutomationWorkState.Running;
        baseHandle.TimerDeadlineUtc = null;
        _currentHandle.Value = handle;
        try
        {
            step();
        }
        finally
        {
            _currentHandle.Value = null;
        }

        if (handle.Data.RootTask is not null)
        {
            ObserveAfterPumpStep(handle);
        }
    }

    private void ObserveAfterPumpStep(IDeterministicHandle handle)
    {
        var baseHandle = handle.Owner;
        var rootTask = handle.Data.RootTask;
        if (rootTask is null || baseHandle.IsCompleted)
        {
            return;
        }

        if (rootTask.IsCompleted)
        {
            if (rootTask.IsCanceled
                || (rootTask.IsFaulted && rootTask.Exception?.InnerException is OperationCanceledException && handle.EffectiveToken.IsCancellationRequested))
            {
                CompleteCancelled(handle);
            }
            else if (rootTask.IsFaulted)
            {
                var ex = rootTask.Exception?.InnerException ?? rootTask.Exception!;
                CompleteFaulted(handle, ex);
            }
            else
            {
                CompleteSucceeded(handle);
            }

            return;
        }

        if (baseHandle.State == AutomationWorkState.Running)
        {
            var escapeFault = new InvalidOperationException(
                $"Automation work '{baseHandle.StableWorkKey}' suspended on an unowned Task outside IAutomationWorkScheduler at {_clock.GetUtcNow():O}.");
            CompleteFaulted(handle, escapeFault);
        }
    }

    private void CompleteSucceeded(IDeterministicHandle handle)
    {
        List<WaiterEntry>? waiters;
        lock (_sync)
        {
            if (handle.Owner.IsCompleted)
            {
                return;
            }

            handle.SetSucceeded();
            waiters = DetachWaitersLocked(handle);
        }

        WakeWaiters(waiters);
    }

    private void CompleteCancelled(IDeterministicHandle handle)
    {
        List<WaiterEntry>? waiters;
        lock (_sync)
        {
            if (handle.Owner.IsCompleted)
            {
                return;
            }

            handle.SetCancelled();
            waiters = DetachWaitersLocked(handle);
        }

        WakeWaiters(waiters);
    }

    private void CompleteFaulted(IDeterministicHandle handle, Exception exception)
    {
        List<WaiterEntry>? waiters;
        lock (_sync)
        {
            if (handle.Owner.IsCompleted)
            {
                return;
            }

            handle.SetFaulted(exception);
            if (!(_cancelling && exception is OperationCanceledException))
            {
                _pumpException ??= exception;
            }

            waiters = DetachWaitersLocked(handle);
        }

        WakeWaiters(waiters);
    }

    private List<WaiterEntry>? DetachWaitersLocked(IDeterministicHandle handle)
    {
        if (!_waiters.Remove(handle, out var waiters))
        {
            return null;
        }

        return waiters;
    }

    private void WakeWaiters(List<WaiterEntry>? waiters)
    {
        if (waiters is null)
        {
            return;
        }

        foreach (var waiter in waiters)
        {
            waiter.DisposeCancellation();
            var waitingOwner = waiter.WaitingHandle.Owner;
            lock (_sync)
            {
                waiter.WaitingHandle.Data.WaitingOn.Remove(waiter.TargetHandle);
                if (!waitingOwner.IsCompleted && waiter.WaitingHandle.Data.WaitingOn.Count == 0 && !waiter.Group.Resumed)
                {
                    waiter.Group.Resumed = true;
                    waitingOwner.State = AutomationWorkState.Ready;
                    _readyQueue.Enqueue((waiter.WaitingHandle, waiter.Continuation));
                }
            }
        }
    }

    private void PromoteDueTimers()
    {
        var now = _clock.GetUtcNow();
        List<TimerEntry>? due = null;
        lock (_sync)
        {
            for (var i = _timers.Count - 1; i >= 0; i--)
            {
                if (_timers[i].DeadlineUtc <= now)
                {
                    due ??= [];
                    due.Add(_timers[i]);
                    _timers.RemoveAt(i);
                }
            }

            if (due is null)
            {
                return;
            }

            due.Sort(static (left, right) =>
            {
                var timeCmp = left.DeadlineUtc.CompareTo(right.DeadlineUtc);
                return timeCmp != 0 ? timeCmp : left.Sequence.CompareTo(right.Sequence);
            });

            foreach (var timer in due)
            {
                timer.DisposeCancellation();
                var baseHandle = timer.Handle.Owner;
                if (!baseHandle.IsCompleted)
                {
                    baseHandle.State = AutomationWorkState.Ready;
                    baseHandle.TimerDeadlineUtc = null;
                    _readyQueue.Enqueue((timer.Handle, timer.Continuation));
                }
            }
        }
    }

    private void CancelTimer(TimerEntry timer)
    {
        lock (_sync)
        {
            if (!_timers.Remove(timer))
            {
                return;
            }

            timer.DisposeCancellation();
            var baseHandle = timer.Handle.Owner;
            if (!baseHandle.IsCompleted)
            {
                baseHandle.State = AutomationWorkState.Ready;
                baseHandle.TimerDeadlineUtc = null;
                _readyQueue.Enqueue((timer.Handle, timer.Continuation));
            }
        }
    }

    private IDeterministicHandle RequireCurrentHandle(string operationName) =>
        _currentHandle.Value ?? throw new InvalidOperationException(
            $"{operationName} must be awaited inside a handle launched via {nameof(DeterministicAutomationWorkScheduler)}.{nameof(StartOwned)}.");

    private void EnqueueDeferTurn(IDeterministicHandle handle, Action continuation)
    {
        lock (_sync)
        {
            handle.Owner.State = AutomationWorkState.Ready;
            _readyQueue.Enqueue((handle, continuation));
        }
    }

    private void ScheduleDelay(IDeterministicHandle handle, TimeSpan delay, Action continuation, CancellationToken ct)
    {
        var deadline = _clock.AddChecked(delay);
        lock (_sync)
        {
            if (ct.IsCancellationRequested)
            {
                handle.Owner.State = AutomationWorkState.Ready;
                _readyQueue.Enqueue((handle, continuation));
                return;
            }

            var sequence = _nextSequence++;
            var timer = new TimerEntry(deadline, sequence, handle, continuation);
            handle.Owner.State = AutomationWorkState.WaitingTimer;
            handle.Owner.TimerDeadlineUtc = deadline;
            _timers.Add(timer);

            if (ct.CanBeCanceled)
            {
                timer.Registration = ct.Register(static state =>
                {
                    var tuple = ((DeterministicAutomationWorkScheduler Scheduler, TimerEntry Timer))state!;
                    tuple.Scheduler.CancelTimer(tuple.Timer);
                }, (this, timer));
            }
        }
    }

    private void RegisterJoinWaiter(
        IDeterministicHandle waiter,
        IReadOnlyList<IDeterministicHandle> targets,
        Action continuation,
        CancellationToken ct)
    {
        lock (_sync)
        {
            var incomplete = targets.Where(t => !t.Owner.IsCompleted).ToList();
            if (incomplete.Count == 0 || ct.IsCancellationRequested)
            {
                waiter.Owner.State = AutomationWorkState.Ready;
                _readyQueue.Enqueue((waiter, continuation));
                return;
            }

            foreach (var target in incomplete)
            {
                if (WouldCreateCycleLocked(waiter, target))
                {
                    var cycleFault = new InvalidOperationException(
                        $"Waiting-child cycle detected between '{waiter.Owner.StableWorkKey}' and '{target.Owner.StableWorkKey}'.");
                    _pumpException ??= cycleFault;
                    waiter.Owner.State = AutomationWorkState.Ready;
                    _readyQueue.Enqueue((waiter, continuation));
                    return;
                }
            }

            var waiterBase = waiter.Owner;
            waiterBase.State = AutomationWorkState.WaitingChildren;
            var group = new JoinWaiterGroup();
            foreach (var target in incomplete)
            {
                if (group.Resumed)
                {
                    // Cancellation fired during registration (ct.Register runs inline when already cancelled).
                    break;
                }

                waiter.Data.WaitingOn.Add(target);
                if (!_waiters.TryGetValue(target, out var list))
                {
                    list = [];
                    _waiters.Add(target, list);
                }

                var entry = new WaiterEntry(waiter, target, continuation, group);
                group.Entries.Add(entry);
                list.Add(entry);
                if (ct.CanBeCanceled)
                {
                    entry.Registration = ct.Register(static state =>
                    {
                        var tuple = ((DeterministicAutomationWorkScheduler Scheduler, WaiterEntry Entry))state!;
                        tuple.Scheduler.CancelJoinWaiter(tuple.Entry);
                    }, (this, entry));
                }
            }
        }
    }

    private void CancelJoinWaiter(WaiterEntry entry)
    {
        lock (_sync)
        {
            var group = entry.Group;
            if (group.Resumed)
            {
                return;
            }

            // Resume each waiter at most once: detach every sibling registration of the same wait.
            group.Resumed = true;
            foreach (var sibling in group.Entries)
            {
                if (_waiters.TryGetValue(sibling.TargetHandle, out var list))
                {
                    list.Remove(sibling);
                    if (list.Count == 0)
                    {
                        _waiters.Remove(sibling.TargetHandle);
                    }
                }

                sibling.DisposeCancellation();
            }

            var waitingOwner = entry.WaitingHandle.Owner;
            entry.WaitingHandle.Data.WaitingOn.Clear();
            if (!waitingOwner.IsCompleted)
            {
                waitingOwner.State = AutomationWorkState.Ready;
                _readyQueue.Enqueue((entry.WaitingHandle, entry.Continuation));
            }
        }
    }

    private static bool WouldCreateCycleLocked(IDeterministicHandle waiter, IDeterministicHandle target)
    {
        if (ReferenceEquals(waiter, target))
        {
            return true;
        }

        var visited = new HashSet<IDeterministicHandle>();
        var stack = new Stack<IDeterministicHandle>();
        stack.Push(target);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (ReferenceEquals(current, waiter))
            {
                return true;
            }

            if (!visited.Add(current))
            {
                continue;
            }

            foreach (var next in current.Data.WaitingOn)
            {
                stack.Push(next);
            }
        }

        return false;
    }

    private static IDeterministicHandle AsDeterministic(AutomationWorkHandle handle) =>
        handle as IDeterministicHandle ?? throw new ArgumentException(
            $"Expected a handle created by {nameof(DeterministicAutomationWorkScheduler)}.",
            nameof(handle));

    private interface IDeterministicHandle
    {
        AutomationWorkHandle Owner { get; }
        DeterministicHandleData Data { get; }
        CancellationToken EffectiveToken { get; }
        void RequestCancel();
        void SetSucceeded();
        void SetCancelled();
        void SetFaulted(Exception exception);
    }

    private sealed class DeterministicHandleData(AutomationWorkHandle owner, CancellationToken callerToken)
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _internalCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);

        public HashSet<IDeterministicHandle> WaitingOn { get; } = [];
        public Task? RootTask { get; set; }
        public CancellationToken EffectiveToken => _internalCts.Token;
        public Task Completion => _completion.Task;

        public void RequestCancel()
        {
            if (!_internalCts.IsCancellationRequested)
            {
                _internalCts.Cancel();
            }
        }

        public void CompleteSucceeded()
        {
            owner.State = AutomationWorkState.Terminal;
            owner.TimerDeadlineUtc = null;
            WaitingOn.Clear();
            _completion.TrySetResult();
            _internalCts.Dispose();
        }

        public void CompleteCancelled()
        {
            owner.IsCancelled = true;
            owner.State = AutomationWorkState.Terminal;
            owner.TimerDeadlineUtc = null;
            WaitingOn.Clear();
            _completion.TrySetCanceled(EffectiveToken);
            _internalCts.Dispose();
        }

        public void CompleteFaulted(Exception exception)
        {
            owner.Fault = exception;
            owner.State = AutomationWorkState.Terminal;
            owner.TimerDeadlineUtc = null;
            WaitingOn.Clear();
            _completion.TrySetException(exception);
            _internalCts.Dispose();
        }
    }

    private sealed class VoidHandle : AutomationWorkHandle, IDeterministicHandle
    {
        public VoidHandle(string stableWorkKey, Guid ownerId, CancellationToken callerToken)
            : base(stableWorkKey, ownerId, callerToken)
        {
            Data = new DeterministicHandleData(this, callerToken);
        }

        public AutomationWorkHandle Owner => this;
        public DeterministicHandleData Data { get; }
        public CancellationToken EffectiveToken => Data.EffectiveToken;
        public override Task Completion => Data.Completion;

        public void RequestCancel() => Data.RequestCancel();
        public void SetSucceeded() => Data.CompleteSucceeded();
        public void SetCancelled() => Data.CompleteCancelled();
        public void SetFaulted(Exception exception) => Data.CompleteFaulted(exception);
    }

    private sealed class ResultHandle<TResult> : AutomationWorkHandle<TResult>, IDeterministicHandle
    {
        private readonly TaskCompletionSource<TResult> _resultCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TResult _result = default!;

        public ResultHandle(string stableWorkKey, Guid ownerId, CancellationToken callerToken)
            : base(stableWorkKey, ownerId, callerToken)
        {
            Data = new DeterministicHandleData(this, callerToken);
        }

        public AutomationWorkHandle Owner => this;
        public DeterministicHandleData Data { get; }
        public CancellationToken EffectiveToken => Data.EffectiveToken;
        public override Task Completion => _resultCompletion.Task;
        public override Task<TResult> ResultTask => _resultCompletion.Task;

        public override TResult GetResultValue()
        {
            if (IsCancelled)
            {
                throw new OperationCanceledException(EffectiveToken);
            }

            if (Fault is not null)
            {
                ExceptionDispatchInfo.Throw(Fault);
            }

            return _result;
        }

        public void RequestCancel() => Data.RequestCancel();

        public void SetSucceeded()
        {
            _result = ((Task<TResult>)Data.RootTask!).GetAwaiter().GetResult();
            Data.CompleteSucceeded();
            _resultCompletion.TrySetResult(_result);
        }

        public void SetCancelled()
        {
            Data.CompleteCancelled();
            _resultCompletion.TrySetCanceled(EffectiveToken);
        }

        public void SetFaulted(Exception exception)
        {
            Data.CompleteFaulted(exception);
            _resultCompletion.TrySetException(exception);
        }
    }

    private sealed class TimerEntry(DateTimeOffset deadlineUtc, long sequence, IDeterministicHandle handle, Action continuation)
    {
        public DateTimeOffset DeadlineUtc { get; } = deadlineUtc;
        public long Sequence { get; } = sequence;
        public IDeterministicHandle Handle { get; } = handle;
        public Action Continuation { get; } = continuation;
        public CancellationTokenRegistration Registration { get; set; }

        public void DisposeCancellation() => Registration.Dispose();
    }

    private sealed class JoinWaiterGroup
    {
        public List<WaiterEntry> Entries { get; } = [];
        public bool Resumed { get; set; }
    }

    private sealed class WaiterEntry(IDeterministicHandle waitingHandle, IDeterministicHandle targetHandle, Action continuation, JoinWaiterGroup group)
    {
        public JoinWaiterGroup Group { get; } = group;
        public IDeterministicHandle WaitingHandle { get; } = waitingHandle;
        public IDeterministicHandle TargetHandle { get; } = targetHandle;
        public Action Continuation { get; } = continuation;
        public CancellationTokenRegistration Registration { get; set; }

        public void DisposeCancellation() => Registration.Dispose();
    }

    private sealed class ImmediateAwaiter(CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        public bool IsCompleted => true;
        public void OnCompleted(Action continuation) => continuation();
        public void GetResult() => cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed class DeferTurnAwaiter(DeterministicAutomationWorkScheduler scheduler, CancellationToken cancellationToken)
        : IAutomationAwaiterImpl
    {
        public bool IsCompleted => cancellationToken.IsCancellationRequested;

        public void OnCompleted(Action continuation)
        {
            var current = scheduler.RequireCurrentHandle(nameof(DeferTurnAsync));
            scheduler.EnqueueDeferTurn(current, continuation);
        }

        public void GetResult() => cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed class DelayAwaiter(
        DeterministicAutomationWorkScheduler scheduler,
        TimeSpan delay,
        CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        public bool IsCompleted => cancellationToken.IsCancellationRequested;

        public void OnCompleted(Action continuation)
        {
            var current = scheduler.RequireCurrentHandle(nameof(DelayAsync));
            scheduler.ScheduleDelay(current, delay, continuation, cancellationToken);
        }

        public void GetResult() => cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed class JoinVoidAwaiter(
        DeterministicAutomationWorkScheduler scheduler,
        IDeterministicHandle target,
        bool ignoreFault,
        CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        public bool IsCompleted => target.Owner.IsCompleted || cancellationToken.IsCancellationRequested;

        public void OnCompleted(Action continuation)
        {
            var current = scheduler.RequireCurrentHandle(nameof(JoinAsync));
            scheduler.RegisterJoinWaiter(current, [target], continuation, cancellationToken);
        }

        public void GetResult()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ignoreFault)
            {
                return;
            }

            var owner = target.Owner;
            if (owner.IsCancelled)
            {
                throw new OperationCanceledException(target.EffectiveToken);
            }

            if (owner.Fault is not null)
            {
                ExceptionDispatchInfo.Throw(owner.Fault);
            }
        }
    }

    private sealed class JoinResultAwaiter<TResult>(
        DeterministicAutomationWorkScheduler scheduler,
        ResultHandle<TResult> target,
        CancellationToken cancellationToken) : IAutomationAwaiterImpl<TResult>
    {
        public bool IsCompleted => target.IsCompleted || cancellationToken.IsCancellationRequested;

        public void OnCompleted(Action continuation)
        {
            var current = scheduler.RequireCurrentHandle(nameof(JoinAsync));
            scheduler.RegisterJoinWaiter(current, [target], continuation, cancellationToken);
        }

        public TResult GetResult()
        {
            cancellationToken.ThrowIfCancellationRequested();
            return target.GetResultValue();
        }
    }

    private sealed class WhenAllImmediateAwaiter(
        IReadOnlyList<AutomationWorkHandle> targets,
        CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        public bool IsCompleted => true;
        public void OnCompleted(Action continuation) => continuation();

        public void GetResult()
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var target in targets)
            {
                if (target.IsCancelled)
                {
                    throw new OperationCanceledException(target.CancellationToken);
                }

                if (target.Fault is not null)
                {
                    ExceptionDispatchInfo.Throw(target.Fault);
                }
            }
        }
    }

    private sealed class WhenAllAwaiter(
        DeterministicAutomationWorkScheduler scheduler,
        IDeterministicHandle[] targets,
        CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        public bool IsCompleted => cancellationToken.IsCancellationRequested || targets.All(t => t.Owner.IsCompleted);

        public void OnCompleted(Action continuation)
        {
            var current = scheduler.RequireCurrentHandle(nameof(WhenAllAsync));
            scheduler.RegisterJoinWaiter(current, targets, continuation, cancellationToken);
        }

        public void GetResult()
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var target in targets)
            {
                var owner = target.Owner;
                if (owner.IsCancelled)
                {
                    throw new OperationCanceledException(target.EffectiveToken);
                }

                if (owner.Fault is not null)
                {
                    ExceptionDispatchInfo.Throw(owner.Fault);
                }
            }
        }
    }
}
