// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.Feedback;

using Common.Configuration;
using Domain;
using Interface;
using Moba.Feedback.Base;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Describes a composed project feedback source so the counter service can reconcile instances in place.
/// </summary>
public sealed record FeedbackSourceBindingPlan(
    string SourceInstanceId,
    string DisplayName,
    FeedbackSourceType SourceType,
    string ConfigFingerprint,
    IReadOnlyList<FeedbackVehicleBinding> VehicleBindings,
    Func<IFeedbackSource> CreateSource,
    IReadOnlyList<FeedbackPortMapping>? PortMappings = null,
    Func<Action, bool>? EnqueueBusDispatch = null,
    string? OccupancyContributorKey = null,
    FeedbackSourceHealth? ConfigurationFault = null);

/// <summary>
/// Resolves active <see cref="IFeedbackSource"/> plans for a project from registered providers or the default Z21 fallback.
/// </summary>
public interface IFeedbackSourceComposer
{
    IReadOnlyList<FeedbackSourceBindingPlan> Compose(Project? project);
}

/// <summary>
/// Default <see cref="IFeedbackSourceComposer"/> resolving explicit <see cref="Project.FeedbackSources"/>
/// or synthesizing the 1:1 <see cref="Z21OccupancyFeedbackSource"/> when none are configured.
/// </summary>
public sealed class FeedbackSourceComposer : IFeedbackSourceComposer
{
    private readonly IZ21 _z21;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, IFeedbackSourceProvider> _providers;

    public FeedbackSourceComposer(
        IZ21 z21,
        AppSettings settings,
        IEnumerable<IFeedbackSourceProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(z21);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(providers);

        _z21 = z21;
        _settings = settings;
        _providers = new Dictionary<string, IFeedbackSourceProvider>(StringComparer.OrdinalIgnoreCase);

        foreach (var provider in providers)
        {
            if (provider is null || string.IsNullOrWhiteSpace(provider.ProviderKey))
            {
                continue;
            }

            _providers[provider.ProviderKey.Trim()] = provider;
        }

        // Always bind Z21 R-BUS to the runtime's own IZ21 lease rather than a global singleton.
        _providers[Z21OccupancyFeedbackSource.ProviderKeyName] = new Z21OccupancyFeedbackSourceProvider(_z21);
    }

