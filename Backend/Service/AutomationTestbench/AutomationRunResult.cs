// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

/// <summary>
/// Terminal outcome category of one isolated automation testbench run.
/// </summary>
public enum AutomationRunStatus
{
    InvalidScenario,
    CompletedWithoutExpectations,
    Passed,
    Mismatch,
    ExecutionFailed,
    Cancelled,
    TestbenchError
}

/// <summary>
/// Safe comparison outcome for a single saved <see cref="Domain.AutomationExpectation"/>.
/// </summary>
public sealed class AutomationComparisonOutcome
{
    /// <summary>Gets the evaluated expectation identifier.</summary>
    public required Guid ExpectationId { get; init; }

    /// <summary>Gets the optional operator label of the expectation.</summary>
    public string? Label { get; init; }

    /// <summary>Gets whether the expectation passed.</summary>
    public required bool Passed { get; init; }

    /// <summary>Gets a safe machine-readable failure code when <see cref="Passed"/> is <c>false</c>.</summary>
    public string? FailureCode { get; init; }

    /// <summary>Gets a safe description of the expected condition.</summary>
    public required string ExpectedSummary { get; init; }

    /// <summary>Gets a safe description of the observed actual state or occurrences.</summary>
    public required string ActualSummary { get; init; }

    /// <summary>Gets the logical trace sequences associated with matches or conflicting occurrences.</summary>
    public IReadOnlyList<long> MatchedTraceSequences { get; init; } = [];

    /// <summary>Gets the first trace sequence related to this outcome or mismatch, when applicable.</summary>
    public long? FirstRelatedSequence { get; init; }
}

/// <summary>
/// Aggregate comparison evaluation across all saved expectations of a scenario.
/// </summary>
public sealed class AutomationComparisonResult
{
    /// <summary>Result returned when a scenario defines zero expectations.</summary>
    public static AutomationComparisonResult NoExpectations { get; } = new()
    {
        HasExpectations = false,
        AllPassed = true
    };

    /// <summary>Gets whether the scenario contained at least one expectation.</summary>
    public required bool HasExpectations { get; init; }

    /// <summary>Gets whether every saved expectation passed.</summary>
    public required bool AllPassed { get; init; }

    /// <summary>Gets all comparison outcomes in saved scenario expectation order.</summary>
    public IReadOnlyList<AutomationComparisonOutcome> Outcomes { get; init; } = [];

    /// <summary>Gets the first failed comparison outcome in saved expectation order, or <c>null</c> when all passed.</summary>
    public AutomationComparisonOutcome? FirstMismatch { get; init; }
}

/// <summary>
/// Safe terminal result, snapshots, comparison outcomes, and complete available trace of one isolated scenario execution.
/// </summary>
public sealed class AutomationRunResult
{
    /// <summary>Gets the opaque per-run identifier.</summary>
    public required Guid RunId { get; init; }

    /// <summary>Gets the terminal run outcome category.</summary>
    public required AutomationRunStatus Status { get; init; }

    /// <summary>Gets whether execution ran exclusively inside the isolated synthetic graph.</summary>
    public bool IsIsolated { get; } = true;

    /// <summary>Gets pre-run validation issues when <see cref="Status"/> is <see cref="AutomationRunStatus.InvalidScenario"/>.</summary>
    public IReadOnlyList<AutomationValidationIssue> ValidationIssues { get; init; } = [];

    /// <summary>Gets all expectation comparison outcomes in saved expectation order.</summary>
    public IReadOnlyList<AutomationComparisonOutcome> ComparisonOutcomes { get; init; } = [];

    /// <summary>Gets the first failed expectation outcome in saved expectation order, or <c>null</c>.</summary>
    public AutomationComparisonOutcome? FirstMismatch { get; init; }

    /// <summary>Gets the identifier of the first failed expectation in saved order, or <c>null</c>.</summary>
    public Guid? FirstFailedExpectationId => FirstMismatch?.ExpectationId;

    /// <summary>Gets the complete safe trace captured up to completion, failure, or cancellation.</summary>
    public AutomationTrace Trace { get; init; } = AutomationTrace.Empty;

    /// <summary>Gets the boundary snapshot captured immediately after seeding and before any synthetic input.</summary>
    public AutomationInitialStateSnapshot InitialState { get; init; } = AutomationInitialStateSnapshot.Empty;

    /// <summary>Gets the boundary snapshot captured at run end.</summary>
    public AutomationInitialStateSnapshot FinalState { get; init; } = AutomationInitialStateSnapshot.Empty;

    /// <summary>Gets a safe non-sensitive failure code when <see cref="Status"/> is an error or cancellation.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Gets the failing workflow identifier when a workflow execution fault occurred.</summary>
    public Guid? FailedWorkflowId { get; init; }

    /// <summary>Gets the failing action identifier when a workflow execution fault occurred.</summary>
    public Guid? FailedActionId { get; init; }

    /// <summary>Gets the correlation identifier of the failing workflow invocation.</summary>
    public Guid? FailedCorrelationId { get; init; }
}
