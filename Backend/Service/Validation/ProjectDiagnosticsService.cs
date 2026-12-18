// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.Validation;

using Common.Configuration;
using Domain;
using Feedback;
using Interface;
using Moba.Feedback.Base;
using System.Globalization;

public enum ProjectDiagnosticSeverity
{
    Information,
    Warning,
    Error
}

/// <summary>
/// One current, actionable project finding. Unlike application logs, diagnostics describe
/// the present project state and can therefore be refreshed and de-duplicated by a stable ID.
/// </summary>
public sealed record ProjectDiagnostic(
    string Id,
    ProjectDiagnosticSeverity Severity,
    string Source,
    string Message,
    IReadOnlyList<Guid> TargetIds)
{
    /// <summary>The stable relationship rule, separate from this occurrence's Id.</summary>
    public string? RuleCode { get; init; }

    /// <summary>Typed copied train-entry location; no identity is recovered from Message.</summary>
    public LocomotiveTrainLocation? Location { get; init; }

    /// <summary>Runtime observation time when this finding came from an explicit usage query.</summary>
    public DateTimeOffset? ObservedAtUtc { get; init; }

    /// <summary>Typed analysis coverage status, kept visible independently of severity filters.</summary>
    public LocomotiveTrainCoverage? Coverage { get; init; }

    public string SeverityLabel => Severity switch
    {
        ProjectDiagnosticSeverity.Error => "Error",
        ProjectDiagnosticSeverity.Warning => "Warning",
        _ => "Information"
    };
}

public interface IProjectDiagnosticsService
{
    IReadOnlyList<ProjectDiagnostic> Analyze(Project? project);
}

