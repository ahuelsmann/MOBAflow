// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>One simulated Z21: what it received and keeps, and its feedback inputs.</summary>
public interface ISimulatedZ21 : ISimulatedZ21Inspector, ISimulatedZ21Feedback;

/// <summary>The simulated Z21 of the project the UI shows.</summary>
public interface ISelectedSimulatedZ21
{
    /// <summary>
    /// Gets the simulated Z21 of the selected project; null without a selection, for a project with a real Z21 and until
    /// the project connects to the simulated Z21 for the first time. Read it for every use: it follows the selection.
    /// </summary>
    ISimulatedZ21? Current { get; }
}