    public IReadOnlyList<FeedbackSourceBindingPlan> Compose(Project? project)
    {
        var validLocomotiveIds = (project?.Locomotives ?? [])
            .Where(locomotive => locomotive is not null && locomotive.Id != Guid.Empty)
            .Select(locomotive => locomotive.Id)
            .ToHashSet();
        var vehicleBindings = (project?.FeedbackVehicleBindings ?? [])
            .Where(binding => binding is not null
                && (project is null || validLocomotiveIds.Contains(binding.LocomotiveId)))
            .ToArray();

        if (project is not null && project.FeedbackSources is null)
        {
            return
            [
                CreateFaultedPlan(
                    "feedback-sources#null",
                    "Feedback Sources",
                    FeedbackSourceType.Occupancy,
                    vehicleBindings,
                    "feedback.invalid_configuration",
                    "Project feedback source list must not be null.")
            ];
        }

        if (project is null || project.FeedbackSources.Count == 0)
        {
            return [ComposeDefaultZ21Plan(vehicleBindings)];
        }

        var plans = new List<FeedbackSourceBindingPlan>(project.FeedbackSources.Count);
        for (var i = 0; i < project.FeedbackSources.Count; i++)
        {
            if (project.FeedbackSources[i] is null)
            {
                plans.Add(CreateFaultedPlan(
                    $"feedback-source#null-{i}",
                    $"Feedback Source #{i + 1}",
                    FeedbackSourceType.Occupancy,
                    vehicleBindings,
                    "feedback.invalid_source_definition",
                    $"Project feedback source entry at index {i} must not be null."));
            }
        }

        var enabledSources = project.FeedbackSources
            .Where(source => source is not null && source.IsEnabled)
            .ToArray();
        var collidedPorts = FindUnapprovedSharedInPorts(enabledSources);
        var conflictingCrossDefinitionChannels = FindConflictingCrossDefinitionChannels(enabledSources);
        var seenInstanceIds = new HashSet<string>(StringComparer.Ordinal);

        var ordinal = 0;
        foreach (var definition in enabledSources)
        {
            ordinal++;
            var instanceId = definition.ResolveSourceInstanceId();
            var displayName = ResolveDisplayName(definition, ordinal);
            var providerKey = definition.ProviderKey?.Trim() ?? string.Empty;
            var isZ21RBus = string.Equals(providerKey, Z21OccupancyFeedbackSource.ProviderKeyName, StringComparison.OrdinalIgnoreCase);
            var validMappings = (definition.PortMappings ?? [])
                .Where(mapping => mapping is not null && mapping.InPort > 0)
                .Select(mapping => new FeedbackPortMapping
                {
                    TechnicalChannel = isZ21RBus
                        ? Z21OccupancyFeedbackSource.NormalizeChannelKey(mapping.TechnicalChannel)
                        : mapping.TechnicalChannel,
                    InPort = mapping.InPort,
                    AllowSharedInPort = mapping.AllowSharedInPort
                })
                .ToArray();

            if (!seenInstanceIds.Add(instanceId))
            {
                plans.Add(CreateFaultedPlan(
                    $"{instanceId}#duplicate-{plans.Count}",
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.duplicate_source_instance",
                    $"Duplicate feedback source instance '{instanceId}'.",
                    validMappings,
                    occupancyContributorKey: $"__faulted-dup__#{plans.Count}:{instanceId}"));
                continue;
            }

            var conflictingChannel = (definition.PortMappings ?? [])
                .Where(mapping => mapping is not null && !string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
                .Select(mapping => isZ21RBus
                    ? Z21OccupancyFeedbackSource.NormalizeChannelKey(mapping.TechnicalChannel)
                    : mapping.TechnicalChannel.Trim())
                .FirstOrDefault(channel => conflictingCrossDefinitionChannels.Contains((instanceId, channel.ToUpperInvariant())));
            if (conflictingChannel is not null)
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.duplicate_technical_channel",
                    $"Technical channel '{conflictingChannel}' is mapped by multiple enabled definitions for '{instanceId}'.",
                    validMappings));
                continue;
            }

