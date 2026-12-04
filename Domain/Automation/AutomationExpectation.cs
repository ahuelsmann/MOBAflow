// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Domain;

using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

/// <summary>Typed intended-effect families captured by the isolated testbench.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutomationEffectKind
{
    Command,
    Drive,
    Function,
    Turnout,
    SignalAspect,
    Audio,
    Announcement,
    Script,
    Display,
    ChangeJourneyStop,
    Whistle,
}

/// <summary>Evaluation boundary for a <see cref="StateExpectation"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutomationStateScope
{
    Initial,
    Final,
    Transition,
}

/// <summary>Target domain state inspected by a <see cref="StateExpectation"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutomationStateTargetKind
{
    Counter,
    Journey,
}

/// <summary>Inclusive virtual-time window in 100-nanosecond ticks from run start.</summary>
public sealed class AutomationTimeWindow
{
    /// <summary>Gets or sets the inclusive lower virtual-tick bound, or <c>null</c> for unbounded start.</summary>
    public long? FromTicks { get; set; }

    /// <summary>Gets or sets the inclusive upper virtual-tick bound, or <c>null</c> for unbounded end.</summary>
    public long? ToTicks { get; set; }

    /// <summary>Finds validation issues on this inclusive time window.</summary>
    public IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>();
        if (FromTicks is { } from && !AutomationVirtualClockBounds.IsValidRelativeTicks(from))
        {
            issues.Add("TimeWindow FromTicks must be non-negative and within virtual clock range.");
        }

        if (ToTicks is { } to && !AutomationVirtualClockBounds.IsValidRelativeTicks(to))
        {
            issues.Add("TimeWindow ToTicks must be non-negative and within virtual clock range.");
        }

        if (FromTicks is { } lower && ToTicks is { } upper && lower > upper)
        {
            issues.Add("TimeWindow FromTicks must not exceed ToTicks.");
        }

        return issues;
    }
}

/// <summary>Inclusive non-negative occurrence count constraint (default exact 1).</summary>
public sealed class OccurrenceConstraint
{
    /// <summary>Gets or sets the inclusive minimum occurrence count.</summary>
    public int MinCount { get; set; } = 1;

    /// <summary>Gets or sets the inclusive maximum occurrence count.</summary>
    public int MaxCount { get; set; } = 1;

    /// <summary>Creates an exact occurrence constraint.</summary>
    public static OccurrenceConstraint Exact(int count) => new() { MinCount = count, MaxCount = count };

    /// <summary>Creates an inclusive occurrence range constraint.</summary>
    public static OccurrenceConstraint Range(int minCount, int maxCount) => new() { MinCount = minCount, MaxCount = maxCount };

    /// <summary>Finds validation issues on count bounds.</summary>
    public IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>();
        if (MinCount < 0)
        {
            issues.Add("OccurrenceConstraint MinCount must be non-negative.");
        }

        if (MaxCount < MinCount)
        {
            issues.Add("OccurrenceConstraint MaxCount must be greater than or equal to MinCount.");
        }

        return issues;
    }
}

/// <summary>Base type for typed partial expectations in an <see cref="AutomationScenario"/>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(EffectExpectation), "effect")]
[JsonDerivedType(typeof(InvocationExpectation), "invocation")]
[JsonDerivedType(typeof(StateExpectation), "state")]
[JsonDerivedType(typeof(AbsenceExpectation), "absence")]
[JsonDerivedType(typeof(OrderedGroupExpectation), "orderedGroup")]
public abstract class AutomationExpectation
{
    /// <summary>Gets or sets the unique expectation identifier within the scenario.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets an optional operator label.</summary>
    public string? Label { get; set; }

    /// <summary>Finds structural validation issues for this expectation.</summary>
    public virtual IReadOnlyList<string> FindIssues()
    {
        return Id == Guid.Empty
            ? ["Expectation Id must not be empty."]
            : [];
    }
}

/// <summary>Partial predicate over captured intended external or stop-transition effects.</summary>
public sealed class EffectExpectation : AutomationExpectation
{
    public AutomationEffectKind Kind { get; set; }

    public Guid? WorkflowId { get; set; }

    public Guid? ActionId { get; set; }

    public Guid? JourneyId { get; set; }

    public Guid? LocomotiveId { get; set; }

    public uint? InPort { get; set; }

    public int? Address { get; set; }

    public int? FunctionIndex { get; set; }

    public int? Speed { get; set; }

    public string? Direction { get; set; }

    public SignalAspect? SignalAspect { get; set; }

    public string? TextContains { get; set; }

    public string? PathContains { get; set; }

    public Guid? DisplayDeviceId { get; set; }

    public Guid? TargetStationId { get; set; }

    public AutomationTimeWindow? TimeWindow { get; set; }

    public OccurrenceConstraint Count { get; set; } = OccurrenceConstraint.Exact(1);

    /// <inheritdoc />
    public override IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>(base.FindIssues());
        if (InPort is 0)
        {
            issues.Add("EffectExpectation InPort must be greater than zero when specified.");
        }

