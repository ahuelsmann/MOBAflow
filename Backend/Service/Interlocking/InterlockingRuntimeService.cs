// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.Interlocking;

using Common.Events;
using Domain;
using Events;
using Interface;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

/// <summary>
/// Projects ordered observations and sends direct turnout commands without resource ownership.
/// </summary>
public sealed class InterlockingRuntimeService : IInterlockingRuntime
{
    private static readonly TimeSpan TurnoutConfirmationTimeout = TimeSpan.FromSeconds(5);

    private readonly object _stateSync = new();
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly IZ21 _z21;
    private readonly IEventBus _eventBus;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<InterlockingRuntimeService> _logger;
    private readonly Channel<RuntimeWorkItem> _workItems;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly List<Guid> _subscriptionIds = [];
    private readonly Task _consumerTask;
    private readonly Dictionary<int, bool> _feedbackStates = [];
    private readonly Dictionary<int, bool> _feedbackZ21Backed = [];
    private readonly Dictionary<int, long> _feedbackConnectionEpochs = [];
    private readonly HashSet<Guid> _processedObservations = [];
    private readonly HashSet<(int InPort, Guid IdentityId, bool IsActive, bool IsInvalidated)> _processedFeedbackObservations = [];

    private InterlockingDefinition? _definition;
    private Guid? _activeProjectId;
    private long? _activeActivationRevision;
    private long? _latestZ21ConnectionEpoch;
    private SemanticTurnoutRuntimeCoordinator? _coordinator;
    private List<TurnoutInfoChangedEvent>? _deferredTurnoutObservations;
    private CancellationTokenSource _projectCancellation = new();
    private ITimer? _expiryTimer;
    private long? _armedDeadline;
    private InterlockingRuntimeState _current = InterlockingRuntimeState.Empty;
    private bool _isSynchronized;
    private int _disposeStarted;

    public InterlockingRuntimeService(
        IZ21 z21,
        IEventBus eventBus,
        TimeProvider timeProvider,
        ILogger<InterlockingRuntimeService> logger)
    {
        ArgumentNullException.ThrowIfNull(z21);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _z21 = z21;
        _eventBus = eventBus;
        _timeProvider = timeProvider;
        _logger = logger;
        _workItems = Channel.CreateUnbounded<RuntimeWorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
        _consumerTask = ConsumeAsync();
        _subscriptionIds.Add(_eventBus.Subscribe<FeedbackStateChangedEvent>(OnFeedbackStateChanged));
        _subscriptionIds.Add(_eventBus.Subscribe<TurnoutInfoChangedEvent>(OnTurnoutInfoChanged));
        _subscriptionIds.Add(_eventBus.Subscribe<Z21ConnectionEstablishedEvent>(e => Enqueue(token => MarkConnectedCoreAsync(e, token))));
        _subscriptionIds.Add(_eventBus.Subscribe<Z21ConnectionLostEvent>(e => Enqueue(token => MarkDisconnectedCoreAsync(e, token))));
    }

    public InterlockingRuntimeState Current
    {
        get { lock (_stateSync) return _current; }
    }

    public bool IsSynchronized
    {
        get { lock (_stateSync) return _isSynchronized; }
    }

    public Task ActivateAsync(InterlockingDefinition definition, CancellationToken cancellationToken = default) =>
        ActivateAsyncCore(definition, projectId: null, activationRevision: null, cancellationToken);

    public Task ActivateAsync(InterlockingDefinition definition, Guid projectId, CancellationToken cancellationToken = default) =>
        ActivateAsyncCore(definition, projectId, activationRevision: null, cancellationToken);

    internal Task ActivateAsync(
        InterlockingDefinition definition,
        Guid projectId,
        long activationRevision,
        CancellationToken cancellationToken = default) =>
        ActivateAsyncCore(definition, projectId, activationRevision, cancellationToken);