/// <summary>
/// Aggregates platform-neutral project validation into one structured output model.
/// Additional page-specific analyzers can be composed here without coupling the shell to those pages.
/// </summary>
public sealed class ProjectDiagnosticsService(
    IDigitalAddressConflictDetector addressDetector,
    IInterlockingDefinitionValidator interlockingValidator,
    ILocomotiveTrainReferenceAnalyzer locomotiveTrainReferences,
    AppSettings settings,
    IEnumerable<IFeedbackSourceProvider>? feedbackProviders = null)
    : IProjectDiagnosticsService
{
    private readonly IDigitalAddressConflictDetector _addressDetector =
        addressDetector ?? throw new ArgumentNullException(nameof(addressDetector));
    private readonly IInterlockingDefinitionValidator _interlockingValidator =
        interlockingValidator ?? throw new ArgumentNullException(nameof(interlockingValidator));
    private readonly ILocomotiveTrainReferenceAnalyzer _locomotiveTrainReferences =
        locomotiveTrainReferences ?? throw new ArgumentNullException(nameof(locomotiveTrainReferences));
    private readonly AppSettings _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly Dictionary<string, FeedbackSourceType> _knownProviders =
        BuildKnownProviders(feedbackProviders);

    public IReadOnlyList<ProjectDiagnostic> Analyze(Project? project)
    {
        if (project is null)
            return [];

        var diagnostics = new List<ProjectDiagnostic>();
        AddAddressDiagnostics(project, diagnostics);
        AddInterlockingDiagnostics(project, diagnostics);
        AddTrackPlanFeedbackDiagnostics(project, diagnostics);
        AddFeedbackSourceDiagnostics(project, diagnostics);
        var references = _locomotiveTrainReferences.Analyze(project, LocomotiveTrainSource.EditedProjectData);
        diagnostics.AddRange(references.Findings.Where(finding => finding.IsMissingReference)
            .Select(finding => FromLocomotiveTrainReference(finding)));
        if (references.Coverage.State == LocomotiveTrainCoverageState.Unknown)
            diagnostics.Add(new($"ltu:scope:{project.Id:N}", ProjectDiagnosticSeverity.Information, "Edited project data",
                $"Locomotive train references: Unknown ({references.Coverage.Reason}).", [project.Id])
            {
                Coverage = references.Coverage
            });

        return diagnostics
            .OrderBy(diagnostic => SeverityOrder(diagnostic.Severity))
            .ThenBy(diagnostic => diagnostic.Source, StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Maps the same copied relationship to Messages without parsing its English text.</summary>
    public static ProjectDiagnostic FromLocomotiveTrainReference(
        LocomotiveTrainFinding finding, DateTimeOffset? observedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var location = finding.Location;
        var source = location.Source == LocomotiveTrainSource.EditedProjectData ? "Edited project data" : "Loaded runtime definition";
        return new(finding.FindingId,
            finding.IsMissingReference ? ProjectDiagnosticSeverity.Error : ProjectDiagnosticSeverity.Information,
            $"{source}: {location.ProjectName}",
            $"{finding.Message} - locomotive {location.TargetId:D}, {location.FieldPath}",
            [location.ProjectId, location.TrainId, location.TargetId])
        {
            RuleCode = finding.RuleCode,
            Location = location,
            ObservedAtUtc = observedAtUtc
        };
    }

    private void AddAddressDiagnostics(Project project, List<ProjectDiagnostic> diagnostics)
    {
        foreach (var finding in _addressDetector.Detect(project).Findings)
        {
            var severity = finding.Kind switch
            {
                DigitalAddressFindingKind.OutOfRange => ProjectDiagnosticSeverity.Error,
                DigitalAddressFindingKind.UnknownMultiplexerMapping => ProjectDiagnosticSeverity.Warning,
                DigitalAddressFindingKind.Conflict when finding.Domain == DigitalAddressDomain.Feedback =>
                    ProjectDiagnosticSeverity.Error,
                DigitalAddressFindingKind.Conflict => ProjectDiagnosticSeverity.Warning,
                _ => ProjectDiagnosticSeverity.Information
            };

            diagnostics.Add(new ProjectDiagnostic(
                $"address:{finding.Id}",
                severity,
                SourceFor(finding.Domain),
                finding.Message,
                finding.Owners.Select(owner => owner.Id).Distinct().Order().ToArray()));
        }
    }

    private void AddInterlockingDiagnostics(
        Project project,
        List<ProjectDiagnostic> diagnostics)
    {
        foreach (var finding in _interlockingValidator.Validate(project).Findings)
        {
            diagnostics.Add(new ProjectDiagnostic(
                $"interlocking:{finding.Id}",
                finding.Severity == InterlockingValidationSeverity.Error
                    ? ProjectDiagnosticSeverity.Error
                    : ProjectDiagnosticSeverity.Warning,
                "Interlocking",
                finding.Message,
                new[] { finding.EntityId }.Concat(finding.RelatedIds).Distinct().Order().ToArray()));
        }
    }

    private static void AddTrackPlanFeedbackDiagnostics(
        Project project,
        List<ProjectDiagnostic> diagnostics)
    {
        var configuredSegments = project.TrackPlan?.Segments
            .Where(segment => segment.InPort.HasValue)
            .ToArray() ?? [];

        foreach (var segment in configuredSegments.Where(segment => segment.InPort <= 0))
        {
            diagnostics.Add(new ProjectDiagnostic(
                $"track-plan:feedback:invalid:{segment.Id:N}",
                ProjectDiagnosticSeverity.Error,
                "Track plan",
                $"Feedback point on track '{segment.Code}' must use a positive InPort.",
                [segment.Id]));
        }

        foreach (var group in configuredSegments
                     .Where(segment => segment.InPort > 0)
                     .GroupBy(segment => segment.InPort!.Value)
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key))
        {
            var ids = group.Select(segment => segment.Id).Distinct().Order().ToArray();
            diagnostics.Add(new ProjectDiagnostic(
                $"track-plan:feedback:duplicate:{group.Key}:{string.Join(",", ids.Select(id => id.ToString("N")))}",
                ProjectDiagnosticSeverity.Error,
                "Track plan",
                $"InPort {group.Key} is assigned to {ids.Length} feedback points. Each feedback point needs a unique InPort.",
                ids));
        }
    }

    private void AddFeedbackSourceDiagnostics(
        Project project,
        List<ProjectDiagnostic> diagnostics)
    {
        if (project.FeedbackSources is null)
        {
            diagnostics.Add(new ProjectDiagnostic(
                "feedback:sources:null",
                ProjectDiagnosticSeverity.Error,
                "Feedback",
                "Project feedback source list must not be null.",
                [project.Id])
            {
                RuleCode = "FB009"
            });
            return;
        }

        for (var i = 0; i < project.FeedbackSources.Count; i++)
        {
            if (project.FeedbackSources[i] is null)
            {
                diagnostics.Add(new ProjectDiagnostic(
                    $"feedback:source:null:{i}",
                    ProjectDiagnosticSeverity.Error,
                    "Feedback",
                    $"Project feedback source entry at index {i} must not be null.",
                    [project.Id])
                {
                    RuleCode = "FB009"
                });
            }
        }

        var nonNullSources = project.FeedbackSources
            .Where(source => source is not null)
            .ToArray();

        foreach (var duplicateSourceGroup in nonNullSources
                     .GroupBy(source => source.ResolveSourceInstanceId(), StringComparer.Ordinal)
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var ids = duplicateSourceGroup.Select(source => source.Id).Distinct().Order().ToArray();
            diagnostics.Add(new ProjectDiagnostic(
                $"feedback:source:duplicate:{duplicateSourceGroup.Key}",
                ProjectDiagnosticSeverity.Error,
                "Feedback",
                $"Feedback source instance ID '{duplicateSourceGroup.Key}' is configured {duplicateSourceGroup.Count()} times.",
                ids)
            {
                RuleCode = "FB009"
            });
        }

        var channelEntries = new List<(string InstanceId, string Channel, FeedbackSourceDefinition Source)>();
        var configuredLimit = Math.Max(0, _settings.Counter.CountOfFeedbackPoints);

        foreach (var source in nonNullSources)
        {
            var instanceId = source.ResolveSourceInstanceId();
            var displayName = string.IsNullOrWhiteSpace(source.Name) ? instanceId : source.Name.Trim();
            var providerKey = source.ProviderKey?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(providerKey) || !_knownProviders.TryGetValue(providerKey, out var expectedType))
            {
                diagnostics.Add(new ProjectDiagnostic(
                    $"feedback:provider:unknown:{source.Id:N}",
                    ProjectDiagnosticSeverity.Error,
                    "Feedback",
                    $"Feedback source '{displayName}' references unknown provider '{providerKey}'.",
                    [source.Id])
                {
                    RuleCode = "FB004"
                });
            }
            else if (expectedType != source.SourceType)
            {
                diagnostics.Add(new ProjectDiagnostic(
                    $"feedback:provider:type-mismatch:{source.Id:N}",
                    ProjectDiagnosticSeverity.Error,
                    "Feedback",
                    $"Feedback source '{displayName}' uses provider '{providerKey}' ({expectedType}), which does not match configured type '{source.SourceType}'.",
                    [source.Id])
                {
                    RuleCode = "FB005"
                });
            }

            if (source.CoalescingWindowMilliseconds < 0)
            {
                diagnostics.Add(new ProjectDiagnostic(
                    $"feedback:coalescing:negative:{source.Id:N}",
                    ProjectDiagnosticSeverity.Error,
                    "Feedback",
                    $"Feedback source '{displayName}' defines a negative coalescing window ({source.CoalescingWindowMilliseconds} ms).",
                    [source.Id])
                {
                    RuleCode = "FB011"
                });
            }

            if (source.PortMappings is null)
            {
                continue;
            }

            for (var index = 0; index < source.PortMappings.Count; index++)
            {
                var mapping = source.PortMappings[index];
                if (mapping is null)
                {
                    diagnostics.Add(new ProjectDiagnostic(
                        $"feedback:port:null:{source.Id:N}:{index}",
                        ProjectDiagnosticSeverity.Error,
                        "Feedback",
                        $"Feedback source '{displayName}' contains an empty port mapping entry.",
                        [source.Id])
                    {
                        RuleCode = "FB001"
                    });
                    continue;
                }
                if (string.IsNullOrWhiteSpace(mapping.TechnicalChannel))
                {
                    diagnostics.Add(new ProjectDiagnostic(
                        $"feedback:channel:empty:{source.Id:N}:{index}",
                        ProjectDiagnosticSeverity.Error,
                        "Feedback",
                        $"Feedback source '{displayName}' has a port mapping without a technical channel.",
                        [source.Id])
                    {
                        RuleCode = "FB006"
                    });
                }
                else
                {
                    var trimmedChannel = mapping.TechnicalChannel.Trim();
                    var isZ21RBus = string.Equals(providerKey, Z21OccupancyFeedbackSource.ProviderKeyName, StringComparison.OrdinalIgnoreCase);
                    if (isZ21RBus
                        && (!int.TryParse(trimmedChannel, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawChannel)
                            || rawChannel < 1
                            || rawChannel > Protocol.Z21FeedbackParser.MaxInPort))
                    {
                        diagnostics.Add(new ProjectDiagnostic(
                            $"feedback:channel:invalid-z21:{source.Id:N}:{index}",
                            ProjectDiagnosticSeverity.Error,
                            "Feedback",
                            $"Feedback source '{displayName}' maps invalid Z21 R-BUS channel '{mapping.TechnicalChannel}'. Technical channels for '{Z21OccupancyFeedbackSource.ProviderKeyName}' must be integers between 1 and {Protocol.Z21FeedbackParser.MaxInPort}.",
                            [source.Id])
                        {
                            RuleCode = "FB009"
                        });
                    }
                    else
                    {
                        var normalizedChannel = isZ21RBus
                            ? Z21OccupancyFeedbackSource.NormalizeChannelKey(trimmedChannel)
                            : trimmedChannel;
                        channelEntries.Add((instanceId, normalizedChannel, source));
                    }
                }

                if (mapping.InPort == 0)
                {
                    diagnostics.Add(new ProjectDiagnostic(
                        $"feedback:port:invalid:{source.Id:N}:{index}",
                        ProjectDiagnosticSeverity.Error,
                        "Feedback",
                        $"Feedback source '{displayName}' maps technical channel '{mapping.TechnicalChannel}' to InPort 0. InPort must be >= 1.",
                        [source.Id])
                    {
                        RuleCode = "FB001"
                    });
                }
                else if (mapping.InPort > configuredLimit)
                {
                    diagnostics.Add(new ProjectDiagnostic(
                        $"feedback:port:exceeds-host-limit:{source.Id:N}:{mapping.InPort}:{index}",
                        ProjectDiagnosticSeverity.Warning,
                        "Feedback",
                        $"InPort {mapping.InPort} on feedback source '{displayName}' exceeds this host's configured limit of {configuredLimit} feedback points (Counter.CountOfFeedbackPoints).",
                        [source.Id])
                    {
                        RuleCode = "FB007"
                    });
                }
            }
        }

        foreach (var group in channelEntries
                     .GroupBy(entry => (entry.InstanceId, ChannelUpper: entry.Channel.ToUpperInvariant()))
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key.InstanceId, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.ChannelUpper, StringComparer.Ordinal))
        {
            var ids = group.Select(entry => entry.Source.Id).Distinct().Order().ToArray();
            var sampleChannel = group.First().Channel;
            diagnostics.Add(new ProjectDiagnostic(
                $"feedback:channel:duplicate:{group.Key.InstanceId}:{group.Key.ChannelUpper}",
                ProjectDiagnosticSeverity.Error,
                "Feedback",
                $"Technical channel '{sampleChannel}' is mapped {group.Count()} times on feedback source '{group.Key.InstanceId}'. Each (SourceInstanceId, TechnicalChannel) key must be unique.",
                ids)
            {
                RuleCode = "FB002"
            });
        }

        foreach (var group in nonNullSources
                     .Where(source => source.IsEnabled && source.PortMappings is not null)
                     .SelectMany(source => source.PortMappings
                         .Where(mapping => mapping is not null && mapping.InPort > 0)
                         .Select(mapping => (Source: source, Mapping: mapping)))
                     .GroupBy(item => item.Mapping.InPort)
                     .Where(group => group.Count() > 1 && group.Any(item => !item.Mapping.AllowSharedInPort))
                     .OrderBy(group => group.Key))
        {
            var ids = group.Select(item => item.Source.Id).Distinct().Order().ToArray();
            var sourceNames = string.Join(", ", group
                .Select(item => string.IsNullOrWhiteSpace(item.Source.Name)
                    ? item.Source.ResolveSourceInstanceId()
                    : item.Source.Name.Trim())
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal));

            diagnostics.Add(new ProjectDiagnostic(
                $"feedback:port:shared-collision:{group.Key}:{string.Join(",", ids.Select(id => id.ToString("N")))}",
                ProjectDiagnosticSeverity.Error,
                "Feedback",
                $"InPort {group.Key} is mapped by multiple feedback entries ({sourceNames}) without AllowSharedInPort=true on every mapping.",
                ids)
            {
                RuleCode = "FB003"
            });
        }

        var knownLocomotives = project.Locomotives.Select(locomotive => locomotive.Id).ToHashSet();
        foreach (var binding in (project.FeedbackVehicleBindings ?? []).Where(binding => binding is not null))
        {
            if (binding.LocomotiveId != Guid.Empty && knownLocomotives.Contains(binding.LocomotiveId))
            {
                continue;
            }

            Guid[] targets = binding.LocomotiveId == Guid.Empty
                ? [binding.Id]
                : new[] { binding.Id, binding.LocomotiveId }.Distinct().Order().ToArray();

            diagnostics.Add(new ProjectDiagnostic(
                $"feedback:binding:missing-locomotive:{binding.Id:N}",
                ProjectDiagnosticSeverity.Error,
                "Feedback",
                $"Feedback vehicle binding '{binding.RawIdentifier}' references missing locomotive {binding.LocomotiveId:D}.",
                targets)
            {
                RuleCode = "FB008"
            });
        }

        foreach (var journey in (project.Journeys ?? []).Where(journey => journey is not null))
        {
            foreach (var journeyEvent in (journey.EventPlan?.Events ?? []).Where(ev => ev is not null))
            {
                if (journeyEvent.RequiredLocomotiveId is not { } requiredLocomotiveId)
                {
                    continue;
                }

                if (requiredLocomotiveId != Guid.Empty && knownLocomotives.Contains(requiredLocomotiveId))
                {
                    continue;
                }

                Guid[] targets = requiredLocomotiveId == Guid.Empty
                    ? [journey.Id, journeyEvent.Id]
                    : new[] { journey.Id, journeyEvent.Id, requiredLocomotiveId }.Distinct().Order().ToArray();

                diagnostics.Add(new ProjectDiagnostic(
                    $"feedback:journey-event:missing-locomotive:{journey.Id:N}:{journeyEvent.Id:N}",
                    ProjectDiagnosticSeverity.Error,
                    "Feedback",
                    $"Journey '{journey.Name}' event for InPort {journeyEvent.InPort} filters on missing locomotive {requiredLocomotiveId:D}.",
                    targets)
                {
                    RuleCode = "FB010"
                });
            }
        }
    }

    private static Dictionary<string, FeedbackSourceType> BuildKnownProviders(
        IEnumerable<IFeedbackSourceProvider>? feedbackProviders)
    {
        var providers = new Dictionary<string, FeedbackSourceType>(StringComparer.OrdinalIgnoreCase)
        {
            [Z21OccupancyFeedbackSource.ProviderKeyName] = FeedbackSourceType.Occupancy,
            [SimulatedRfidFeedbackSource.ProviderKeyName] = FeedbackSourceType.Rfid,
            [SimulatedCameraFeedbackSource.ProviderKeyName] = FeedbackSourceType.Camera
        };

        if (feedbackProviders is null)
        {
            return providers;
        }

        foreach (var provider in feedbackProviders)
        {
            if (provider is null || string.IsNullOrWhiteSpace(provider.ProviderKey))
            {
                continue;
            }

            providers[provider.ProviderKey.Trim()] = provider.SourceType;
        }

        return providers;
    }

    private static string SourceFor(DigitalAddressDomain domain) => domain switch
    {
        DigitalAddressDomain.Locomotive => "Locomotives",
        DigitalAddressDomain.Accessory => "Interlocking",
        DigitalAddressDomain.Feedback => "Interlocking",
        _ => "Project"
    };

    private static int SeverityOrder(ProjectDiagnosticSeverity severity) => severity switch
    {
        ProjectDiagnosticSeverity.Error => 0,
        ProjectDiagnosticSeverity.Warning => 1,
        _ => 2
    };
}