        if (TimeWindow is not null)
        {
            issues.AddRange(TimeWindow.FindIssues());
        }

        issues.AddRange(Count.FindIssues());
        return issues;
    }
}

/// <summary>Partial predicate over workflow invocations triggered by counted feedback.</summary>
public sealed class InvocationExpectation : AutomationExpectation
{
    public Guid? WorkflowId { get; set; }

    public Guid? JourneyId { get; set; }

    public uint? InPort { get; set; }

    public AutomationTimeWindow? TimeWindow { get; set; }

    public OccurrenceConstraint Count { get; set; } = OccurrenceConstraint.Exact(1);

    /// <inheritdoc />
    public override IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>(base.FindIssues());
        if (InPort is 0)
        {
            issues.Add("InvocationExpectation InPort must be greater than zero when specified.");
        }

        if (TimeWindow is not null)
        {
            issues.AddRange(TimeWindow.FindIssues());
        }

        issues.AddRange(Count.FindIssues());
        return issues;
    }
}

/// <summary>Partial assertion on initial/final counter or journey state or state transition occurrences.</summary>
public sealed class StateExpectation : AutomationExpectation
{
    public AutomationStateScope Scope { get; set; } = AutomationStateScope.Final;

    public AutomationStateTargetKind TargetKind { get; set; } = AutomationStateTargetKind.Counter;

    public uint? InPort { get; set; }

    public ulong? ExpectedCount { get; set; }

    public Guid? JourneyId { get; set; }

    public bool? ExpectedIsActive { get; set; }

    public Guid? ExpectedCurrentStopId { get; set; }

    public int? ExpectedCurrentStopIndex { get; set; }

    public AutomationTimeWindow? TimeWindow { get; set; }

    public OccurrenceConstraint? Count { get; set; }

    /// <inheritdoc />
    public override IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>(base.FindIssues());
        if (TargetKind == AutomationStateTargetKind.Counter)
        {
            if (InPort is null or 0)
            {
                issues.Add("Counter StateExpectation must specify a positive InPort.");
            }
        }
        else if (JourneyId is null || JourneyId == Guid.Empty)
        {
            issues.Add("Journey StateExpectation must specify a non-empty JourneyId.");
        }

        if (Scope != AutomationStateScope.Transition && (TimeWindow is not null || Count is not null))
        {
            issues.Add("Initial and Final snapshot StateExpectations evaluate once and cannot specify TimeWindow or Count.");
        }

        if (TimeWindow is not null)
        {
            issues.AddRange(TimeWindow.FindIssues());
        }

        if (Count is not null)
        {
            issues.AddRange(Count.FindIssues());
        }

        return issues;
    }
}

/// <summary>Asserts zero occurrences matching <see cref="Target"/> within an optional time window.</summary>
public sealed class AbsenceExpectation : AutomationExpectation
{
    public AutomationExpectation? Target { get; set; }

    public AutomationTimeWindow? TimeWindow { get; set; }

    /// <summary>Optional explicit count override; any nonzero setting is rejected by validation.</summary>
    public OccurrenceConstraint? ForbiddenCount { get; set; }

    /// <inheritdoc />
    public override IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>(base.FindIssues());
        if (Target is null)
        {
            issues.Add("AbsenceExpectation requires a Target predicate.");
        }
        else if (Target is not (EffectExpectation or InvocationExpectation or StateExpectation { Scope: AutomationStateScope.Transition }))
        {
            issues.Add("AbsenceExpectation Target must be an effect, invocation, or transition state predicate.");
        }
        else
        {
            issues.AddRange(Target.FindIssues());
        }

        if (ForbiddenCount is not null && (ForbiddenCount.MinCount != 0 || ForbiddenCount.MaxCount != 0))
        {
            issues.Add("AbsenceExpectation enforces zero matches and cannot specify a positive count.");
        }

        if (TimeWindow is not null)
        {
            issues.AddRange(TimeWindow.FindIssues());
        }

        return issues;
    }
}

/// <summary>Asserts chronological ordering across distinct scenario-owned occurrence expectations.</summary>
public sealed class OrderedGroupExpectation : AutomationExpectation
{
    /// <summary>Gets the ordered expectation identifiers referenced by this group.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<Guid> SlotExpectationIds { get; } = [];

    /// <inheritdoc />
    public override IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>(base.FindIssues());
        if (SlotExpectationIds.Count < 2)
        {
            issues.Add("OrderedGroupExpectation must contain at least two slots.");
        }

        var seen = new HashSet<Guid>();
        foreach (var slotId in SlotExpectationIds)
        {
            if (slotId == Guid.Empty)
            {
                issues.Add("OrderedGroupExpectation slot reference must not be empty.");
            }
            else if (slotId == Id)
            {
                issues.Add("OrderedGroupExpectation cannot reference itself.");
            }
            else if (!seen.Add(slotId))
            {
                issues.Add($"OrderedGroupExpectation contains duplicate slot reference {slotId}.");
            }
        }

        return issues;
    }
}