    private async Task ActivateAsyncCore(
        InterlockingDefinition definition,
        Guid? projectId,
        long? activationRevision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var coordinator = new SemanticTurnoutRuntimeCoordinator(
            definition,
            new SemanticTurnoutCommandService(definition, new Z21TurnoutEffectGateway(_z21)),
            _timeProvider,
            TurnoutConfirmationTimeout);
        var previousCancellation = await QueueAndWaitAsync(_ =>
        {
            CancellationTokenSource previous;
            lock (_stateSync)
            {
                previous = _projectCancellation;
                _projectCancellation = new CancellationTokenSource();
                _definition = definition;
                _activeProjectId = projectId;
                _activeActivationRevision = activationRevision;
                _coordinator = coordinator;
                RearmExpiryTimerLocked();
                _deferredTurnoutObservations = null;
                _feedbackStates.Clear();
                _feedbackZ21Backed.Clear();
                _feedbackConnectionEpochs.Clear();
                _processedObservations.Clear();
                _processedFeedbackObservations.Clear();
                _isSynchronized = false;
                _current = InterlockingRuntimeState.Create(
                    _current.Revision + 1,
                    ProjectTurnouts(coordinator),
                    definition.Blocks.Select(block => new BlockRuntimeState(block.Id, BlockOccupancy.Unknown)),
                    definition.Signals.Select(signal => new SignalRuntimeState(signal.Id, null)),
                    []);
            }
            PublishSnapshot(Guid.NewGuid(), "interlocking.activated");
            return previous;
        }, cancellationToken).ConfigureAwait(false);
        await previousCancellation.CancelAsync().ConfigureAwait(false);
        previousCancellation.Dispose();
    }

    public Task SynchronizeAsync(CancellationToken cancellationToken = default) =>
        QueueAndWaitAsync(SynchronizeCoreAsync, cancellationToken);

    public async Task<TurnoutCoordinatorResult> SetTurnoutAsync(
        Guid turnoutId,
        TurnoutPosition position,
        Guid correlationId,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await WhenIdleAsync(cancellationToken).ConfigureAwait(false);
        SemanticTurnoutRuntimeCoordinator? coordinator;
        CancellationTokenSource operationCancellation;
        lock (_stateSync)
        {
            ThrowIfDisposed();
            coordinator = _coordinator;
            operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _disposeCancellation.Token, _projectCancellation.Token);
        }
        using (operationCancellation)
        {
            await _commandGate.WaitAsync(operationCancellation.Token).ConfigureAwait(false);
            try
            {
                if (coordinator == null)
                    return Rejected("interlocking.inactive", "No operational definition is active.", correlationId);
                var execution = await QueueAndWaitAsync<Task<TurnoutRuntimeTransition?>>(
                    _ => BeginTurnoutDispatchAsync(coordinator, turnoutId, position, correlationId, operationCancellation.Token),
                    operationCancellation.Token).ConfigureAwait(false);
                var transition = await execution.ConfigureAwait(false);
                if (transition == null)
                    return ProjectChanged(correlationId);
                if (Volatile.Read(ref _disposeStarted) != 0)
                    return Rejected("turnout.shutdown", "The operational runtime is shutting down.", correlationId);
                return await QueueAndWaitAsync(
                    _ => CompleteTurnoutDispatch(coordinator, turnoutId, transition, correlationId),
                    _disposeCancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                _commandGate.Release();
            }
        }
    }

    private async Task<TurnoutRuntimeTransition?> BeginTurnoutDispatchAsync(
        SemanticTurnoutRuntimeCoordinator coordinator,
        Guid turnoutId,
        TurnoutPosition position,
        Guid correlationId,
        CancellationToken cancellationToken)
    {
        lock (_stateSync)
        {
            if (!ReferenceEquals(coordinator, _coordinator))
                return null;
            _deferredTurnoutObservations = [];
        }
        // Start dispatch in order, but let observations continue while hardware is awaited.
        var execution = coordinator.RequestAsync(turnoutId, position, correlationId, cancellationToken);
        if (coordinator.Snapshot.TryGetValue(turnoutId, out var state) &&
            state.Lifecycle == TurnoutLifecycle.Requested)
        {
            bool stillRequested;
            lock (_stateSync)
            {
                RefreshState();
                stillRequested = _current.Turnouts[turnoutId].Lifecycle == TurnoutLifecycle.Requested;
            }
            if (stillRequested)
                PublishSnapshot(correlationId, "turnout.command.requested");
        }
        return await execution.ConfigureAwait(false);
    }

