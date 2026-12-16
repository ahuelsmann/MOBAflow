// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>What happened to a feedback input that was set on the simulated Z21.</summary>
public enum SimulatedZ21FeedbackOutcome
{
    /// <summary>The state changed and the report was queued for the connected client.</summary>
    Reported,

    /// <summary>The input already had this state; nothing was sent.</summary>
    Unchanged,

    /// <summary>The state changed, but no client is connected; nothing was sent.</summary>
    NotConnected,

    /// <summary>The state changed, but the client did not subscribe to R-Bus feedback (flag <c>0x02</c>); nothing was sent.</summary>
    NotSubscribed,

    /// <summary>The state changed, but the reply queue was full; the report was dropped and counted.</summary>
    Dropped
}

/// <summary>
/// Occupies and frees the R-Bus feedback inputs of the simulated Z21. It belongs to one simulated transport and reaches
/// only that transport's own session, so it can never report to a connection with a real Z21.
/// </summary>
public interface ISimulatedZ21Feedback
{
    /// <summary>The highest InPort the R-Bus has: module 20, input 8.</summary>
    const int MaxInPort = SimulatedZ21FeedbackStore.MaxInPort;

    /// <summary>
    /// Sets one feedback input. A change is stored and reported like a real Z21 does: the complete
    /// <c>LAN_RMBUS_DATACHANGED</c> status of its group. The call never waits for the receiver.
    /// </summary>
    /// <param name="inPort">The InPort, 1-160: (module - 1) * 8 + input.</param>
    /// <param name="occupied">Whether the input is occupied (true) or free (false).</param>
    /// <exception cref="ArgumentOutOfRangeException">The R-Bus has no such InPort; nothing is stored.</exception>
    /// <exception cref="ObjectDisposedException">The simulated Z21 was disposed; nothing is stored.</exception>
    /// <exception cref="Network.UdpNotConnectedException">
    /// The caller is a running receive callback whose session has ended; nothing is stored.
    /// </exception>
    SimulatedZ21FeedbackOutcome SetFeedback(int inPort, bool occupied);

    /// <summary>Returns the occupied InPorts in ascending order.</summary>
    IReadOnlyList<int> GetOccupiedInPorts();
}
