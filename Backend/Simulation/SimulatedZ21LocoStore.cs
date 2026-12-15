// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>
/// The locomotive memory of the simulated Z21 and the client's loco subscriptions. The drive state belongs to the
/// command station and outlives client sessions; the subscriptions belong to the session. Not thread-safe: the
/// device is serialized by its transport.
/// </summary>
internal sealed class SimulatedZ21LocoStore
{
    /// <summary>A Z21 keeps at most 16 loco subscriptions per client and evicts the oldest first.</summary>
    public const int MaxSubscriptions = 16;

    /// <summary>The state a never-driven loco reports: forward, V = 0 (simulator policy).</summary>
    private const bool DefaultForward = true;

    private readonly SortedDictionary<int, SimulatedZ21LocoState> _locos = [];
    private readonly List<int> _subscriptions = [];

    public IReadOnlyList<SimulatedZ21LocoState> Locos => [.. _locos.Values];

    public IReadOnlyList<int> Subscriptions => [.. _subscriptions];

    /// <summary>Returns the stored state, or the never-driven default without storing it.</summary>
    public SimulatedZ21LocoState Get(int address) =>
        _locos.TryGetValue(address, out var loco) ? loco : new SimulatedZ21LocoState(address, DefaultForward, 0);

    /// <summary>Stores a drive and returns whether it changed the loco (a first drive always does).</summary>
    public bool Set(int address, bool forward, byte rawSpeed)
    {
        var next = new SimulatedZ21LocoState(address, forward, rawSpeed);
        if (_locos.TryGetValue(address, out var current) && current == next)
        {
            return false;
        }

        _locos[address] = next;
        return true;
    }

    /// <summary>The global emergency stop: every known loco gets V = 1 and keeps its direction.</summary>
    /// <returns>The number of known locos, all of which now stand in emergency stop.</returns>
    public int StopAll()
    {
        foreach (var address in _locos.Keys.ToArray())
        {
            _locos[address] = _locos[address] with { RawSpeed = 1 };
        }

        return _locos.Count;
    }

    /// <summary>Subscribes the loco; a repeat neither uses a slot nor refreshes the FIFO position.</summary>
    /// <returns>True when the loco was not subscribed before.</returns>
    public bool Subscribe(int address)
    {
        if (_subscriptions.Contains(address))
        {
            return false;
        }

        if (_subscriptions.Count == MaxSubscriptions)
        {
            _subscriptions.RemoveAt(0);
        }

        _subscriptions.Add(address);
        return true;
    }

    public bool IsSubscribed(int address) => _subscriptions.Contains(address);

    public void ClearSubscriptions() => _subscriptions.Clear();
}
