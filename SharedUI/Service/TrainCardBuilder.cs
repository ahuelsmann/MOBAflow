// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Service;

using System.Globalization;
using Moba.Backend.Interface;
using Moba.Domain;
using Moba.Domain.Enum;

/// <summary>
/// Availability of the edited source definition when a train consist card snapshot was captured.
/// </summary>
public enum TrainCardSourceState
{
    /// <summary>The selected project and train were verified in the owning solution and occurrences were read.</summary>
    Available,

    /// <summary>Selection membership or the occurrence list was missing, stale, or unreadable (not an empty consist).</summary>
    Unavailable
}

/// <summary>
/// Structured classification for source-level and position-level train consist card diagnostics.
/// </summary>
public enum TrainCardDiagnosticKind
{
    /// <summary>The selected project, train, or occurrence collection is absent, stale, or unreadable.</summary>
    UnavailableSource,

    /// <summary>Project or train identifier is empty (<see cref="Guid.Empty"/>).</summary>
    InvalidSourceIdentity,

    /// <summary>Project or train identifier is duplicated within its containing collection.</summary>
    AmbiguousSourceIdentity,

    /// <summary>Declared vehicle kind and non-empty ID matched zero records in the selected project.</summary>
    MissingReference,

    /// <summary>Declared vehicle kind and non-empty ID matched multiple records in the selected project.</summary>
    AmbiguousReference,

    /// <summary>Occurrence slot is null, vehicle ID is empty, vehicle kind is undefined, or target library is unreadable.</summary>
    InvalidReference
}

/// <summary>
/// Typed source coordinates for a train consist card diagnostic without parsing English display text.
/// </summary>
/// <param name="SourceScope">Copied source provenance scope.</param>
/// <param name="ProjectId">Observed project GUID from the edited source.</param>
/// <param name="TrainId">Observed train GUID from the edited source.</param>
/// <param name="OccurrenceIndex">Zero-based index in <c>Train.Vehicles</c>, or <c>null</c> for header-level diagnostics.</param>
/// <param name="FieldPath">Stable source path (for example <c>vehicles[0].vehicleId</c>, <c>vehicles[0].vehicleKind</c>, or <c>vehicles[0]</c>).</param>
/// <param name="TargetKind">Declared vehicle kind when applicable.</param>
/// <param name="TargetId">Observed target vehicle GUID when applicable.</param>
public sealed record TrainCardDiagnosticLocation(
    string SourceScope,
    Guid ProjectId,
    Guid TrainId,
    int? OccurrenceIndex,
    string FieldPath,
    TrainVehicleKind? TargetKind = null,
    Guid? TargetId = null)
{
    /// <summary>Gets the one-based displayed vehicle position when <see cref="OccurrenceIndex"/> is present.</summary>
    public int? VehiclePosition => OccurrenceIndex.HasValue ? OccurrenceIndex.Value + 1 : null;
}

/// <summary>
/// Immutable diagnostic attached to a card header or a single consist position.
/// </summary>
/// <param name="Kind">Structured diagnostic category.</param>
/// <param name="Message">User-facing English diagnostic explanation.</param>
/// <param name="Location">Typed source coordinates.</param>
/// <param name="AssociatedRuleCode">Compatible Messages rule code (<c>LTU002</c> only for unambiguous missing locomotives).</param>
/// <param name="AssociatedFindingId">Compatible Messages finding identifier when <paramref name="AssociatedRuleCode"/> is set.</param>
public sealed record TrainCardDiagnostic(
    TrainCardDiagnosticKind Kind,
    string Message,
    TrainCardDiagnosticLocation Location,
    string? AssociatedRuleCode = null,
    string? AssociatedFindingId = null);

/// <summary>
/// Immutable copied presentation row for one occurrence in <c>Train.Vehicles</c>.
/// </summary>
public sealed record TrainCardPosition(
    int SourceIndex,
    int Position,
    Guid? VehicleId,
    TrainVehicleKind? VehicleKind,
    bool IsValid,
    string Name,
    string KindLabel,
    string IdentityText,
    bool IsReversed,
    uint? ConfiguredDccAddress,
    string? DccAddressText,
    IReadOnlyList<TrainCardDiagnostic> Diagnostics,
    string? PhotoPath = null)
{
    /// <summary>Gets whether a stored photo reference was copied for this position (it may still be unreadable at presentation time).</summary>
    public bool HasPhoto => !string.IsNullOrWhiteSpace(PhotoPath);

    /// <summary>Gets textual reversed-orientation indicator, or <c>null</c> when standard orientation is used.</summary>
    public string? OrientationText => IsReversed ? TrainCardBuilder.ReversedText : null;

    /// <summary>Gets whether this position carries any diagnostic message.</summary>
    public bool HasDiagnostics => Diagnostics.Count > 0;
}

