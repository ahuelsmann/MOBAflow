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
/// Safe causal attribution tuple for a single contributor to a whistle effect.
/// </summary>
/// <param name="RuleId">Contributing whistle rule identifier.</param>
/// <param name="InputId">Contributing synthetic input identifier.</param>
/// <param name="InPort">One-based feedback input port of the contributing rule.</param>
/// <param name="LocomotiveId">Target locomotive identifier of the contributing rule.</param>
public sealed record AutomationWhistleContributor(Guid RuleId, Guid InputId, uint InPort, Guid LocomotiveId);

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

    /// <summary>Gets the target locomotive identifier for locomotive or whistle effects, when single-target.</summary>
    public Guid? LocomotiveId { get; init; }

    /// <summary>Gets the target DCC address for command, drive, function, turnout, signal, or whistle effects.</summary>
    public int? Address { get; init; }

    /// <summary>Gets the target DCC speed step for command or drive effects.</summary>
    public int? Speed { get; init; }

    /// <summary>Gets the target direction label for command or drive effects.</summary>
    public string? Direction { get; init; }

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

    /// <summary>Gets contributing feedback input ports for coalesced whistle effects.</summary>
    public IReadOnlyList<uint> ContributingInPorts { get; init; } = [];

    /// <summary>Gets contributing locomotive identifiers for coalesced whistle effects.</summary>
    public IReadOnlyList<Guid> ContributingLocomotiveIds { get; init; } = [];

    /// <summary>Gets per-contributor causal tuples associating each rule, input, port, and locomotive.</summary>
    public IReadOnlyList<AutomationWhistleContributor> WhistleContributors { get; init; } = [];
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
/// <param name="hasCaptureFailure">Whether trace recording encountered a capture or capacity failure.</param>
/// <param name="captureFailureCode">Safe machine-readable capture failure code, if any.</param>
public sealed class AutomationTrace(
    IReadOnlyList<AutomationTraceEntry> entries,
    bool isSealed,
    bool hasCaptureFailure,
    string? captureFailureCode)
{
    /// <summary>Initializes a trace snapshot without capture failures.</summary>
    public AutomationTrace(IReadOnlyList<AutomationTraceEntry> entries, bool isSealed)
        : this(entries, isSealed, hasCaptureFailure: false, captureFailureCode: null)
    {
    }

    /// <summary>Empty sealed trace used when execution did not start.</summary>
    public static AutomationTrace Empty { get; } = new([], isSealed: true);

    /// <summary>Gets the complete ordered list of captured trace entries.</summary>
    public IReadOnlyList<AutomationTraceEntry> Entries { get; } = entries ?? throw new ArgumentNullException(nameof(entries));

    /// <summary>Gets whether the trace has been sealed after drainage/completion.</summary>
    public bool IsSealed { get; } = isSealed;

    /// <summary>Gets whether trace capture failed (such as capacity overflow) and retained partial evidence.</summary>
    public bool HasCaptureFailure { get; } = hasCaptureFailure;

    /// <summary>Gets the safe capture failure code when <see cref="HasCaptureFailure"/> is <c>true</c>.</summary>
    public string? CaptureFailureCode { get; } = captureFailureCode;

    /// <summary>Gets whether the trace is sealed and free of any capture failure.</summary>
    public bool IsComplete => IsSealed && !HasCaptureFailure;

    /// <summary>Gets all captured effect records in trace order.</summary>
    public IReadOnlyList<AutomationRecordedEffect> RecordedEffects =>
        Entries.Where(e => e.Effect is not null).Select(e => e.Effect!).ToArray();

    /// <summary>
    /// Creates a deterministic, order-preserving normalized projection of this trace
    /// that normalizes opaque per-run correlation identifiers for cross-run repeatability comparisons.
    /// </summary>
    public AutomationNormalizedTrace Normalize()
    {
        var correlationMap = new Dictionary<Guid, int>();
        var normalizedEntries = new List<AutomationNormalizedTraceEntry>(Entries.Count);

        foreach (var entry in Entries)
        {
            var normalizedCorrelation = 0;
            if (entry.CorrelationId != Guid.Empty && !correlationMap.TryGetValue(entry.CorrelationId, out normalizedCorrelation))
            {
                normalizedCorrelation = correlationMap.Count + 1;
                correlationMap[entry.CorrelationId] = normalizedCorrelation;
            }

            normalizedEntries.Add(new AutomationNormalizedTraceEntry(
                entry.Sequence,
                entry.VirtualTicks,
                entry.TimestampUtc,
                normalizedCorrelation,
                entry.Kind,
                entry.InputId,
                entry.InPort,
                entry.InputIsActive,
                entry.CounterValue,
                entry.JourneyId,
                entry.WorkflowId,
                entry.ActionId,
                entry.TransitionKind,
                entry.StationIndex,
                entry.StationId,
                entry.JourneyIsActive,
                entry.WorkflowKind,
                entry.Effect is null ? null : AutomationNormalizedEffect.From(entry.Effect)));
        }

        return new AutomationNormalizedTrace(normalizedEntries, IsSealed, HasCaptureFailure, CaptureFailureCode);
    }

    /// <summary>
    /// Compares this trace with <paramref name="other"/> after normalizing opaque per-run correlation identifiers.
    /// </summary>
    public bool EqualsNormalized(AutomationTrace? other) =>
        other is not null && Normalize().Equals(other.Normalize());
}

