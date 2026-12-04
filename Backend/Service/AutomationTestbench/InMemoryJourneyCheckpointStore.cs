// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

/// <summary>
/// Isolated in-memory journey runtime checkpoint store used during one testbench run.
/// Never reads from or writes to user-local application files.
/// </summary>
internal sealed class InMemoryJourneyCheckpointStore : IJourneyRuntimeStateStore
{
    private readonly Lock _sync = new();
    private readonly Dictionary<(Guid ProjectId, Guid JourneyId), JourneyRuntimeCheckpoint> _checkpoints = [];

    /// <summary>Seeds initial checkpoint state before <see cref="Manager.JourneyManager"/> construction.</summary>
    public void Seed(Guid projectId, Guid journeyId, JourneyRuntimeCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        lock (_sync)
        {
            _checkpoints[(projectId, journeyId)] = checkpoint;
        }
    }

    /// <inheritdoc />
    public JourneyRuntimeCheckpoint? Load(Guid projectId, Guid journeyId)
    {
        lock (_sync)
        {
            return _checkpoints.GetValueOrDefault((projectId, journeyId));
        }
    }

    /// <inheritdoc />
    public void Save(Guid projectId, JourneySessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_sync)
        {
            _checkpoints[(projectId, state.JourneyId)] = new JourneyRuntimeCheckpoint(state.CurrentStationId, state.RunId);
        }
    }

    /// <inheritdoc />
    public void Reset(Guid projectId, Guid journeyId)
    {
        lock (_sync)
        {
            _checkpoints.Remove((projectId, journeyId));
        }
    }
}
