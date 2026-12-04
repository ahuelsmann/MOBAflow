// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Domain;

using Interface;

/// <summary>
/// Private <see cref="ILocomotiveFunctionCommandGateway"/> implementation for isolated testbench runs.
/// Reports logical availability without physical connections and records intended whistle commands.
/// </summary>
internal sealed class RecordingLocomotiveFunctionCommandGateway(
    AutomationTraceRecorder recorder,
    Project project) : ILocomotiveFunctionCommandGateway
{
    private readonly AutomationTraceRecorder _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
    private readonly Project _project = project ?? throw new ArgumentNullException(nameof(project));

    public bool IsConnected => true;

    public Task SetFunctionAsync(int address, int functionIndex, bool isOn, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var matchingRules = _project.LocomotiveWhistleRules
            .Where(r => r.Enabled && r.FunctionIndex == functionIndex)
            .Join(
                _project.Locomotives.Where(l => l.DigitalAddress == address),
                rule => rule.LocomotiveId,
                loco => loco.Id,
                (rule, _) => rule.Id)
            .ToArray();

        _recorder.TryRecord(
            Guid.Empty,
            (seq, ticks, ts, corr) => new AutomationTraceEntry
            {
                Sequence = seq,
                VirtualTicks = ticks,
                TimestampUtc = ts,
                CorrelationId = corr,
                Kind = AutomationTraceEntryKind.EffectRecorded,
                Effect = new AutomationRecordedEffect
                {
                    Kind = AutomationEffectKind.Whistle,
                    Address = address,
                    FunctionIndex = functionIndex,
                    IsOn = isOn,
                    ContributingRuleIds = matchingRules
                }
            });

        return Task.CompletedTask;
    }
}