/// <summary>
/// Normalized safe trace projection with deterministic value-based equality across repeated runs.
/// </summary>
public sealed class AutomationNormalizedTrace(
    IReadOnlyList<AutomationNormalizedTraceEntry> entries,
    bool isSealed,
    bool hasCaptureFailure,
    string? captureFailureCode) : IEquatable<AutomationNormalizedTrace>
{
    /// <summary>Gets the normalized chronological trace entries.</summary>
    public IReadOnlyList<AutomationNormalizedTraceEntry> Entries { get; } = entries ?? throw new ArgumentNullException(nameof(entries));

    /// <summary>Gets whether the trace was sealed.</summary>
    public bool IsSealed { get; } = isSealed;

    /// <summary>Gets whether a capture failure occurred.</summary>
    public bool HasCaptureFailure { get; } = hasCaptureFailure;

    /// <summary>Gets the capture failure code, if any.</summary>
    public string? CaptureFailureCode { get; } = captureFailureCode;

    /// <inheritdoc />
    public bool Equals(AutomationNormalizedTrace? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return IsSealed == other.IsSealed
            && HasCaptureFailure == other.HasCaptureFailure
            && string.Equals(CaptureFailureCode, other.CaptureFailureCode, StringComparison.Ordinal)
            && Entries.SequenceEqual(other.Entries);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AutomationNormalizedTrace other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsSealed);
        hash.Add(HasCaptureFailure);
        hash.Add(CaptureFailureCode, StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            hash.Add(entry);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Normalized trace entry replacing opaque per-run correlation GUIDs with deterministic first-seen ordinals.
/// </summary>
public sealed record AutomationNormalizedTraceEntry(
    long Sequence,
    long VirtualTicks,
    DateTimeOffset TimestampUtc,
    int NormalizedCorrelation,
    AutomationTraceEntryKind Kind,
    Guid? InputId,
    uint? InPort,
    bool? InputIsActive,
    ulong? CounterValue,
    Guid? JourneyId,
    Guid? WorkflowId,
    Guid? ActionId,
    JourneyRuntimeTransitionKind? TransitionKind,
    int? StationIndex,
    Guid? StationId,
    bool? JourneyIsActive,
    WorkflowLifecycleKind? WorkflowKind,
    AutomationNormalizedEffect? Effect);

/// <summary>
/// Normalized recorded effect with value-based equality across all scalar and contributor-list fields.
/// </summary>
public sealed class AutomationNormalizedEffect : IEquatable<AutomationNormalizedEffect>
{
    private AutomationNormalizedEffect(
        AutomationEffectKind kind,
        Guid? workflowId,
        Guid? actionId,
        string? actionName,
        Guid? journeyId,
        uint? inPort,
        Guid? locomotiveId,
        int? address,
        int? speed,
        string? direction,
        int? functionIndex,
        bool? isOn,
        int? commandByteCount,
        SignalAspect? signalAspect,
        int? dccOutput,
        bool? signalActivate,
        string? renderedText,
        int? stationIndex,
        string? sanitizedPath,
        bool argumentsRedacted,
        string? redactionMarker,
        Guid? displayDeviceId,
        bool? clearBeforeRender,
        Guid? targetStationId,
        int? newStopIndex,
        IReadOnlyList<Guid> contributingRuleIds,
        IReadOnlyList<Guid> contributingInputIds,
        IReadOnlyList<uint> contributingInPorts,
        IReadOnlyList<Guid> contributingLocomotiveIds,
        IReadOnlyList<AutomationWhistleContributor> whistleContributors)
    {
        Kind = kind;
        WorkflowId = workflowId;
        ActionId = actionId;
        ActionName = actionName;
        JourneyId = journeyId;
        InPort = inPort;
        LocomotiveId = locomotiveId;
        Address = address;
        Speed = speed;
        Direction = direction;
        FunctionIndex = functionIndex;
        IsOn = isOn;
        CommandByteCount = commandByteCount;
        SignalAspect = signalAspect;
        DccOutput = dccOutput;
        SignalActivate = signalActivate;
        RenderedText = renderedText;
        StationIndex = stationIndex;
        SanitizedPath = sanitizedPath;
        ArgumentsRedacted = argumentsRedacted;
        RedactionMarker = redactionMarker;
        DisplayDeviceId = displayDeviceId;
        ClearBeforeRender = clearBeforeRender;
        TargetStationId = targetStationId;
        NewStopIndex = newStopIndex;
        ContributingRuleIds = contributingRuleIds;
        ContributingInputIds = contributingInputIds;
        ContributingInPorts = contributingInPorts;
        ContributingLocomotiveIds = contributingLocomotiveIds;
        WhistleContributors = whistleContributors;
    }

    public AutomationEffectKind Kind { get; }
    public Guid? WorkflowId { get; }
    public Guid? ActionId { get; }
    public string? ActionName { get; }
    public Guid? JourneyId { get; }
    public uint? InPort { get; }
    public Guid? LocomotiveId { get; }
    public int? Address { get; }
    public int? Speed { get; }
    public string? Direction { get; }
    public int? FunctionIndex { get; }
    public bool? IsOn { get; }
    public int? CommandByteCount { get; }
    public SignalAspect? SignalAspect { get; }
    public int? DccOutput { get; }
    public bool? SignalActivate { get; }
    public string? RenderedText { get; }
    public int? StationIndex { get; }
    public string? SanitizedPath { get; }
    public bool ArgumentsRedacted { get; }
    public string? RedactionMarker { get; }
    public Guid? DisplayDeviceId { get; }
    public bool? ClearBeforeRender { get; }
    public Guid? TargetStationId { get; }
    public int? NewStopIndex { get; }
    public IReadOnlyList<Guid> ContributingRuleIds { get; }
    public IReadOnlyList<Guid> ContributingInputIds { get; }
    public IReadOnlyList<uint> ContributingInPorts { get; }
    public IReadOnlyList<Guid> ContributingLocomotiveIds { get; }
    public IReadOnlyList<AutomationWhistleContributor> WhistleContributors { get; }

    /// <summary>Creates a normalized value-equality view of <paramref name="effect"/>.</summary>
    public static AutomationNormalizedEffect From(AutomationRecordedEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return new AutomationNormalizedEffect(
            effect.Kind,
            effect.WorkflowId,
            effect.ActionId,
            effect.ActionName,
            effect.JourneyId,
            effect.InPort,
            effect.LocomotiveId,
            effect.Address,
            effect.Speed,
            effect.Direction,
            effect.FunctionIndex,
            effect.IsOn,
            effect.CommandByteCount,
            effect.SignalAspect,
            effect.DccOutput,
            effect.SignalActivate,
            effect.RenderedText,
            effect.StationIndex,
            effect.SanitizedPath,
            effect.ArgumentsRedacted,
            effect.RedactionMarker,
            effect.DisplayDeviceId,
            effect.ClearBeforeRender,
            effect.TargetStationId,
            effect.NewStopIndex,
            [.. effect.ContributingRuleIds],
            [.. effect.ContributingInputIds],
            [.. effect.ContributingInPorts],
            [.. effect.ContributingLocomotiveIds],
            [.. effect.WhistleContributors]);
    }

    /// <inheritdoc />
    public bool Equals(AutomationNormalizedEffect? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Kind == other.Kind
            && WorkflowId == other.WorkflowId
            && ActionId == other.ActionId
            && string.Equals(ActionName, other.ActionName, StringComparison.Ordinal)
            && JourneyId == other.JourneyId
            && InPort == other.InPort
            && LocomotiveId == other.LocomotiveId
            && Address == other.Address
            && Speed == other.Speed
            && string.Equals(Direction, other.Direction, StringComparison.Ordinal)
            && FunctionIndex == other.FunctionIndex
            && IsOn == other.IsOn
            && CommandByteCount == other.CommandByteCount
            && SignalAspect == other.SignalAspect
            && DccOutput == other.DccOutput
            && SignalActivate == other.SignalActivate
            && string.Equals(RenderedText, other.RenderedText, StringComparison.Ordinal)
            && StationIndex == other.StationIndex
            && string.Equals(SanitizedPath, other.SanitizedPath, StringComparison.Ordinal)
            && ArgumentsRedacted == other.ArgumentsRedacted
            && string.Equals(RedactionMarker, other.RedactionMarker, StringComparison.Ordinal)
            && DisplayDeviceId == other.DisplayDeviceId
            && ClearBeforeRender == other.ClearBeforeRender
            && TargetStationId == other.TargetStationId
            && NewStopIndex == other.NewStopIndex
            && ContributingRuleIds.SequenceEqual(other.ContributingRuleIds)
            && ContributingInputIds.SequenceEqual(other.ContributingInputIds)
            && ContributingInPorts.SequenceEqual(other.ContributingInPorts)
            && ContributingLocomotiveIds.SequenceEqual(other.ContributingLocomotiveIds)
            && WhistleContributors.SequenceEqual(other.WhistleContributors);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AutomationNormalizedEffect other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(WorkflowId);
        hash.Add(ActionId);
        hash.Add(ActionName, StringComparer.Ordinal);
        hash.Add(JourneyId);
        hash.Add(InPort);
        hash.Add(LocomotiveId);
        hash.Add(Address);
        hash.Add(Speed);
        hash.Add(Direction, StringComparer.Ordinal);
        hash.Add(FunctionIndex);
        hash.Add(IsOn);
        hash.Add(CommandByteCount);
        hash.Add(SignalAspect);
        hash.Add(DccOutput);
        hash.Add(SignalActivate);
        hash.Add(RenderedText, StringComparer.Ordinal);
        hash.Add(StationIndex);
        hash.Add(SanitizedPath, StringComparer.Ordinal);
        hash.Add(ArgumentsRedacted);
        hash.Add(RedactionMarker, StringComparer.Ordinal);
        hash.Add(DisplayDeviceId);
        hash.Add(ClearBeforeRender);
        hash.Add(TargetStationId);
        hash.Add(NewStopIndex);
        hash.Add(ContributingRuleIds.Count);
        hash.Add(ContributingInputIds.Count);
        hash.Add(ContributingInPorts.Count);
        hash.Add(ContributingLocomotiveIds.Count);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Thread-safe, non-evicting run trace collector controlled by the isolated runner.
/// Refuses post-seal writes and surfaces capacity overflow or capture errors explicitly instead of silently truncating evidence.
/// </summary>
internal sealed class AutomationTraceRecorder(
    VirtualAutomationClock clock,
    int maxEntries = 1_000_000,
    Action<string>? onCaptureFailure = null)
{
    private readonly Lock _sync = new();
    private readonly VirtualAutomationClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly int _maxEntries = maxEntries > 0 ? maxEntries : throw new ArgumentOutOfRangeException(nameof(maxEntries));
    private readonly Action<string>? _onCaptureFailure = onCaptureFailure;
    private readonly List<AutomationTraceEntry> _entries = [];
    private long _sequence;
    private bool _sealed;
    private bool _captureFailed;
    private string? _captureFailureCode;

    public bool TryRecord(
        Guid correlationId,
        Func<long, long, DateTimeOffset, Guid, AutomationTraceEntry> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        string failureCodeToNotify;
        Exception exceptionToRethrow;

        lock (_sync)
        {
            if (_sealed || _captureFailed)
            {
                return false;
            }

            if (_entries.Count >= _maxEntries)
            {
                _captureFailed = true;
                _captureFailureCode = "testbench.trace_capacity_exceeded";
                failureCodeToNotify = _captureFailureCode;
                exceptionToRethrow = new InvalidOperationException(
                    $"Isolated automation trace exceeded capacity ({_maxEntries} entries); silent truncation is disallowed.");
            }
            else
            {
                try
                {
                    var seq = ++_sequence;
                    var timestamp = _clock.GetUtcNow();
                    var virtualTicks = timestamp.UtcTicks - VirtualAutomationClock.EpochUtc.UtcTicks;
                    var resolvedCorrelation = correlationId == Guid.Empty ? Guid.Empty : correlationId;
                    _entries.Add(factory(seq, virtualTicks, timestamp, resolvedCorrelation));
                    return true;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _captureFailed = true;
                    _captureFailureCode = "testbench.capture_failed";
                    failureCodeToNotify = _captureFailureCode;
                    exceptionToRethrow = ex;
                }
            }
        }

        _onCaptureFailure?.Invoke(failureCodeToNotify);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exceptionToRethrow);
        return false;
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
            return new AutomationTrace([.. _entries], _sealed, _captureFailed, _captureFailureCode);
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