/// <summary>
/// Immutable, self-contained presentation snapshot of a planned train consist from edited Solution data.
/// </summary>
public sealed record TrainCardSnapshot(
    Guid ProjectId,
    Guid TrainId,
    string ProjectName,
    string TrainName,
    DateTimeOffset CreatedAt,
    string SourceLabel,
    string NonCertificationNotice,
    TrainCardSourceState SourceState,
    IReadOnlyList<TrainCardDiagnostic> SourceDiagnostics,
    IReadOnlyList<TrainCardPosition> Positions)
{
    /// <summary>Gets whether the source was successfully read and contains zero vehicle positions.</summary>
    public bool IsEmptyConsist => SourceState == TrainCardSourceState.Available && Positions.Count == 0;

    /// <summary>Gets the unambiguous formatted creation timestamp with explicit UTC offset.</summary>
    public string FormattedCreatedAt => CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    /// <summary>Gets full project identity text for the reading surface and page-1 header.</summary>
    public string ProjectIdentityText => $"Project: {ProjectName} · ID {ProjectId:D}";

    /// <summary>Gets full train identity text for the reading surface and page-1 header.</summary>
    public string TrainIdentityText => $"Train: {TrainName} · ID {TrainId:D}";
}

/// <summary>
/// Copies an edited project/train definition into an immutable <see cref="TrainCardSnapshot"/> without I/O or mutation.
/// </summary>
public interface ITrainCardBuilder
{
    /// <summary>
    /// Materializes a read-only train consist card snapshot from the edited solution, selected project, and selected train.
    /// </summary>
    TrainCardSnapshot Build(
        Solution? solution,
        Project? selectedProject,
        Train? selectedTrain,
        DateTimeOffset createdAt);
}

/// <summary>
/// Stateless edited-model snapshot builder with strict project-local typed lookup and positional diagnostics.
/// </summary>
public sealed class TrainCardBuilder : ITrainCardBuilder
{
    /// <summary>Required provenance label for edited Solution data.</summary>
    public const string PlannedSourceLabel = "Planned consist · Edited Solution data";

    /// <summary>Required non-certification disclosure for screen and paper representations.</summary>
    public const string NonCertificationText =
        "Planned definition only — certifies neither the physical train on the layout nor active runtime or decoder state.";

    /// <summary>Required text shown for locomotives without a configured DCC address.</summary>
    public const string DccNotConfiguredText = "DCC not configured";

    /// <summary>Required text shown when an occurrence has <see cref="Vehicle.IsReversed"/> set.</summary>
    public const string ReversedText = "Reversed";

    /// <summary>Display fallback when a project has a blank name.</summary>
    public const string UnnamedProjectLabel = "(Unnamed project)";

    /// <summary>Display fallback when a train has a blank name.</summary>
    public const string UnnamedTrainLabel = "(Unnamed train)";

    /// <summary>Display fallback when a resolved vehicle has a blank name.</summary>
    public const string UnnamedVehicleLabel = "(Unnamed vehicle)";

