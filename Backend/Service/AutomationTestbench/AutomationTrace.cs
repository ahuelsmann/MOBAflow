// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Events;

using Domain;

using Interface;

/// <summary>Safe snapshot of one isolated counter value.</summary>
/// <param name="InPort">One-based feedback input port.</param>
/// <param name="Count">Current counter value.</param>
public sealed record AutomationCounterSnapshot(uint InPort, ulong Count);

/// <summary>Safe snapshot of one isolated journey state.</summary>
/// <param name="JourneyId">Journey identifier.</param>
/// <param name="IsActive">Whether the journey is active.</param>
/// <param name="CurrentPos">Zero-based stop position.</param>
/// <param name="CurrentStopId">Current stop identifier, or <c>null</c> for an empty journey.</param>
/// <param name="CurrentStopName">Current stop display name.</param>
public sealed record AutomationJourneySnapshot(
    Guid JourneyId,
    bool IsActive,
    int CurrentPos,
    Guid? CurrentStopId,
    string CurrentStopName);

/// <summary>Safe boundary snapshot of isolated counter and journey states.</summary>
/// <param name="counters">Initial or final counter snapshots ordered by port.</param>
/// <param name="journeys">Initial or final journey snapshots.</param>
public sealed class AutomationInitialStateSnapshot(
    IReadOnlyList<AutomationCounterSnapshot> counters,
    IReadOnlyList<AutomationJourneySnapshot> journeys)
{
    /// <summary>Empty state snapshot used when validation rejects execution before runtime creation.</summary>
    public static AutomationInitialStateSnapshot Empty { get; } = new([], []);

    /// <summary>Gets all counter snapshots ordered by <see cref="AutomationCounterSnapshot.InPort"/>.</summary>
    public IReadOnlyList<AutomationCounterSnapshot> Counters { get; } = counters ?? throw new ArgumentNullException(nameof(counters));

    /// <summary>Gets all captured journey snapshots.</summary>
    public IReadOnlyList<AutomationJourneySnapshot> Journeys { get; } = journeys ?? throw new ArgumentNullException(nameof(journeys));
}

/// <summary>Categories of chronological entries in an <see cref="AutomationTrace"/>.</summary>
public enum AutomationTraceEntryKind
{
    InputDelivered,
    CounterChanged,
    WorkflowInvoked,
    WorkflowCompleted,
    JourneyTransition,
    EffectRecorded
}

/// <summary>
/// Safe allow-listed projection of one recorded external or stop-transition effect.
/// Never carries raw script arguments, hashes, file bytes, transport payloads, or sensitive paths.
/// </summary>
public sealed record AutomationRecordedEffect
{
    /// <summary>Gets the typed effect family.</summary>
    public required AutomationEffectKind Kind { get; init; }

    /// <summary>Gets the originating workflow identifier, when invoked from a workflow.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Gets the originating action identifier, when produced by a workflow action.</summary>
    public Guid? ActionId { get; init; }

    /// <summary>Gets the safe action name.</summary>
    public string? ActionName { get; init; }

    /// <summary>Gets the originating journey identifier, when applicable.</summary>
    public Guid? JourneyId { get; init; }

    /// <summary>Gets the feedback input port that triggered the effect, when applicable.</summary>
    public uint? InPort { get; init; }

    /// <summary>Gets the target DCC address for command, function, signal, or whistle effects.</summary>
    public int? Address { get; init; }

    /// <summary>Gets the locomotive function index for function or whistle effects.</summary>
    public int? FunctionIndex { get; init; }

    /// <summary>Gets the locomotive function activation state for whistle or function effects.</summary>
    public bool? IsOn { get; init; }

    /// <summary>Gets the command byte count for raw command intents without exposing payload bytes.</summary>
    public int? CommandByteCount { get; init; }

    /// <summary>Gets the signal aspect for signal effects.</summary>
    public SignalAspect? SignalAspect { get; init; }

    /// <summary>Gets the resolved multiplexer output index for signal effects.</summary>
    public int? DccOutput { get; init; }

    /// <summary>Gets whether the signal output is activated.</summary>
    public bool? SignalActivate { get; init; }

    /// <summary>Gets the rendered safe announcement text.</summary>
    public string? RenderedText { get; init; }

    /// <summary>Gets the one-based station index for announcements.</summary>
    public int? StationIndex { get; init; }

    /// <summary>Gets the sanitized path (leaf filename or safe relative path) for audio or script intents.</summary>
    public string? SanitizedPath { get; init; }