    private TurnoutCoordinatorResult CompleteTurnoutDispatch(
        SemanticTurnoutRuntimeCoordinator coordinator,
        Guid turnoutId,
        TurnoutRuntimeTransition transition,
        Guid correlationId)
    {
        TurnoutCoordinatorResult result;
        string code;
        lock (_stateSync)
        {
            if (!ReferenceEquals(coordinator, _coordinator))
                return ProjectChanged(correlationId);
            // The semantic coordinator accepts confirmations only after dispatch.
            // Preserve their order without holding up block or disconnect observations.
            var awaitingConfirmation = transition.Status == TurnoutRuntimeTransitionStatus.Accepted &&
                transition.State.Lifecycle == TurnoutLifecycle.Pending;
            foreach (var observation in _deferredTurnoutObservations ?? [])
            {
                var observed = coordinator.ObserveFeedback(
                        observation.FunctionAddress, observation.OutputPosition, observation.CorrelationId)
                    .FirstOrDefault(item => item.State.TurnoutId == turnoutId);
                if (awaitingConfirmation && observed != null)
                    transition = observed;
            }
            _deferredTurnoutObservations = null;
            RefreshState();
            // A queued disconnect can have been processed between the send and this completion. The captured
            // transition then describes a command the coordinator no longer holds; report the live state instead.
            var live = coordinator.Snapshot.GetValueOrDefault(turnoutId);
            if (transition.Status == TurnoutRuntimeTransitionStatus.Accepted &&
                transition.State.Lifecycle == TurnoutLifecycle.Pending &&
                (live == null || live.Lifecycle == TurnoutLifecycle.Unknown || live.CommandCorrelationId != correlationId))
            {
                result = new TurnoutCoordinatorResult(
                    TurnoutCoordinatorStatus.Rejected,
                    "turnout.disconnected",
                    "The connection was lost before the turnout confirmed the command.",
                    correlationId,
                    _current);
                code = result.Code;
            }
            else
            {
                result = new TurnoutCoordinatorResult(
                    CommandStatus(transition), transition.Code, transition.Message, correlationId, _current);
                code = transition.Code;
            }
        }
        PublishSnapshot(correlationId, code);
        return result;
    }

    private static TurnoutCoordinatorStatus CommandStatus(TurnoutRuntimeTransition transition) =>
        transition.Status switch
        {
            TurnoutRuntimeTransitionStatus.Rejected => TurnoutCoordinatorStatus.Rejected,
            _ when transition.State.Lifecycle == TurnoutLifecycle.Pending => TurnoutCoordinatorStatus.Pending,
            _ when transition.State.Lifecycle == TurnoutLifecycle.Failed => TurnoutCoordinatorStatus.Failed,
            _ when transition.State.Lifecycle == TurnoutLifecycle.Unknown => TurnoutCoordinatorStatus.Rejected,
            _ => TurnoutCoordinatorStatus.Accepted
        };

    private TurnoutCoordinatorResult ProjectChanged(Guid correlationId) =>
        Rejected("turnout.project.changed", "The active project changed during the command.", correlationId);

    public Task WhenIdleAsync(CancellationToken cancellationToken = default) =>
        QueueAndWaitAsync(_ => Task.CompletedTask, cancellationToken);

    private async Task<T> QueueAndWaitAsync<T>(Func<CancellationToken, T> callback, CancellationToken cancellationToken)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        await QueueAndWaitAsync(token =>
        {
            result.SetResult(callback(token));
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
        return await result.Task.ConfigureAwait(false);
    }

    private async Task QueueAndWaitAsync(Func<CancellationToken, Task> callback, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        using var workCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _disposeCancellation.Token);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await _workItems.Writer.WriteAsync(new RuntimeWorkItem(_ =>
        {
            workCancellation.Token.ThrowIfCancellationRequested();
            return callback(workCancellation.Token);
        }, completion), workCancellation.Token).ConfigureAwait(false);
        // Once accepted, observe completion before disposing tokens or cleaning up replaced state.
        await completion.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            return;
        foreach (var subscriptionId in _subscriptionIds)
            _eventBus.Unsubscribe(subscriptionId);
        _subscriptionIds.Clear();
        lock (_stateSync)
            RearmExpiryTimerLocked();
        await _disposeCancellation.CancelAsync().ConfigureAwait(false);
        _workItems.Writer.TryComplete();
        await _consumerTask.ConfigureAwait(false);
        // Disposal must wait for the already-cancelled command to release its resources.
        await _commandGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        _commandGate.Release();
        _commandGate.Dispose();
        _projectCancellation.Dispose();
        _disposeCancellation.Dispose();
    }

