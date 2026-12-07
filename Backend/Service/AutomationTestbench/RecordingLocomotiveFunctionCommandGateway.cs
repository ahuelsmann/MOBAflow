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
    Project project,
    VirtualAutomationClock clock) : ILocomotiveFunctionCommandGateway
{
    private readonly Lock _sync = new();
    private readonly AutomationTraceRecorder _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
    private readonly Project _project = project ?? throw new ArgumentNullException(nameof(project));
    private readonly VirtualAutomationClock _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly Dictionary<(int Address, int FunctionIndex), WhistleContributorBucket> _activeContributors = [];

    public bool IsConnected => true;

    /// <summary>
    /// Records an active synthetic feedback pulse against any enabled whistle rule for <paramref name="inPort"/>
    /// so coalesced whistle effects preserve all contributing inputs and rules without leaking delayed triggers
    /// into earlier pulses that end before the delay elapses.
    /// </summary>
    public void RecordFeedbackTrigger(Guid inputId, int inPort)
    {
        if (inPort <= 0)
        {
            return;
        }

        var nowTicks = _clock.GetTimestamp();
        var matchingRules = _project.LocomotiveWhistleRules
            .Where(r => r.Enabled && r.InPort == inPort && r.FindIssues().Count == 0)
            .Join(
                _project.Locomotives.Where(l => l.DigitalAddress is not null),
                rule => rule.LocomotiveId,
                loco => loco.Id,
                (rule, loco) => (
                    Address: checked((int)loco.DigitalAddress!.Value),
                    rule.FunctionIndex,
                    RuleId: rule.Id,
                    rule.LocomotiveId,
                    InPort: (uint)inPort,
                    EffectiveAtTicks: nowTicks + TimeSpan.FromMilliseconds(rule.DelayMilliseconds).Ticks));

        lock (_sync)
        {
            foreach (var (address, functionIndex, ruleId, locomotiveId, rulePort, effectiveAtTicks) in matchingRules)
            {
                var key = (address, functionIndex);
                if (!_activeContributors.TryGetValue(key, out var bucket))
                {
                    bucket = new WhistleContributorBucket();
                    _activeContributors.Add(key, bucket);
                }

                bucket.AddPending(ruleId, locomotiveId, rulePort, inputId, effectiveAtTicks);
            }
        }
    }

    public Task SetFunctionAsync(int address, int functionIndex, bool isOn, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var nowTicks = _clock.GetTimestamp();
        Guid[] contributingRules;
        Guid[] contributingInputs;
        uint[] contributingPorts;
        Guid[] contributingLocos;
        lock (_sync)
        {
            var key = (address, functionIndex);
            if (_activeContributors.TryGetValue(key, out var bucket))
            {
                bucket.PromoteDueTriggers(nowTicks);
                if (bucket.ActiveRuleIds.Count > 0)
                {
                    contributingRules = [.. bucket.ActiveRuleIds];
                    contributingInputs = [.. bucket.ActiveInputIds];
                    contributingPorts = [.. bucket.ActiveInPorts];
                    contributingLocos = [.. bucket.ActiveLocomotiveIds];
                }
                else
                {
                    (contributingRules, contributingInputs, contributingPorts, contributingLocos) =
                        QueryFallbackContributors(address, functionIndex);
                }

                if (!isOn)
                {
                    bucket.ClearActive();
                    if (!bucket.HasPendingTriggers)
                    {
                        _activeContributors.Remove(key);
                    }
                }
            }
            else
            {
                (contributingRules, contributingInputs, contributingPorts, contributingLocos) =
                    QueryFallbackContributors(address, functionIndex);
            }
        }

        uint? singlePort = contributingPorts.Length == 1 ? contributingPorts[0] : null;
        Guid? singleLoco = contributingLocos.Length == 1 ? contributingLocos[0] : null;
        Guid? singleInput = contributingInputs.Length == 1 ? contributingInputs[0] : null;

        _recorder.TryRecord(
            Guid.Empty,
            (seq, ticks, ts, corr) => new AutomationTraceEntry
            {
                Sequence = seq,
                VirtualTicks = ticks,
                TimestampUtc = ts,
                CorrelationId = corr,
                Kind = AutomationTraceEntryKind.EffectRecorded,
                InputId = singleInput,
                InPort = singlePort,
                Effect = new AutomationRecordedEffect
                {
                    Kind = AutomationEffectKind.Whistle,
                    InPort = singlePort,
                    LocomotiveId = singleLoco,
                    Address = address,
                    FunctionIndex = functionIndex,
                    IsOn = isOn,
                    ContributingRuleIds = contributingRules,
                    ContributingInputIds = contributingInputs,
                    ContributingInPorts = contributingPorts,
                    ContributingLocomotiveIds = contributingLocos
                }
            });

        return Task.CompletedTask;
    }

    private (Guid[] RuleIds, Guid[] InputIds, uint[] InPorts, Guid[] LocomotiveIds) QueryFallbackContributors(int address, int functionIndex)
    {
        var matches = _project.LocomotiveWhistleRules
            .Where(r => r.Enabled && r.FunctionIndex == functionIndex && r.FindIssues().Count == 0)
            .Join(
                _project.Locomotives.Where(l => l.DigitalAddress == address),
                rule => rule.LocomotiveId,
                loco => loco.Id,
                (rule, _) => rule)
            .ToArray();

        return (
            matches.Select(r => r.Id).Distinct().ToArray(),
            [],
            matches.Where(r => r.InPort > 0).Select(r => (uint)r.InPort).Distinct().ToArray(),
            matches.Select(r => r.LocomotiveId).Distinct().ToArray());
    }

    private sealed class WhistleContributorBucket
    {
        private readonly List<(Guid RuleId, Guid LocomotiveId, uint InPort, Guid InputId, long EffectiveAtTicks)> _pending = [];

        public List<Guid> ActiveRuleIds { get; } = [];
        public List<Guid> ActiveInputIds { get; } = [];
        public List<uint> ActiveInPorts { get; } = [];
        public List<Guid> ActiveLocomotiveIds { get; } = [];
        public bool HasPendingTriggers => _pending.Count > 0;

        public void AddPending(Guid ruleId, Guid locomotiveId, uint inPort, Guid inputId, long effectiveAtTicks)
        {
            _pending.Add((ruleId, locomotiveId, inPort, inputId, effectiveAtTicks));
        }

        public void PromoteDueTriggers(long nowTicks)
        {
            for (var i = 0; i < _pending.Count;)
            {
                var entry = _pending[i];
                if (entry.EffectiveAtTicks <= nowTicks)
                {
                    if (!ActiveRuleIds.Contains(entry.RuleId))
                    {
                        ActiveRuleIds.Add(entry.RuleId);
                    }

                    if (entry.InputId != Guid.Empty && !ActiveInputIds.Contains(entry.InputId))
                    {
                        ActiveInputIds.Add(entry.InputId);
                    }

                    if (entry.InPort > 0 && !ActiveInPorts.Contains(entry.InPort))
                    {
                        ActiveInPorts.Add(entry.InPort);
                    }

                    if (entry.LocomotiveId != Guid.Empty && !ActiveLocomotiveIds.Contains(entry.LocomotiveId))
                    {
                        ActiveLocomotiveIds.Add(entry.LocomotiveId);
                    }

                    _pending.RemoveAt(i);
                    continue;
                }

                i++;
            }
        }

        public void ClearActive()
        {
            ActiveRuleIds.Clear();
            ActiveInputIds.Clear();
            ActiveInPorts.Clear();
            ActiveLocomotiveIds.Clear();
        }
    }
}