    /// <summary>Gets whether script arguments were redacted before trace capture.</summary>
    public bool ArgumentsRedacted { get; init; }

    /// <summary>Gets the constant redaction marker for script intents.</summary>
    public string? RedactionMarker { get; init; }

    /// <summary>Gets the target display device identifier for display effects.</summary>
    public Guid? DisplayDeviceId { get; init; }

    /// <summary>Gets whether display clearing was requested.</summary>
    public bool? ClearBeforeRender { get; init; }

    /// <summary>Gets the target station identifier for stop-transition effects.</summary>
    public Guid? TargetStationId { get; init; }

    /// <summary>Gets the resulting zero-based stop index for stop-transition effects.</summary>
    public int? NewStopIndex { get; init; }

    /// <summary>Gets contributing whistle rule identifiers when coalesced.</summary>
    public IReadOnlyList<Guid> ContributingRuleIds { get; init; } = [];

    /// <summary>Gets contributing input correlation identifiers.</summary>
    public IReadOnlyList<Guid> ContributingInputIds { get; init; } = [];
}

/// <summary>
/// One chronological virtual-time trace entry captured during an isolated automation testbench run.
/// </summary>
public sealed record AutomationTraceEntry
{
    /// <summary>Gets the monotonic one-based logical trace sequence within the run.</summary>
    public required long Sequence { get; init; }

    /// <summary>Gets the relative virtual timestamp in 100-nanosecond ticks from the virtual epoch.</summary>
    public required long VirtualTicks { get; init; }

    /// <summary>Gets the virtual UTC timestamp from the run clock.</summary>
    public required DateTimeOffset TimestampUtc { get; init; }

    /// <summary>Gets the opaque correlation identifier for the run or source activation.</summary>
    public required Guid CorrelationId { get; init; }

    /// <summary>Gets the entry kind.</summary>
    public required AutomationTraceEntryKind Kind { get; init; }

    /// <summary>Gets the synthetic input identifier, when applicable.</summary>
    public Guid? InputId { get; init; }

    /// <summary>Gets the one-based feedback input port, when applicable.</summary>
    public uint? InPort { get; init; }

    /// <summary>Gets the input activation flag for <see cref="AutomationTraceEntryKind.InputDelivered"/>.</summary>
    public bool? InputIsActive { get; init; }

    /// <summary>Gets the counter value for <see cref="AutomationTraceEntryKind.CounterChanged"/>.</summary>
    public ulong? CounterValue { get; init; }

    /// <summary>Gets the originating or affected journey identifier.</summary>
    public Guid? JourneyId { get; init; }

    /// <summary>Gets the originating workflow identifier.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Gets the originating action identifier.</summary>
    public Guid? ActionId { get; init; }

    /// <summary>Gets the transition kind for <see cref="AutomationTraceEntryKind.JourneyTransition"/>.</summary>
    public JourneyRuntimeTransitionKind? TransitionKind { get; init; }

    /// <summary>Gets the zero-based station index, or -1 when unavailable.</summary>
    public int? StationIndex { get; init; }

    /// <summary>Gets the current station identifier.</summary>
    public Guid? StationId { get; init; }

    /// <summary>Gets the journey active flag for journey transitions.</summary>
    public bool? JourneyIsActive { get; init; }

    /// <summary>Gets the workflow lifecycle kind for workflow trace entries.</summary>
    public WorkflowLifecycleKind? WorkflowKind { get; init; }

    /// <summary>Gets the safe recorded effect payload when <see cref="Kind"/> is <see cref="AutomationTraceEntryKind.EffectRecorded"/>.</summary>
    public AutomationRecordedEffect? Effect { get; init; }
}

/// <summary>
/// Immutable safe snapshot of all trace entries recorded by one isolated testbench run.
/// </summary>
/// <param name="entries">Captured trace entries in logical order.</param>
/// <param name="isSealed">Whether the trace has been sealed after drainage/completion.</param>
public sealed class AutomationTrace(IReadOnlyList<AutomationTraceEntry> entries, bool isSealed)
{
    /// <summary>Empty sealed trace used when execution did not start.</summary>
    public static AutomationTrace Empty { get; } = new([], isSealed: true);

    /// <summary>Gets the complete ordered list of captured trace entries.</summary>
    public IReadOnlyList<AutomationTraceEntry> Entries { get; } = entries ?? throw new ArgumentNullException(nameof(entries));

    /// <summary>Gets whether the trace has been sealed after drainage/completion.</summary>
    public bool IsSealed { get; } = isSealed;