    /// <inheritdoc />
    public TrainCardSnapshot Build(
        Solution? solution,
        Project? selectedProject,
        Train? selectedTrain,
        DateTimeOffset createdAt)
    {
        var projectId = selectedProject?.Id ?? Guid.Empty;
        var trainId = selectedTrain?.Id ?? Guid.Empty;
        var projectName = CopyDisplayName(selectedProject?.Name, UnnamedProjectLabel);
        var trainName = CopyDisplayName(selectedTrain?.Name, UnnamedTrainLabel);

        if (solution is null || selectedProject is null || selectedTrain is null)
        {
            return CreateUnavailableSnapshot(
                projectId,
                trainId,
                projectName,
                trainName,
                createdAt,
                fieldPath: "selection",
                message: "No active edited project and train selection is available to build a planned consist card.");
        }

        if (solution.Projects is null || !ContainsReference(solution.Projects, selectedProject))
        {
            return CreateUnavailableSnapshot(
                projectId,
                trainId,
                projectName,
                trainName,
                createdAt,
                fieldPath: "projects",
                message: "The selected project is stale and is no longer a member of the active Solution.");
        }

        if (selectedProject.Trains is null || !ContainsReference(selectedProject.Trains, selectedTrain))
        {
            return CreateUnavailableSnapshot(
                projectId,
                trainId,
                projectName,
                trainName,
                createdAt,
                fieldPath: "trains",
                message: "The selected train is stale and is no longer a member of the selected project.");
        }

        if (selectedTrain.Vehicles is null)
        {
            return CreateUnavailableSnapshot(
                projectId,
                trainId,
                projectName,
                trainName,
                createdAt,
                fieldPath: "vehicles",
                message: "The selected train's vehicle occurrence collection is null or unreadable.");
        }

        var sourceDiagnostics = CollectSourceIdentityDiagnostics(solution, selectedProject, selectedTrain);
        var canAssociateLtu002 = CanAssociateLtu002(solution, selectedProject);

        var locomotivesById = IndexById(selectedProject.Locomotives, static item => item.Id);
        var passengerWagonsById = IndexById(selectedProject.PassengerWagons, static item => item.Id);
        var goodsWagonsById = IndexById(selectedProject.GoodsWagons, static item => item.Id);

        var occurrences = selectedTrain.Vehicles;
        var positions = new TrainCardPosition[occurrences.Count];
        for (var index = 0; index < occurrences.Count; index++)
        {
            positions[index] = BuildPosition(
                selectedProject,
                selectedTrain,
                occurrences[index],
                index,
                canAssociateLtu002,
                locomotivesById,
                passengerWagonsById,
                goodsWagonsById);
        }

        return new TrainCardSnapshot(
            projectId,
            trainId,
            projectName,
            trainName,
            createdAt,
            PlannedSourceLabel,
            NonCertificationText,
            TrainCardSourceState.Available,
            Array.AsReadOnly(sourceDiagnostics),
            Array.AsReadOnly(positions));
    }

    private static TrainCardSnapshot CreateUnavailableSnapshot(
        Guid projectId,
        Guid trainId,
        string projectName,
        string trainName,
        DateTimeOffset createdAt,
        string fieldPath,
        string message)
    {
        var diagnostic = new TrainCardDiagnostic(
            TrainCardDiagnosticKind.UnavailableSource,
            message,
            new TrainCardDiagnosticLocation(PlannedSourceLabel, projectId, trainId, null, fieldPath));

        return new TrainCardSnapshot(
            projectId,
            trainId,
            projectName,
            trainName,
            createdAt,
            PlannedSourceLabel,
            NonCertificationText,
            TrainCardSourceState.Unavailable,
            Array.AsReadOnly([diagnostic]),
            Array.Empty<TrainCardPosition>());
    }

    private static TrainCardDiagnostic[] CollectSourceIdentityDiagnostics(
        Solution solution,
        Project selectedProject,
        Train selectedTrain)
    {
        var diagnostics = new List<TrainCardDiagnostic>();
        var projectId = selectedProject.Id;
        var trainId = selectedTrain.Id;

        if (projectId == Guid.Empty)
        {
            diagnostics.Add(new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidSourceIdentity,
                $"Project identifier is empty ({Guid.Empty:D}); external diagnostic links cannot be uniquely attributed.",
                new TrainCardDiagnosticLocation(PlannedSourceLabel, projectId, trainId, null, "project.id")));
        }

        if (solution.Projects.Count(project => project is not null && project.Id == projectId) > 1)
        {
            diagnostics.Add(new TrainCardDiagnostic(
                TrainCardDiagnosticKind.AmbiguousSourceIdentity,
                $"Project identifier {projectId:D} is duplicated across multiple projects in the Solution.",
                new TrainCardDiagnosticLocation(PlannedSourceLabel, projectId, trainId, null, "projects[].id")));
        }

