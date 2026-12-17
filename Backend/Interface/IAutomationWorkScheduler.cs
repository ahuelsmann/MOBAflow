// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Test")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Backend.MutationTests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Common.MutationTests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SharedUI.MutationTests")]

namespace Moba.Backend.Interface;

using System.Runtime.CompilerServices;

using Service.AutomationScheduling;

/// <summary>
/// Scheduler-native awaitable abstraction used by automation consumers so deferred launches,
/// delays, and owned child joins resume explicitly without escaping via <c>ConfigureAwait(false)</c>.
/// </summary>
internal interface IAutomationAwaiterImpl
{
    bool IsCompleted { get; }

    void OnCompleted(Action continuation);

    void GetResult();
}

/// <summary>
/// Typed scheduler-native awaiter implementation producing <typeparamref name="TResult"/>.
/// </summary>
internal interface IAutomationAwaiterImpl<out TResult>
{
    bool IsCompleted { get; }

    void OnCompleted(Action continuation);

    TResult GetResult();
}

/// <summary>Custom awaitable for void scheduler operations.</summary>
internal readonly struct AutomationWorkAwaitable(IAutomationAwaiterImpl impl)
{
    private readonly IAutomationAwaiterImpl _impl = impl;

    public Awaiter GetAwaiter() => new(_impl);

    internal readonly struct Awaiter(IAutomationAwaiterImpl impl) : ICriticalNotifyCompletion
    {
        public bool IsCompleted => impl.IsCompleted;

        public void OnCompleted(Action continuation) => impl.OnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation) => impl.OnCompleted(continuation);

        public void GetResult() => impl.GetResult();
    }
}

/// <summary>Custom awaitable for typed scheduler operations.</summary>
internal readonly struct AutomationWorkAwaitable<TResult>(IAutomationAwaiterImpl<TResult> impl)
{
    private readonly IAutomationAwaiterImpl<TResult> _impl = impl;

    public Awaiter GetAwaiter() => new(_impl);

    internal readonly struct Awaiter(IAutomationAwaiterImpl<TResult> impl) : ICriticalNotifyCompletion
    {
        public bool IsCompleted => impl.IsCompleted;

        public void OnCompleted(Action continuation) => impl.OnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation) => impl.OnCompleted(continuation);

        public TResult GetResult() => impl.GetResult();
    }
}

/// <summary>
/// Owned work scheduling contract shared by production automation and the deterministic testbench.
/// </summary>
internal interface IAutomationWorkScheduler
{
    /// <summary>
    /// Registers an owned void work item before dispatch and schedules its execution.
    /// </summary>
    AutomationWorkHandle StartOwned(
        string stableWorkKey,
        Guid ownerId,
        Func<AutomationWorkHandle, CancellationToken, Task> work,
        CancellationToken cancellationToken);

    /// <summary>
    /// Registers an owned work item returning <typeparamref name="TResult"/> before dispatch and schedules its execution.
    /// </summary>
    AutomationWorkHandle<TResult> StartOwned<TResult>(
        string stableWorkKey,
        Guid ownerId,
        Func<AutomationWorkHandle, CancellationToken, Task<TResult>> work,
        CancellationToken cancellationToken);

    /// <summary>Yields the current execution turn onto the scheduler without advancing virtual time.</summary>
    AutomationWorkAwaitable DeferTurnAsync(CancellationToken cancellationToken);

    /// <summary>Delays execution by <paramref name="delay"/> on the scheduler's clock.</summary>
    AutomationWorkAwaitable DelayAsync(TimeSpan delay, CancellationToken cancellationToken);

    /// <summary>Awaits completion of <paramref name="target"/> and propagates its fault or cancellation.</summary>
    AutomationWorkAwaitable JoinAsync(AutomationWorkHandle target, CancellationToken cancellationToken);

    /// <summary>Awaits completion of <paramref name="target"/> and returns its result.</summary>
    AutomationWorkAwaitable<TResult> JoinAsync<TResult>(AutomationWorkHandle<TResult> target, CancellationToken cancellationToken);

    /// <summary>Awaits completion of <paramref name="target"/> without rethrowing target faults (predecessor FIFO seam).</summary>
    AutomationWorkAwaitable JoinIgnoreFaultAsync(AutomationWorkHandle target, CancellationToken cancellationToken);

    /// <summary>Awaits completion of all <paramref name="targets"/> in registration order.</summary>
    AutomationWorkAwaitable WhenAllAsync(IReadOnlyList<AutomationWorkHandle> targets, CancellationToken cancellationToken);
}