    /// <summary>Gets all captured effect records in trace order.</summary>
    public IReadOnlyList<AutomationRecordedEffect> RecordedEffects =>
        Entries.Where(e => e.Effect is not null).Select(e => e.Effect!).ToArray();
}

/// <summary>
/// Thread-safe, non-evicting run trace collector controlled by the isolated runner.
/// Refuses post-seal writes and surfaces capacity overflow instead of silently truncating evidence.
/// </summary>
internal sealed class AutomationTraceRecorder(VirtualAutomationClock clock, int maxEntries = 1_000_000)
{
    private readonly Lock _sync = new();
    private readonly VirtualAutomationClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly int _maxEntries = maxEntries > 0 ? maxEntries : throw new ArgumentOutOfRangeException(nameof(maxEntries));
    private readonly List<AutomationTraceEntry> _entries = [];
    private long _sequence;
    private bool _sealed;

    public bool TryRecord(
        Guid correlationId,
        Func<long, long, DateTimeOffset, Guid, AutomationTraceEntry> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_sync)
        {
            if (_sealed)
            {
                return false;
            }

            if (_entries.Count >= _maxEntries)
            {
                throw new InvalidOperationException(
                    $"Isolated automation trace exceeded capacity ({_maxEntries} entries); silent truncation is disallowed.");
            }

            var seq = ++_sequence;
            var timestamp = _clock.GetUtcNow();
            var virtualTicks = timestamp.UtcTicks - VirtualAutomationClock.EpochUtc.UtcTicks;
            var resolvedCorrelation = correlationId == Guid.Empty ? Guid.Empty : correlationId;
            _entries.Add(factory(seq, virtualTicks, timestamp, resolvedCorrelation));
            return true;
        }
    }

    public void Seal()
    {
        lock (_sync)
        {
            _sealed = true;
        }
    }

    public AutomationTrace Snapshot()
    {
        lock (_sync)
        {
            return new AutomationTrace([.. _entries], _sealed);
        }
    }
}

/// <summary>
/// Private <see cref="IEventBus"/> for isolated testbench runs.
/// Invokes subscribers synchronously in registration order and surfaces any subscriber exception
/// to the testbench failure observer instead of silently swallowing it.
/// </summary>
internal sealed class AutomationPrivateEventBus(Action<Exception> onSubscriberFault) : IEventBus
{
    private readonly Lock _sync = new();
    private readonly Dictionary<Type, List<(Guid Id, Delegate Handler)>> _subscriptions = [];
    private readonly Action<Exception> _onSubscriberFault = onSubscriberFault ?? throw new ArgumentNullException(nameof(onSubscriberFault));

    public void Publish<TEvent>(TEvent @event) where TEvent : class, IEvent
    {
        ArgumentNullException.ThrowIfNull(@event);
        Delegate[] snapshot;
        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeof(TEvent), out var list) || list.Count == 0)
            {
                return;
            }

            snapshot = list.Select(entry => entry.Handler).ToArray();
        }

        foreach (var handler in snapshot)
        {
            try
            {
                ((Action<TEvent>)handler)(@event);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _onSubscriberFault(ex);
                throw;
            }
        }
    }

    public Guid Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class, IEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        var id = Guid.NewGuid();
        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeof(TEvent), out var list))
            {
                list = [];
                _subscriptions[typeof(TEvent)] = list;
            }

            list.Add((id, handler));
        }

        return id;
    }

    public void Unsubscribe(Guid subscriptionId)
    {
        lock (_sync)
        {
            foreach (var list in _subscriptions.Values)
            {
                list.RemoveAll(entry => entry.Id == subscriptionId);
            }
        }
    }

    public int GetSubscriberCount<TEvent>() where TEvent : class, IEvent
    {
        lock (_sync)
        {
            return _subscriptions.TryGetValue(typeof(TEvent), out var list) ? list.Count : 0;
        }
    }
}

/// <summary>
/// Isolated <see cref="IWorkflowTraceStore"/> that collects all workflow lifecycle events without bounded eviction.
/// </summary>
internal sealed class IsolatedWorkflowTraceStore : IWorkflowTraceStore
{
    private readonly Lock _sync = new();
    private readonly List<WorkflowLifecycleEvent> _entries = [];

    public void Append(WorkflowLifecycleEvent lifecycleEvent)
    {
        ArgumentNullException.ThrowIfNull(lifecycleEvent);
        lock (_sync)
        {
            _entries.Add(lifecycleEvent);
        }
    }

    public IReadOnlyList<WorkflowLifecycleEvent> GetEntries()
    {
        lock (_sync)
        {
            return [.. _entries];
        }
    }
}
