// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationScheduling;

using System.Runtime.CompilerServices;

using Interface;

/// <summary>
/// Production implementation of <see cref="IAutomationWorkScheduler"/> using framework tasks and <see cref="TimeProvider"/>.
/// </summary>
internal sealed class ProductionAutomationWorkScheduler(TimeProvider timeProvider) : IAutomationWorkScheduler
{
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    /// <inheritdoc />
    public AutomationWorkHandle StartOwned(
        string stableWorkKey,
        Guid ownerId,
        Func<AutomationWorkHandle, CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var handle = new ProductionHandle(stableWorkKey, ownerId, cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            handle.SetCancelled();
            return handle;
        }

        handle.State = AutomationWorkState.Running;
        _ = RunVoidAsync(handle, work, cancellationToken);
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
        var handle = new ProductionHandle<TResult>(stableWorkKey, ownerId, cancellationToken);
        if (cancellationToken.IsCancellationRequested)
        {
            handle.SetCancelled();
            return handle;
        }

        handle.State = AutomationWorkState.Running;
        _ = RunResultAsync(handle, work, cancellationToken);
        return handle;
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable DeferTurnAsync(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested
            ? new AutomationWorkAwaitable(new CompletedAwaiter(cancellationToken))
            : new AutomationWorkAwaitable(new YieldAwaiterAdapter(cancellationToken));

    /// <inheritdoc />
    public AutomationWorkAwaitable DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay <= TimeSpan.Zero || cancellationToken.IsCancellationRequested)
        {
            return new AutomationWorkAwaitable(new CompletedAwaiter(cancellationToken));
        }

        return new AutomationWorkAwaitable(
            new TaskAwaiterAdapter(Task.Delay(delay, _timeProvider, cancellationToken)));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable JoinAsync(AutomationWorkHandle target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Completion.IsCompleted || cancellationToken.IsCancellationRequested)
        {
            return new AutomationWorkAwaitable(new TaskAwaiterAdapter(target.Completion.WaitAsync(cancellationToken)));
        }

        return new AutomationWorkAwaitable(new TaskAwaiterAdapter(target.Completion.WaitAsync(cancellationToken)));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable<TResult> JoinAsync<TResult>(
        AutomationWorkHandle<TResult> target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new AutomationWorkAwaitable<TResult>(
            new TaskAwaiterAdapter<TResult>(target.ResultTask.WaitAsync(cancellationToken)));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable JoinIgnoreFaultAsync(AutomationWorkHandle target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new AutomationWorkAwaitable(new TaskAwaiterAdapter(IgnoreFaultAsync(target.Completion, cancellationToken)));
    }

    /// <inheritdoc />
    public AutomationWorkAwaitable WhenAllAsync(IReadOnlyList<AutomationWorkHandle> targets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
        {
            return new AutomationWorkAwaitable(new CompletedAwaiter(cancellationToken));
        }

        var tasks = targets.Select(t => t.Completion).ToArray();
        return new AutomationWorkAwaitable(
            new TaskAwaiterAdapter(Task.WhenAll(tasks).WaitAsync(cancellationToken)));
    }

    private static async Task IgnoreFaultAsync(Task task, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            // Callers observing the target directly handle its fault; predecessor joins only wait for completion.
        }
    }

    private static async Task RunVoidAsync(
        ProductionHandle handle,
        Func<AutomationWorkHandle, CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        try
        {
            await work(handle, cancellationToken).ConfigureAwait(false);
            handle.SetSucceeded();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            handle.SetCancelled();
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            handle.SetFaulted(ex);
        }
    }

    private static async Task RunResultAsync<TResult>(
        ProductionHandle<TResult> handle,
        Func<AutomationWorkHandle, CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await work(handle, cancellationToken).ConfigureAwait(false);
            handle.SetSucceeded(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            handle.SetCancelled();
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            handle.SetFaulted(ex);
        }
    }

    private sealed class ProductionHandle(string stableWorkKey, Guid ownerId, CancellationToken cancellationToken)
        : AutomationWorkHandle(stableWorkKey, ownerId, cancellationToken)
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task Completion => _completion.Task;

        public void SetSucceeded()
        {
            State = AutomationWorkState.Terminal;
            _completion.TrySetResult();
        }

        public void SetCancelled()
        {
            IsCancelled = true;
            State = AutomationWorkState.Terminal;
            _completion.TrySetCanceled(CancellationToken);
        }

        public void SetFaulted(Exception exception)
        {
            Fault = exception;
            State = AutomationWorkState.Terminal;
            _completion.TrySetException(exception);
        }
    }

    private sealed class ProductionHandle<TResult>(string stableWorkKey, Guid ownerId, CancellationToken cancellationToken)
        : AutomationWorkHandle<TResult>(stableWorkKey, ownerId, cancellationToken)
    {
        private readonly TaskCompletionSource<TResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task Completion => _completion.Task;

        public override Task<TResult> ResultTask => _completion.Task;

        public override TResult GetResultValue() => _completion.Task.GetAwaiter().GetResult();

        public void SetSucceeded(TResult result)
        {
            State = AutomationWorkState.Terminal;
            _completion.TrySetResult(result);
        }

        public void SetCancelled()
        {
            IsCancelled = true;
            State = AutomationWorkState.Terminal;
            _completion.TrySetCanceled(CancellationToken);
        }

        public void SetFaulted(Exception exception)
        {
            Fault = exception;
            State = AutomationWorkState.Terminal;
            _completion.TrySetException(exception);
        }
    }

    private sealed class CompletedAwaiter(CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        public bool IsCompleted => true;

        public void OnCompleted(Action continuation) => continuation();

        public void GetResult() => cancellationToken.ThrowIfCancellationRequested();
    }

    private sealed class YieldAwaiterAdapter(CancellationToken cancellationToken) : IAutomationAwaiterImpl
    {
        private YieldAwaitable.YieldAwaiter _awaiter = Task.Yield().GetAwaiter();

        public bool IsCompleted => _awaiter.IsCompleted;

        public void OnCompleted(Action continuation) => _awaiter.UnsafeOnCompleted(continuation);

        public void GetResult()
        {
            _awaiter.GetResult();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private sealed class TaskAwaiterAdapter(Task task) : IAutomationAwaiterImpl
    {
        private readonly ConfiguredTaskAwaitable.ConfiguredTaskAwaiter _awaiter = task.ConfigureAwait(false).GetAwaiter();

        public bool IsCompleted => _awaiter.IsCompleted;

        public void OnCompleted(Action continuation) => _awaiter.UnsafeOnCompleted(continuation);

        public void GetResult() => _awaiter.GetResult();
    }

    private sealed class TaskAwaiterAdapter<TResult>(Task<TResult> task) : IAutomationAwaiterImpl<TResult>
    {
        private readonly ConfiguredTaskAwaitable<TResult>.ConfiguredTaskAwaiter _awaiter = task.ConfigureAwait(false).GetAwaiter();

        public bool IsCompleted => _awaiter.IsCompleted;

        public void OnCompleted(Action continuation) => _awaiter.UnsafeOnCompleted(continuation);

        public TResult GetResult() => _awaiter.GetResult();
    }
}
