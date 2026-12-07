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
    private readonly Lock _sync = new();
    private readonly AutomationTraceRecorder _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
    private readonly Project _project = project ?? throw new ArgumentNullException(nameof(project));
    private readonly Dictionary<(int Address, int FunctionIndex), WhistleContributorBucket> _activeContributors = [];

    public bool IsConnected => true;

    /// <summary>
    /// Records an active synthetic feedback pulse against any enabled whistle rule for <paramref name="inPort"/>
    /// so coalesced whistle effects preserve all contributing inputs and rules.
    /// </summary>
    public void RecordFeedbackTrigger(Guid inputId, int inPort)
    {
        if (inPort <= 0)
        {
            return;
        }

        var matchingRules = _project.LocomotiveWhistleRules
            .Where(r => r.Enabled && r.InPort == inPort && r.FindIssues().Count == 0)
            .Join(
                _project.Locomotives.Where(l => l.DigitalAddress is not null),
                rule => rule.LocomotiveId,
                loco => loco.Id,
                (rule, loco) => (Address: checked((int)loco.DigitalAddress!.Value), rule.FunctionIndex, RuleId: rule.Id));

        lock (_sync)
        {
            foreach (var (address, functionIndex, ruleId) in matchingRules)
            {
                var key = (address, functionIndex);
                if (!_activeContributors.TryGetValue(key, out var bucket))
                {
                    bucket = new WhistleContributorBucket();
                    _activeContributors.Add(key, bucket);
                }

                if (!bucket.RuleIds.Contains(ruleId))
                {
                    bucket.RuleIds.Add(ruleId);
                }

                if (inputId != Guid.Empty && !bucket.InputIds.Contains(inputId))
                {
                    bucket.InputIds.Add(inputId);
                }
            }
        }
    }

    public Task SetFunctionAsync(int address, int functionIndex, bool isOn, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Guid[] contributingRules;
        Guid[] contributingInputs;
        lock (_sync)
        {
            var key = (address, functionIndex);
            if (_activeContributors.TryGetValue(key, out var bucket) && bucket.RuleIds.Count > 0)
            {
                contributingRules = [.. bucket.RuleIds];
                contributingInputs = [.. bucket.InputIds];
                if (!isOn)
                {
                    _activeContributors.Remove(key);
                }
            }
            else
            {
                contributingRules = _project.LocomotiveWhistleRules
                    .Where(r => r.Enabled && r.FunctionIndex == functionIndex)
                    .Join(
                        _project.Locomotives.Where(l => l.DigitalAddress == address),
                        rule => rule.LocomotiveId,
                        loco => loco.Id,
                        (rule, _) => rule.Id)
                    .ToArray();
                contributingInputs = [];
            }
        }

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
                    ContributingRuleIds = contributingRules,
                    ContributingInputIds = contributingInputs
                }
            });

        return Task.CompletedTask;
    }

    private sealed class WhistleContributorBucket
    {
        public List<Guid> RuleIds { get; } = [];
        public List<Guid> InputIds { get; } = [];
    }
}