    // Caller holds _stateSync. One one-shot timer follows the earliest pending monotonic deadline; it only enqueues a
    // work item. A disposed timer can still deliver one late callback; the work item re-checks coordinator and deadline.
    private void RearmExpiryTimerLocked()
    {
        var coordinator = _coordinator;
        var deadline = Volatile.Read(ref _disposeStarted) == 0 ? coordinator?.EarliestPendingDeadlineTimestamp : null;
        if (deadline == _armedDeadline && (deadline == null || _expiryTimer != null))
            return;
        _expiryTimer?.Dispose();
        _expiryTimer = null;
        _armedDeadline = deadline;
        if (coordinator == null || deadline == null)
            return;
        var remaining = _timeProvider.GetElapsedTime(_timeProvider.GetTimestamp(), deadline.Value);
        // The timer can still fire slightly before the deadline (its clock is not ours); the expiry pass then finds
        // nothing due and the service re-arms here with at least 1 ms. A positive remainder is rounded up to a whole
        // millisecond so that re-arming never spins on a sub-millisecond rest.
        var due = remaining <= TimeSpan.Zero
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
        _expiryTimer = _timeProvider.CreateTimer(
            OnExpiryTimer, new ExpiryArm(coordinator, deadline.Value), due, Timeout.InfiniteTimeSpan);
    }

    private void OnExpiryTimer(object? state)
    {
        // Runs on a timer thread: enqueue only. A queue that closed meanwhile is a normal shutdown, not worth a log entry.
        if (state is ExpiryArm arm && Volatile.Read(ref _disposeStarted) == 0)
            _workItems.Writer.TryWrite(new RuntimeWorkItem(_ => ExpirePendingTurnoutsAsync(arm), null));
    }

    // Covers only the deadline the timer was armed for: a command with a later deadline is never failed by this pass,
    // even when its deadline has been reached by the time the work item runs behind other work.
    private Task ExpirePendingTurnoutsAsync(ExpiryArm arm)
    {
        var correlationId = Guid.NewGuid();
        var expired = false;
        lock (_stateSync)
        {
            if (Volatile.Read(ref _disposeStarted) != 0 || !ReferenceEquals(arm.Coordinator, _coordinator))
                return Task.CompletedTask;
            // The timer that called us is spent; forget it so exactly one successor is armed below.
            _expiryTimer?.Dispose();
            _expiryTimer = null;
            _armedDeadline = null;
            expired = arm.Coordinator.ExpirePending(correlationId, arm.DeadlineTimestamp).Count > 0;
            if (expired)
                RefreshState();
            RearmExpiryTimerLocked();
        }
        if (expired)
            PublishSnapshot(correlationId, "turnout.confirmation.timeout");
        return Task.CompletedTask;
    }

    private void OnFeedbackStateChanged(FeedbackStateChangedEvent observation) =>
        Enqueue(token => ObserveFeedbackAsync(observation, token));

    private void OnTurnoutInfoChanged(TurnoutInfoChangedEvent observation) =>
        Enqueue(token => ObserveTurnoutAsync(observation, token));

    private void Enqueue(Func<CancellationToken, Task> callback)
    {
        if (Volatile.Read(ref _disposeStarted) == 0 &&
            !_workItems.Writer.TryWrite(new RuntimeWorkItem(callback, null)))
            _logger.LogWarning("Operational runtime rejected an observation because its queue is closed.");
    }

    private async Task ConsumeAsync()
    {
        await foreach (var item in _workItems.Reader.ReadAllAsync(CancellationToken.None))
        {
            try
            {
                await item.Callback(_disposeCancellation.Token).ConfigureAwait(false);
                item.Completion?.TrySetResult();
            }
            catch (OperationCanceledException ex)
            {
                item.Completion?.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Operational runtime work item failed.");
                item.Completion?.TrySetException(ex);
            }
        }
    }

