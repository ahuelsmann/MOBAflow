// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>
/// The accessory decoder positions of the simulated Z21, keyed by the zero-based FAdr of the Z21 protocol. The positions
/// belong to the command station and outlive client sessions. Not thread-safe: the device is serialized by its transport.
/// </summary>
internal sealed class SimulatedZ21TurnoutStore
{
    /// <summary>The highest FAdr the simulator accepts: accessory address 2048, the DCC limit (simulator policy).</summary>
    public const int MaxFunctionAddress = 2047;

    private readonly SortedDictionary<int, byte> _positions = [];

    /// <summary>Gets the switched addresses with their one-based decoder address, ordered by address.</summary>
    public IReadOnlyList<SimulatedZ21TurnoutState> Turnouts =>
        [.. _positions.Select(position => new SimulatedZ21TurnoutState(position.Key + 1, position.Value))];

    /// <summary>Returns ZZ for the address: 1 for P = 0, 2 for P = 1, 0 when it was never switched.</summary>
    public byte Get(int functionAddress) => _positions.GetValueOrDefault(functionAddress);

    /// <summary>Stores the output an activation switched to.</summary>
    /// <returns>Whether the stored position changed.</returns>
    public bool Activate(int functionAddress, bool secondOutput)
    {
        var position = (byte)(secondOutput ? 2 : 1);
        if (Get(functionAddress) == position)
        {
            return false;
        }

        _positions[functionAddress] = position;
        return true;
    }
}
