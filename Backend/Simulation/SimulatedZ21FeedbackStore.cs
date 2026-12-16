// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>
/// The R-Bus feedback inputs of the simulated Z21: 2 groups of 10 modules with 8 inputs each, InPort 1-160. Like track
/// occupancy, the state outlives client sessions. Not thread-safe: the device is serialized by its transport.
/// </summary>
internal sealed class SimulatedZ21FeedbackStore
{
    /// <summary>The highest InPort the R-Bus has: module 20, input 8.</summary>
    public const int MaxInPort = GroupCount * ModulesPerGroup * InputsPerModule;

    private const int GroupCount = 2;
    private const int ModulesPerGroup = 10;
    private const int InputsPerModule = 8;

    private readonly byte[] _modules = new byte[GroupCount * ModulesPerGroup];

    /// <summary>Gets the occupied InPorts in ascending order.</summary>
    public IReadOnlyList<int> OccupiedInPorts =>
        [.. Enumerable.Range(1, MaxInPort).Where(inPort => (_modules[ModuleIndex(inPort)] & InputBit(inPort)) != 0)];

    /// <summary>Returns whether the R-Bus has this group: 0 for modules 1-10, 1 for modules 11-20.</summary>
    public static bool HasGroup(byte group) => group < GroupCount;

    /// <summary>Returns the group an InPort belongs to.</summary>
    public static byte GroupOf(int inPort) => (byte)(ModuleIndex(inPort) / ModulesPerGroup);

    /// <summary>Returns a copy of the 10 status bytes of a group.</summary>
    public byte[] GetGroup(byte group) => _modules[(group * ModulesPerGroup)..((group + 1) * ModulesPerGroup)];

    /// <summary>Stores one input.</summary>
    /// <returns>Whether the stored state changed.</returns>
    public bool Set(int inPort, bool occupied)
    {
        var module = ModuleIndex(inPort);
        var before = _modules[module];
        _modules[module] = (byte)(occupied ? before | InputBit(inPort) : before & ~InputBit(inPort));
        return _modules[module] != before;
    }

    private static int ModuleIndex(int inPort) => (inPort - 1) / InputsPerModule;

    private static int InputBit(int inPort) => 1 << ((inPort - 1) % InputsPerModule);
}