    private Task ObserveFeedbackAsync(FeedbackStateChangedEvent observation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_stateSync)
        {
            var observationIdentity = observation.TransitionId ?? observation.CorrelationId;
            if (_definition == null || observation.CorrelationId == Guid.Empty ||
                (_activeProjectId is { } activeProjectId && observation.ProjectId is { } eventProjectId && activeProjectId != eventProjectId) ||
                (_activeActivationRevision is { } activeRevision && observation.ActivationRevision is { } eventRevision && activeRevision != eventRevision) ||
                !_processedFeedbackObservations.Add((observation.InPort, observationIdentity, observation.IsActive, observation.IsInvalidated)))
                return Task.CompletedTask;
            _processedObservations.Add(observation.CorrelationId);
            if (observation.IsInvalidated)
            {
                _feedbackStates.Remove(observation.InPort);
                _feedbackZ21Backed.Remove(observation.InPort);
                _feedbackConnectionEpochs.Remove(observation.InPort);
            }
            else
            {
                _feedbackStates[observation.InPort] = observation.IsActive;
                _feedbackZ21Backed[observation.InPort] = observation.IsZ21Backed;
                if (observation.Z21ConnectionEpoch is { } z21ConnEpoch)
                {
                    _feedbackConnectionEpochs[observation.InPort] = z21ConnEpoch;
                    _latestZ21ConnectionEpoch = _latestZ21ConnectionEpoch is { } prevEpoch
                        ? Math.Max(prevEpoch, z21ConnEpoch)
                        : z21ConnEpoch;
                }
            }

            RefreshState();
        }
        PublishSnapshot(observation.CorrelationId, "block.observed");
        return Task.CompletedTask;
    }

    private Task ObserveTurnoutAsync(TurnoutInfoChangedEvent rawObservation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The Z21 reports the zero-based FAdr; the project configures the one-based accessory address.
        // Convert once, here, before anything is deferred or compared.
        var observation = rawObservation with { FunctionAddress = rawObservation.FunctionAddress + 1 };
        lock (_stateSync)
        {
            if (_coordinator == null || observation.CorrelationId == Guid.Empty ||
                !_processedObservations.Add(observation.CorrelationId))
                return Task.CompletedTask;
            if (observation.IsSwitched && _deferredTurnoutObservations != null)
            {
                _deferredTurnoutObservations.Add(observation);
                return Task.CompletedTask;
            }
            if (observation.IsSwitched)
                _coordinator.ObserveFeedback(observation.FunctionAddress, observation.OutputPosition, observation.CorrelationId);
            else
            {
                // ZZ=00 says this one decoder was never switched; it says nothing about the others or the connection.
                // Queued replies of the address are withdrawn only when the coordinator accepted the invalidation;
                // a rejected or duplicate one must not lose a valid queued reply.
                var invalidation = _coordinator.InvalidateFeedback(observation.FunctionAddress, observation.CorrelationId);
                if (invalidation.Any(item => item.Status == TurnoutRuntimeTransitionStatus.Accepted))
                    _deferredTurnoutObservations?.RemoveAll(item => item.FunctionAddress == observation.FunctionAddress);
            }
            RefreshState();
        }
        PublishSnapshot(observation.CorrelationId, "turnout.observed");
        return Task.CompletedTask;
    }

    private BlockOccupancy ProjectOccupancy(BlockDefinition block)
    {
        var occupied = block.FeedbackInputs.Any(input =>
            input.Role == BlockFeedbackRole.Occupied &&
            _feedbackStates.TryGetValue(input.InPort, out var active) && active == input.ActiveState);
        var clear = block.FeedbackInputs.Any(input =>
            input.Role == BlockFeedbackRole.Clear &&
            _feedbackStates.TryGetValue(input.InPort, out var active) && active == input.ActiveState);
        return (occupied, clear) switch
        {
            (true, true) => BlockOccupancy.Fault,
            (true, false) => BlockOccupancy.Occupied,
            (false, true) => BlockOccupancy.Free,
            _ => BlockOccupancy.Unknown
        };
    }

    private async Task SynchronizeCoreAsync(CancellationToken cancellationToken)
    {
        InterlockingDefinition? definition;
        lock (_stateSync)
        {
            definition = _definition;
            _isSynchronized = false;
        }
        if (definition == null)
            return;
        try
        {
            await _z21.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            foreach (var address in definition.Turnouts.SelectMany(turnout =>
                         turnout.Confirmations.SelectMany(mapping => mapping.Conditions)
                             .Select(condition => condition.FunctionAddress).Append(turnout.DecoderAddress))
                         .Distinct().Order())
                await _z21.GetTurnoutInfoAsync(address, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Operational synchronization query failed.");
        }
    }

    private Task MarkConnectedCoreAsync(Z21ConnectionEstablishedEvent established, CancellationToken cancellationToken)
    {
        if (established.ConnectionEpoch is { } connEpoch)
        {
            lock (_stateSync)
            {
                _latestZ21ConnectionEpoch = _latestZ21ConnectionEpoch is { } prevEpoch
                    ? Math.Max(prevEpoch, connEpoch)
                    : connEpoch;
            }
        }

        return SynchronizeCoreAsync(cancellationToken);
    }

    private Task MarkDisconnectedCoreAsync(Z21ConnectionLostEvent lostEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var correlationId = Guid.NewGuid();
        bool supersededByNewerConnection;
        var invalidatedOlderPort = false;
        lock (_stateSync)
        {
            if (_coordinator == null)
                return Task.CompletedTask;

            var eventEpoch = lostEvent.ConnectionEpoch;
            supersededByNewerConnection = eventEpoch is { } lossEpoch
                && _latestZ21ConnectionEpoch is { } latestEpoch
                && lossEpoch < latestEpoch;

            foreach (var inPort in _feedbackStates.Keys.ToArray())
            {
                if (_feedbackZ21Backed.GetValueOrDefault(inPort, true)
                    && (eventEpoch is not { } le
                        || !_feedbackConnectionEpochs.TryGetValue(inPort, out var portEpoch)
                        || portEpoch <= le))
                {
                    _feedbackStates.Remove(inPort);
                    _feedbackZ21Backed.Remove(inPort);
                    _feedbackConnectionEpochs.Remove(inPort);
                    invalidatedOlderPort = true;
                }
            }

            if (supersededByNewerConnection)
            {
                if (!invalidatedOlderPort)
                {
                    return Task.CompletedTask;
                }

                RefreshState();
            }
            else
            {
                if (eventEpoch is { } currentLossEpoch)
                {
                    _latestZ21ConnectionEpoch = _latestZ21ConnectionEpoch is { } prevEpoch
                        ? Math.Max(prevEpoch, currentLossEpoch)
                        : currentLossEpoch;
                }

                _deferredTurnoutObservations?.Clear();
                _coordinator.MarkDisconnected(correlationId);
                RefreshState();
                _isSynchronized = false;
            }
        }
        PublishSnapshot(correlationId, "interlocking.disconnected");
        return Task.CompletedTask;
    }

    // Caller holds _stateSync; snapshots are copied before publication.
    private void RefreshState()
    {
        if (_definition == null || _coordinator == null)
            return;
        _current = InterlockingRuntimeState.Create(
            _current.Revision + 1,
            ProjectTurnouts(_coordinator),
            _definition.Blocks.Select(block => new BlockRuntimeState(block.Id, ProjectOccupancy(block))),
            _current.Signals.Values,
            _processedObservations);
        RearmExpiryTimerLocked();
        _isSynchronized = _z21.IsConnected &&
            _current.Turnouts.Values.All(turnout => turnout.Lifecycle == TurnoutLifecycle.Confirmed) &&
            _current.Blocks.Values.All(block => block.Occupancy is BlockOccupancy.Free or BlockOccupancy.Occupied);
    }

    private static IEnumerable<TurnoutRuntimeState> ProjectTurnouts(SemanticTurnoutRuntimeCoordinator coordinator) =>
        coordinator.Snapshot.Values.Select(state => new TurnoutRuntimeState(
            state.TurnoutId, state.Lifecycle, state.RequestedPosition, state.ConfirmedPosition));

    private void PublishSnapshot(Guid correlationId, string code)
    {
        InterlockingRuntimeSnapshotChangedEvent snapshotEvent;
        lock (_stateSync)
            snapshotEvent = new InterlockingRuntimeSnapshotChangedEvent(_current, _isSynchronized, correlationId, code);
        _eventBus.Publish(snapshotEvent);
    }

    private TurnoutCoordinatorResult Rejected(string code, string message, Guid correlationId) =>
        new(TurnoutCoordinatorStatus.Rejected, code, message, correlationId, Current);

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);

    private sealed record ExpiryArm(SemanticTurnoutRuntimeCoordinator Coordinator, long DeadlineTimestamp);

    private sealed record RuntimeWorkItem(Func<CancellationToken, Task> Callback, TaskCompletionSource? Completion);
}