            if (string.Equals(instanceId, Z21OccupancyFeedbackSource.DefaultSourceInstanceId, StringComparison.Ordinal) ||
                string.Equals(instanceId, "__simulated__", StringComparison.Ordinal) ||
                instanceId.StartsWith("__faulted-dup__#", StringComparison.Ordinal))
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.reserved_source_instance_id",
                    $"Feedback source instance ID '{instanceId}' is reserved for internal runtime use.",
                    validMappings));
                continue;
            }

            if (definition.PortMappings is null || definition.PortMappings.Any(mapping => mapping is null))
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.invalid_port_mapping",
                    $"Feedback source '{displayName}' contains an invalid null port mapping.",
                    validMappings));
                continue;
            }

            if (definition.PortMappings.Any(mapping => string.IsNullOrWhiteSpace(mapping.TechnicalChannel)))
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.invalid_technical_channel",
                    $"Feedback source '{displayName}' contains a port mapping without a technical channel.",
                    validMappings));
                continue;
            }

            if (isZ21RBus)
            {
                var invalidZ21Channel = definition.PortMappings
                    .Where(mapping => !string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
                    .Select(mapping => mapping.TechnicalChannel.Trim())
                    .FirstOrDefault(channel =>
                        !int.TryParse(channel, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                        || parsed < 1
                        || parsed > Protocol.Z21FeedbackParser.MaxInPort);
                if (invalidZ21Channel is not null)
                {
                    plans.Add(CreateFaultedPlan(
                        instanceId,
                        displayName,
                        definition.SourceType,
                        vehicleBindings,
                        "feedback.invalid_technical_channel",
                        $"Z21 R-BUS technical channel '{invalidZ21Channel}' on '{displayName}' must be an integer between 1 and {Protocol.Z21FeedbackParser.MaxInPort}.",
                        validMappings));
                    continue;
                }
            }

            var duplicateChannel = definition.PortMappings
                .Where(mapping => !string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
                .Select(mapping => isZ21RBus
                    ? Z21OccupancyFeedbackSource.NormalizeChannelKey(mapping.TechnicalChannel)
                    : mapping.TechnicalChannel.Trim())
                .GroupBy(channel => channel, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1)
                ?.Key;

            if (duplicateChannel is not null)
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.duplicate_technical_channel",
                    $"Technical channel '{duplicateChannel}' is mapped more than once on '{displayName}'.",
                    validMappings));
                continue;
            }

            var collidingForSource = definition.PortMappings
                .Where(mapping => mapping.InPort > 0 && collidedPorts.Contains(mapping.InPort))
                .Select(mapping => mapping.InPort)
                .Distinct()
                .Order()
                .ToArray();

            var nonCollidingMappings = collidingForSource.Length > 0
                ? definition.PortMappings
                    .Where(mapping => !collidedPorts.Contains(mapping.InPort))
                    .ToArray()
                : null;

            FeedbackSourceHealth? configurationFault = null;
            if (collidingForSource.Length > 0)
            {
                var portList = string.Join(", ", collidingForSource);
                var message = $"InPort {portList} is mapped by multiple sources without AllowSharedInPort=true on every mapping.";
                if (nonCollidingMappings!.Length == 0)
                {
                    plans.Add(CreateFaultedPlan(
                        instanceId,
                        displayName,
                        definition.SourceType,
                        vehicleBindings,
                        "feedback.shared_inport_collision",
                        message,
                        validMappings));
                    continue;
                }

                configurationFault = new FeedbackSourceHealth(
                    displayName,
                    FeedbackSourceConnectionState.Faulted,
                    "feedback.shared_inport_collision",
                    message);
            }

            if (string.IsNullOrEmpty(providerKey) || !_providers.TryGetValue(providerKey, out var provider))
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.unknown_provider",
                    $"Unknown feedback provider '{providerKey}'.",
                    validMappings));
                continue;
            }

            if (provider.SourceType != definition.SourceType)
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.provider_type_mismatch",
                    $"Provider '{providerKey}' produces '{provider.SourceType}', not '{definition.SourceType}'.",
                    validMappings));
                continue;
            }

            if (definition.CoalescingWindowMilliseconds < 0)
            {
                plans.Add(CreateFaultedPlan(
                    instanceId,
                    displayName,
                    definition.SourceType,
                    vehicleBindings,
                    "feedback.invalid_coalescing_window",
                    $"Feedback source '{displayName}' defines a negative coalescing window ({definition.CoalescingWindowMilliseconds} ms). Use 0 or a positive value.",
                    validMappings));
                continue;
            }

            var coalescing = TimeSpan.FromMilliseconds(definition.CoalescingWindowMilliseconds);
            var allNormalizedMappings = definition.PortMappings
                .Select(mapping => new FeedbackPortMapping
                {
                    TechnicalChannel = isZ21RBus
                        ? Z21OccupancyFeedbackSource.NormalizeChannelKey(mapping.TechnicalChannel)
                        : mapping.TechnicalChannel,
                    InPort = mapping.InPort,
                    AllowSharedInPort = mapping.AllowSharedInPort
                })
                .ToArray();
            var activeMappings = nonCollidingMappings is not null
                ? nonCollidingMappings
                    .Select(mapping => new FeedbackPortMapping
                    {
                        TechnicalChannel = isZ21RBus
                            ? Z21OccupancyFeedbackSource.NormalizeChannelKey(mapping.TechnicalChannel)
                            : mapping.TechnicalChannel,
                        InPort = mapping.InPort,
                        AllowSharedInPort = mapping.AllowSharedInPort
                    })
                    .ToArray()
                : allNormalizedMappings;
            var fingerprint = ComputeConfigFingerprint(
                instanceId,
                displayName,
                definition.SourceType,
                definition.IsEnabled,
                activeMappings,
                allNormalizedMappings,
                providerKey,
                coalescing,
                configurationFault);

            var config = new FeedbackSourceConfig(
                instanceId,
                displayName,
                definition.SourceType,
                providerKey,
                activeMappings,
                vehicleBindings,
                coalescing,
                fingerprint);

            Func<Action, bool>? enqueueBusDispatch = _z21 is Z21 concreteZ21
                && string.Equals(providerKey, Z21OccupancyFeedbackSource.ProviderKeyName, StringComparison.OrdinalIgnoreCase)
                ? concreteZ21.TryEnqueueRBusDispatch
                : null;

            plans.Add(new FeedbackSourceBindingPlan(
                instanceId,
                displayName,
                definition.SourceType,
                fingerprint,
                vehicleBindings,
                () => provider.Create(config),
                allNormalizedMappings,
                enqueueBusDispatch,
                OccupancyContributorKey: null,
                ConfigurationFault: configurationFault));
        }

        return plans;
    }

    private FeedbackSourceBindingPlan ComposeDefaultZ21Plan(IReadOnlyList<FeedbackVehicleBinding> vehicleBindings)
    {
        var count = Math.Max(0, _settings.Counter.CountOfFeedbackPoints);
        var mappings = new List<FeedbackPortMapping>(count);
        for (uint inPort = 1; inPort <= count; inPort++)
        {
            mappings.Add(new FeedbackPortMapping
            {
                TechnicalChannel = inPort.ToString(CultureInfo.InvariantCulture),
                InPort = inPort,
                AllowSharedInPort = false
            });
        }

        const string fingerprint = "default-z21-rbus:v1";
        var config = new FeedbackSourceConfig(
            Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
            Z21OccupancyFeedbackSource.DefaultDisplayName,
            FeedbackSourceType.Occupancy,
            Z21OccupancyFeedbackSource.ProviderKeyName,
            mappings,
            vehicleBindings,
            TimeSpan.Zero,
            fingerprint);

        Func<Action, bool>? enqueueBusDispatch = _z21 is Z21 concreteZ21
            ? concreteZ21.TryEnqueueRBusDispatch
            : null;

        return new FeedbackSourceBindingPlan(
            Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
            Z21OccupancyFeedbackSource.DefaultDisplayName,
            FeedbackSourceType.Occupancy,
            fingerprint,
            vehicleBindings,
            () => new Z21OccupancyFeedbackSource(_z21, config, isDefaultOneToOne: true),
            mappings,
            enqueueBusDispatch);
    }

    private static HashSet<(string InstanceId, string ChannelUpper)> FindConflictingCrossDefinitionChannels(
        FeedbackSourceDefinition[] enabledSources)
    {
        var definitionIndicesByChannel = new Dictionary<(string InstanceId, string ChannelUpper), HashSet<int>>();
        for (var i = 0; i < enabledSources.Length; i++)
        {
            var source = enabledSources[i];
            if (source.PortMappings is null)
            {
                continue;
            }

            var instanceId = source.ResolveSourceInstanceId();
            var isZ21RBus = string.Equals(
                source.ProviderKey?.Trim(),
                Z21OccupancyFeedbackSource.ProviderKeyName,
                StringComparison.OrdinalIgnoreCase);

            foreach (var mapping in source.PortMappings)
            {
                if (mapping is null || string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
                {
                    continue;
                }

                var normalized = isZ21RBus
                    ? Z21OccupancyFeedbackSource.NormalizeChannelKey(mapping.TechnicalChannel)
                    : mapping.TechnicalChannel.Trim();
                var key = (instanceId, normalized.ToUpperInvariant());
                if (!definitionIndicesByChannel.TryGetValue(key, out var indices))
                {
                    indices = [];
                    definitionIndicesByChannel[key] = indices;
                }

                indices.Add(i);
            }
        }

        return definitionIndicesByChannel
            .Where(pair => pair.Value.Count > 1)
            .Select(pair => pair.Key)
            .ToHashSet();
    }

    private static HashSet<uint> FindUnapprovedSharedInPorts(FeedbackSourceDefinition[] enabledSources)
    {
        var mappingsByPort = new Dictionary<uint, List<FeedbackPortMapping>>();
        foreach (var source in enabledSources)
        {
            if (source.PortMappings is null)
            {
                continue;
            }

            foreach (var mapping in source.PortMappings)
            {
                if (mapping is null || mapping.InPort == 0)
                {
                    continue;
                }

                if (!mappingsByPort.TryGetValue(mapping.InPort, out var list))
                {
                    list = [];
                    mappingsByPort[mapping.InPort] = list;
                }

                list.Add(mapping);
            }
        }

        var collided = new HashSet<uint>();
        foreach (var (inPort, mappings) in mappingsByPort)
        {
            if (mappings.Count > 1 && mappings.Any(mapping => !mapping.AllowSharedInPort))
            {
                collided.Add(inPort);
            }
        }

        return collided;
    }

    private static string ResolveDisplayName(FeedbackSourceDefinition definition, int ordinal)
    {
        if (!string.IsNullOrWhiteSpace(definition.Name))
        {
            return definition.Name.Trim();
        }

        if (!string.IsNullOrWhiteSpace(definition.SourceInstanceId))
        {
            return definition.SourceInstanceId.Trim();
        }

        var typeLabel = definition.SourceType switch
        {
            FeedbackSourceType.Occupancy => "Occupancy",
            FeedbackSourceType.Rfid => "RFID",
            FeedbackSourceType.Camera => "Camera",
            _ => "Feedback"
        };
        return $"{typeLabel} #{ordinal}";
    }

    private static FeedbackSourceBindingPlan CreateFaultedPlan(
        string instanceId,
        string displayName,
        FeedbackSourceType sourceType,
        IReadOnlyList<FeedbackVehicleBinding> vehicleBindings,
        string errorCode,
        string errorMessage,
        IReadOnlyList<FeedbackPortMapping>? portMappings = null,
        string? occupancyContributorKey = null)
    {
        var builder = new StringBuilder("fault:")
            .Append((int)sourceType).Append('|');
        AppendLengthPrefixed(builder, displayName);
        AppendLengthPrefixed(builder, errorCode);
        AppendLengthPrefixed(builder, errorMessage);
        AppendPortMappings(builder, portMappings ?? []);
        var fingerprint = builder.ToString();
        var health = new FeedbackSourceHealth(displayName, FeedbackSourceConnectionState.Faulted, errorCode, errorMessage);
        return new FeedbackSourceBindingPlan(
            instanceId,
            displayName,
            sourceType,
            fingerprint,
            vehicleBindings,
            () => new NullFeedbackSource(instanceId, displayName, sourceType, health),
            portMappings,
            EnqueueBusDispatch: null,
            OccupancyContributorKey: occupancyContributorKey);
    }

    private static string ComputeConfigFingerprint(
        string instanceId,
        string displayName,
        FeedbackSourceType sourceType,
        bool isEnabled,
        IReadOnlyList<FeedbackPortMapping> activeMappings,
        IReadOnlyList<FeedbackPortMapping> allMappings,
        string providerKey,
        TimeSpan coalescing,
        FeedbackSourceHealth? configurationFault = null)
    {
        var builder = new StringBuilder();
        AppendLengthPrefixed(builder, instanceId);
        AppendLengthPrefixed(builder, displayName);
        builder.Append((int)sourceType).Append('|');
        AppendLengthPrefixed(builder, providerKey);
        AppendLengthPrefixed(builder, configurationFault?.ErrorCode);
        AppendLengthPrefixed(builder, configurationFault?.ErrorMessage);
        builder.Append(isEnabled ? '1' : '0').Append('|')
            .Append(coalescing.Ticks).Append('|');
        AppendPortMappings(builder, activeMappings);
        builder.Append("ALL|");
        AppendPortMappings(builder, allMappings);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash);
    }

    private static void AppendPortMappings(StringBuilder builder, IReadOnlyList<FeedbackPortMapping> portMappings)
    {
        foreach (var mapping in portMappings
                     .OrderBy(m => m.InPort)
                     .ThenBy(m => m.TechnicalChannel, StringComparer.Ordinal))
        {
            AppendLengthPrefixed(builder, mapping.TechnicalChannel?.Trim());
            builder.Append(mapping.InPort).Append(':')
                .Append(mapping.AllowSharedInPort ? 'S' : 'E')
                .Append('|');
        }
    }

    private static void AppendLengthPrefixed(StringBuilder builder, string? value)
    {
        var text = value ?? string.Empty;
        builder.Append(text.Length.ToString(CultureInfo.InvariantCulture))
            .Append(':')
            .Append(text)
            .Append(';');
    }
}