        if (trainId == Guid.Empty)
        {
            diagnostics.Add(new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidSourceIdentity,
                $"Train identifier is empty ({Guid.Empty:D}); external diagnostic links cannot be uniquely attributed.",
                new TrainCardDiagnosticLocation(PlannedSourceLabel, projectId, trainId, null, "train.id")));
        }

        if (selectedProject.Trains.Count(train => train is not null && train.Id == trainId) > 1)
        {
            diagnostics.Add(new TrainCardDiagnostic(
                TrainCardDiagnosticKind.AmbiguousSourceIdentity,
                $"Train identifier {trainId:D} is duplicated within the selected project.",
                new TrainCardDiagnosticLocation(PlannedSourceLabel, projectId, trainId, null, "trains[].id")));
        }

        return [.. diagnostics];
    }

    private static bool CanAssociateLtu002(Solution solution, Project project)
    {
        if (project.Id == Guid.Empty
            || solution.Projects.Count(candidate => candidate is not null && candidate.Id == project.Id) != 1
            || project.Trains is null
            || project.Locomotives is null)
        {
            return false;
        }

        var seenTrainIds = new HashSet<Guid>();
        foreach (var train in project.Trains)
        {
            if (train is null
                || train.Id == Guid.Empty
                || !seenTrainIds.Add(train.Id)
                || train.Vehicles is null
                || train.Vehicles.Any(vehicle => vehicle is null))
            {
                return false;
            }
        }

        var seenLocomotiveIds = new HashSet<Guid>();
        foreach (var locomotive in project.Locomotives)
        {
            if (locomotive is null || locomotive.Id == Guid.Empty || !seenLocomotiveIds.Add(locomotive.Id))
            {
                return false;
            }
        }

        return true;
    }

    private static TrainCardPosition BuildPosition(
        Project project,
        Train train,
        Vehicle? vehicle,
        int index,
        bool canAssociateLtu002,
        Dictionary<Guid, List<Locomotive>>? locomotivesById,
        Dictionary<Guid, List<PassengerWagon>>? passengerWagonsById,
        Dictionary<Guid, List<GoodsWagon>>? goodsWagonsById)
    {
        var positionNumber = index + 1;
        if (vehicle is null)
        {
            var nullDiagnostic = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidReference,
                string.Create(CultureInfo.InvariantCulture, $"Position {positionNumber}: Vehicle occurrence entry is null."),
                new TrainCardDiagnosticLocation(
                    PlannedSourceLabel,
                    project.Id,
                    train.Id,
                    index,
                    string.Create(CultureInfo.InvariantCulture, $"vehicles[{index}]")));

            return new TrainCardPosition(
                SourceIndex: index,
                Position: positionNumber,
                VehicleId: null,
                VehicleKind: null,
                IsValid: false,
                Name: "Null vehicle entry",
                KindLabel: "Unspecified kind",
                IdentityText: "Null occurrence · no vehicle ID",
                IsReversed: false,
                ConfiguredDccAddress: null,
                DccAddressText: null,
                Diagnostics: Array.AsReadOnly([nullDiagnostic]));
        }

        var rawId = vehicle.VehicleId;
        var rawKind = vehicle.VehicleKind;
        var isReversed = vehicle.IsReversed;

        if (!Enum.IsDefined(rawKind))
        {
            var numericKind = Convert.ToInt32(rawKind, CultureInfo.InvariantCulture);
            var unknownKindLabel = string.Create(CultureInfo.InvariantCulture, $"Unknown kind ({numericKind})");
            var unknownDiagnostic = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidReference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position {positionNumber}: Undefined vehicle kind '{numericKind}' for target ID {rawId:D}."),
                new TrainCardDiagnosticLocation(
                    PlannedSourceLabel,
                    project.Id,
                    train.Id,
                    index,
                    string.Create(CultureInfo.InvariantCulture, $"vehicles[{index}].vehicleKind"),
                    rawKind,
                    rawId));

            return new TrainCardPosition(
                SourceIndex: index,
                Position: positionNumber,
                VehicleId: rawId,
                VehicleKind: rawKind,
                IsValid: false,
                Name: "Unknown vehicle kind",
                KindLabel: unknownKindLabel,
                IdentityText: $"{unknownKindLabel} · ID {rawId:D}",
                IsReversed: isReversed,
                ConfiguredDccAddress: null,
                DccAddressText: null,
                Diagnostics: Array.AsReadOnly([unknownDiagnostic]));
        }

        var kindLabel = FormatKindLabel(rawKind);
        var lowerKind = FormatLowerKind(rawKind);
        var fieldPath = string.Create(CultureInfo.InvariantCulture, $"vehicles[{index}].vehicleId");

        if (rawId == Guid.Empty)
        {
            var emptyIdDiagnostic = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidReference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position {positionNumber}: {kindLabel} reference has an empty vehicle ID ({Guid.Empty:D})."),
                new TrainCardDiagnosticLocation(
                    PlannedSourceLabel,
                    project.Id,
                    train.Id,
                    index,
                    fieldPath,
                    rawKind,
                    rawId));

            return new TrainCardPosition(
                SourceIndex: index,
                Position: positionNumber,
                VehicleId: rawId,
                VehicleKind: rawKind,
                IsValid: false,
                Name: $"Invalid {lowerKind} reference",
                KindLabel: kindLabel,
                IdentityText: $"{kindLabel} · ID {rawId:D}",
                IsReversed: isReversed,
                ConfiguredDccAddress: null,
                DccAddressText: null,
                Diagnostics: Array.AsReadOnly([emptyIdDiagnostic]));
        }

        return rawKind switch
        {
            TrainVehicleKind.Locomotive => ResolveLocomotivePosition(
                project,
                train,
                index,
                rawId,
                isReversed,
                fieldPath,
                canAssociateLtu002,
                locomotivesById),
            TrainVehicleKind.PassengerWagon => ResolveWagonPosition(
                project,
                train,
                index,
                rawId,
                TrainVehicleKind.PassengerWagon,
                kindLabel,
                lowerKind,
                isReversed,
                fieldPath,
                passengerWagonsById),
            _ => ResolveWagonPosition(
                project,
                train,
                index,
                rawId,
                TrainVehicleKind.GoodsWagon,
                kindLabel,
                lowerKind,
                isReversed,
                fieldPath,
                goodsWagonsById)
        };
    }

    private static TrainCardPosition ResolveLocomotivePosition(
        Project project,
        Train train,
        int index,
        Guid vehicleId,
        bool isReversed,
        string fieldPath,
        bool canAssociateLtu002,
        Dictionary<Guid, List<Locomotive>>? locomotivesById)
    {
        var positionNumber = index + 1;
        const string kindLabel = "Locomotive";
        const string lowerKind = "locomotive";
        var identityText = $"{kindLabel} · ID {vehicleId:D}";

        if (locomotivesById is null)
        {
            var unreadable = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidReference,
                string.Create(CultureInfo.InvariantCulture, $"Position {positionNumber}: Project locomotive library is null or unreadable."),
                new TrainCardDiagnosticLocation(PlannedSourceLabel, project.Id, train.Id, index, fieldPath, TrainVehicleKind.Locomotive, vehicleId));
            return new TrainCardPosition(
                index,
                positionNumber,
                vehicleId,
                TrainVehicleKind.Locomotive,
                false,
                "Unreadable locomotive library",
                kindLabel,
                identityText,
                isReversed,
                null,
                null,
                Array.AsReadOnly([unreadable]));
        }

        if (!locomotivesById.TryGetValue(vehicleId, out var matches) || matches.Count == 0)
        {
            var ruleCode = canAssociateLtu002 ? "LTU002" : null;
            var findingId = canAssociateLtu002
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"ltu:{LocomotiveTrainSource.EditedProjectData}:{project.Id:N}:{train.Id:N}:{index}:{vehicleId:N}")
                : null;
            var missing = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.MissingReference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position {positionNumber}: Missing {lowerKind} reference — no {lowerKind} with ID {vehicleId:D} exists in the selected project."),
                new TrainCardDiagnosticLocation(PlannedSourceLabel, project.Id, train.Id, index, fieldPath, TrainVehicleKind.Locomotive, vehicleId),
                ruleCode,
                findingId);

            return new TrainCardPosition(
                index,
                positionNumber,
                vehicleId,
                TrainVehicleKind.Locomotive,
                false,
                "Missing locomotive",
                kindLabel,
                identityText,
                isReversed,
                null,
                null,
                Array.AsReadOnly([missing]));
        }

        if (matches.Count > 1)
        {
            var ambiguous = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.AmbiguousReference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position {positionNumber}: Ambiguous {lowerKind} reference — {matches.Count} records share ID {vehicleId:D} in the selected project."),
                new TrainCardDiagnosticLocation(PlannedSourceLabel, project.Id, train.Id, index, fieldPath, TrainVehicleKind.Locomotive, vehicleId));

            return new TrainCardPosition(
                index,
                positionNumber,
                vehicleId,
                TrainVehicleKind.Locomotive,
                false,
                "Ambiguous locomotive reference",
                kindLabel,
                identityText,
                isReversed,
                null,
                null,
                Array.AsReadOnly([ambiguous]));
        }

        var locomotive = matches[0];
        var configuredDcc = locomotive.DigitalAddress;
        var dccText = configuredDcc.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"Configured DCC: {configuredDcc.Value}")
            : DccNotConfiguredText;

        return new TrainCardPosition(
            index,
            positionNumber,
            vehicleId,
            TrainVehicleKind.Locomotive,
            true,
            CopyDisplayName(locomotive.Name, UnnamedVehicleLabel),
            kindLabel,
            string.Create(CultureInfo.InvariantCulture, $"{kindLabel} · {VehicleShortId.Label} {VehicleShortId.Format(vehicleId)}"),
            isReversed,
            configuredDcc,
            dccText,
            Array.Empty<TrainCardDiagnostic>(),
            string.IsNullOrWhiteSpace(locomotive.PhotoPath) ? null : locomotive.PhotoPath.Trim());
    }

    private static TrainCardPosition ResolveWagonPosition<TWagon>(
        Project project,
        Train train,
        int index,
        Guid vehicleId,
        TrainVehicleKind kind,
        string kindLabel,
        string lowerKind,
        bool isReversed,
        string fieldPath,
        Dictionary<Guid, List<TWagon>>? wagonsById)
        where TWagon : Wagon
    {
        var positionNumber = index + 1;
        var identityText = $"{kindLabel} · ID {vehicleId:D}";

        if (wagonsById is null)
        {
            var unreadable = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.InvalidReference,
                string.Create(CultureInfo.InvariantCulture, $"Position {positionNumber}: Project {lowerKind} library is null or unreadable."),
                new TrainCardDiagnosticLocation(PlannedSourceLabel, project.Id, train.Id, index, fieldPath, kind, vehicleId));
            return new TrainCardPosition(
                index,
                positionNumber,
                vehicleId,
                kind,
                false,
                $"Unreadable {lowerKind} library",
                kindLabel,
                identityText,
                isReversed,
                null,
                null,
                Array.AsReadOnly([unreadable]));
        }

        if (!wagonsById.TryGetValue(vehicleId, out var matches) || matches.Count == 0)
        {
            var missing = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.MissingReference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position {positionNumber}: Missing {lowerKind} reference — no {lowerKind} with ID {vehicleId:D} exists in the selected project."),
                new TrainCardDiagnosticLocation(PlannedSourceLabel, project.Id, train.Id, index, fieldPath, kind, vehicleId));

            return new TrainCardPosition(
                index,
                positionNumber,
                vehicleId,
                kind,
                false,
                $"Missing {lowerKind}",
                kindLabel,
                identityText,
                isReversed,
                null,
                null,
                Array.AsReadOnly([missing]));
        }

        if (matches.Count > 1)
        {
            var ambiguous = new TrainCardDiagnostic(
                TrainCardDiagnosticKind.AmbiguousReference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position {positionNumber}: Ambiguous {lowerKind} reference — {matches.Count} records share ID {vehicleId:D} in the selected project."),
                new TrainCardDiagnosticLocation(PlannedSourceLabel, project.Id, train.Id, index, fieldPath, kind, vehicleId));

            return new TrainCardPosition(
                index,
                positionNumber,
                vehicleId,
                kind,
                false,
                $"Ambiguous {lowerKind} reference",
                kindLabel,
                identityText,
                isReversed,
                null,
                null,
                Array.AsReadOnly([ambiguous]));
        }

        var wagon = matches[0];
        return new TrainCardPosition(
            index,
            positionNumber,
            vehicleId,
            kind,
            true,
            CopyDisplayName(wagon.Name, UnnamedVehicleLabel),
            kindLabel,
            identityText,
            isReversed,
            null,
            null,
            Array.Empty<TrainCardDiagnostic>());
    }

    private static Dictionary<Guid, List<TItem>>? IndexById<TItem>(
        List<TItem>? items,
        Func<TItem, Guid> getId)
        where TItem : class
    {
        if (items is null)
        {
            return null;
        }

        var index = new Dictionary<Guid, List<TItem>>();
        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            var id = getId(item);
            if (!index.TryGetValue(id, out var list))
            {
                list = [];
                index[id] = list;
            }

            list.Add(item);
        }

        return index;
    }

    private static bool ContainsReference<TItem>(List<TItem> items, TItem candidate)
        where TItem : class
    {
        foreach (var item in items)
        {
            if (ReferenceEquals(item, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static string CopyDisplayName(string? rawName, string unnamedFallback) =>
        string.IsNullOrWhiteSpace(rawName) ? unnamedFallback : rawName;

    private static string FormatKindLabel(TrainVehicleKind kind) => kind switch
    {
        TrainVehicleKind.Locomotive => "Locomotive",
        TrainVehicleKind.PassengerWagon => "Passenger wagon",
        _ => "Goods wagon"
    };

    private static string FormatLowerKind(TrainVehicleKind kind) => kind switch
    {
        TrainVehicleKind.Locomotive => "locomotive",
        TrainVehicleKind.PassengerWagon => "passenger wagon",
        _ => "goods wagon"
    };
}
