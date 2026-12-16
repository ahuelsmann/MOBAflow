// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Domain;

/// <summary>A journey's independently evaluated feedback triggers and workflow assignments.</summary>
public sealed class JourneyEventPlan
{
    /// <summary>Editable display order; entries do not depend on preceding entries.</summary>
    public List<JourneyEvent> Events { get; set; } = [];
}

/// <summary>Starts a workflow when an InPort session counter reaches a count.</summary>
public sealed class JourneyEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public uint InPort { get; set; } = 1;

    /// <summary>One-based InPort count since the last explicit counter reset.</summary>
    public ulong Count { get; set; } = 1;

    public Guid? WorkflowId { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Optional source-type filter (<c>Occupancy</c>, <c>Rfid</c>, <c>Camera</c>); null accepts any source type.</summary>
    public FeedbackSourceType? RequiredSourceType { get; set; }

    /// <summary>Optional locomotive identity filter requiring a <c>Known</c> vehicle match; null accepts any identity.</summary>
    public Guid? RequiredLocomotiveId { get; set; }
}
