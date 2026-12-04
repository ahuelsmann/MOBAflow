// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Domain;

using System.Text.Json.Serialization;

/// <summary>
/// Virtual clock epoch and range constants shared by scenario definitions and the testbench clock.
/// </summary>
public static class AutomationVirtualClockBounds
{
    /// <summary>Fixed UTC epoch for virtual time: 2000-01-01T00:00:00Z.</summary>
    public static readonly DateTimeOffset EpochUtc = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Maximum non-negative relative ticks representable from <see cref="EpochUtc"/>.</summary>
    public static readonly long MaxRelativeTicks = DateTimeOffset.MaxValue.UtcTicks - EpochUtc.UtcTicks;

    /// <summary>Returns whether <paramref name="ticks"/> maps cleanly onto the virtual clock range.</summary>
    public static bool IsValidRelativeTicks(long ticks) => ticks >= 0 && ticks <= MaxRelativeTicks;
}

/// <summary>
/// Base type for synthetic inputs injected into an isolated automation scenario.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(FeedbackSyntheticInput), "feedback")]
public abstract class SyntheticInput
{
    /// <summary>Gets or sets the unique input identifier within the scenario.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the virtual time offset in 100-nanosecond ticks from run start.</summary>
    public long AtTicks { get; set; }

    /// <summary>Gets or sets the explicit ordering index among inputs with the same <see cref="AtTicks"/>.</summary>
    public int Order { get; set; }

    /// <summary>Finds structural validation issues for this synthetic input.</summary>
    public virtual IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>();
        if (Id == Guid.Empty)
        {
            issues.Add("Synthetic input Id must not be empty.");
        }

        if (!AutomationVirtualClockBounds.IsValidRelativeTicks(AtTicks))
        {
            issues.Add($"Synthetic input AtTicks ({AtTicks}) must be non-negative and within virtual clock range.");
        }

        if (Order < 0)
        {
            issues.Add($"Synthetic input Order ({Order}) must be non-negative.");
        }

        return issues;
    }
}

/// <summary>
/// Synthetic feedback activation or release on an InPort at a scheduled virtual instant.
/// </summary>
public sealed class FeedbackSyntheticInput : SyntheticInput
{
    /// <summary>Gets or sets the one-based feedback input port.</summary>
    public uint InPort { get; set; }

    /// <summary>Gets or sets whether the feedback transitions to active (<c>true</c>) or inactive (<c>false</c>).</summary>
    public bool IsActive { get; set; } = true;

    /// <inheritdoc />
    public override IReadOnlyList<string> FindIssues()
    {
        var issues = new List<string>(base.FindIssues());
        if (InPort == 0)
        {
            issues.Add("Feedback synthetic input InPort must be greater than zero.");
        }

        return issues;
    }
}
