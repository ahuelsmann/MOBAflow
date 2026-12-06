// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Domain;

using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;

/// <summary>
/// <c>FR-017</c> coverage guard: every persisted member reachable from <see cref="Solution"/> is registered with the
/// test that proves its edit is undoable, or with a documented exclusion. Warn-only until slice 5 makes it a hard
/// failure; stale registry entries fail already.
/// </summary>
[TestFixture]
internal static class SolutionHistoryCoverageTests
{
    private static readonly Dictionary<string, string> Covered = new(StringComparer.Ordinal)
    {
        ["Solution.Name"] = nameof(SolutionSessionHistoryTests.SolutionName_Edit_IsUndoable),
        ["Project.Name"] = nameof(SolutionSessionHistoryTests.NonSelectedProject_Edit_IsUndoable),
        ["Locomotive.Name"] = nameof(SolutionSessionHistoryTests.NonSelectedLocomotiveJourneyAndWagon_Edits_AreUndoableInReverseOrder),
        ["Journey.Name"] = nameof(SolutionSessionHistoryTests.NonSelectedLocomotiveJourneyAndWagon_Edits_AreUndoableInReverseOrder),
        ["Wagon.Name"] = nameof(SolutionSessionHistoryTests.NonSelectedLocomotiveJourneyAndWagon_Edits_AreUndoableInReverseOrder),
        ["Workflow.Name"] = nameof(SolutionSessionHistoryTests.WorkflowAddedAfterProjectSelection_Edit_IsUndoable),
        ["Platform.Name"] = nameof(SolutionSessionHistoryTests.NestedWrappers_PlatformAndWorkflowAction_Edits_AreUndoable),
        ["WorkflowAction.Name"] = nameof(SolutionSessionHistoryTests.NestedWrappers_PlatformAndWorkflowAction_Edits_AreUndoable),

        // Slice 3A1a: locomotives and whistle rules (add, delete).
        ["Project.Locomotives"] = nameof(SolutionSessionHistoryTests.LocomotiveAddAndDelete_AreOneStepEachAndRestoreTheSameInstanceAtItsIndex),
        ["Locomotive.Id"] = nameof(SolutionSessionHistoryTests.LocomotiveAddAndDelete_AreOneStepEachAndRestoreTheSameInstanceAtItsIndex),
        ["Project.LocomotiveWhistleRules"] = nameof(SolutionSessionHistoryTests.WhistleRuleAddAndDelete_AreOneStepEachAndUndoable),
        ["LocomotiveWhistleRule.Id"] = nameof(SolutionSessionHistoryTests.WhistleRuleAddAndDelete_AreOneStepEachAndUndoable),

        // Slice 3A1b: wagons, trains and consist rows (add, delete, reorder; the rows are untracked wrappers).
        ["Project.PassengerWagons"] = nameof(SolutionSessionHistoryTests.WagonAddAndDelete_AreOneStepEachAndUndoable),
        ["Project.GoodsWagons"] = nameof(SolutionSessionHistoryTests.WagonAddAndDelete_AreOneStepEachAndUndoable),
        ["Wagon.Id"] = nameof(SolutionSessionHistoryTests.WagonAddAndDelete_AreOneStepEachAndUndoable),
        ["Project.Trains"] = nameof(SolutionSessionHistoryTests.TrainAddAndDelete_AreOneStepEachAndConsistRowsAreOneStepEach),
        ["Train.Id"] = nameof(SolutionSessionHistoryTests.TrainAddAndDelete_AreOneStepEachAndConsistRowsAreOneStepEach),
        ["Train.Vehicles"] = nameof(SolutionSessionHistoryTests.TrainAddAndDelete_AreOneStepEachAndConsistRowsAreOneStepEach),
        ["Vehicle.VehicleId"] = nameof(SolutionSessionHistoryTests.TrainAddAndDelete_AreOneStepEachAndConsistRowsAreOneStepEach),
        ["Vehicle.VehicleKind"] = nameof(SolutionSessionHistoryTests.TrainAddAndDelete_AreOneStepEachAndConsistRowsAreOneStepEach),
        ["Vehicle.IsReversed"] = nameof(SolutionSessionHistoryTests.ConsistDirectionToggle_IsOneUndoableStep),

        // Slice 3A2a: project stations, platforms, journeys and stops (add, delete, reorder).
        ["Project.Stations"] = nameof(SolutionSessionHistoryTests.ProjectStationAndPlatform_AddAndDelete_AreOneStepEachAndRestoreTheSameInstances),
        ["Station.Id"] = nameof(SolutionSessionHistoryTests.ProjectStationAndPlatform_AddAndDelete_AreOneStepEachAndRestoreTheSameInstances),
        ["Station.Platforms"] = nameof(SolutionSessionHistoryTests.ProjectStationAndPlatform_AddAndDelete_AreOneStepEachAndRestoreTheSameInstances),
        ["Platform.Id"] = nameof(SolutionSessionHistoryTests.ProjectStationAndPlatform_AddAndDelete_AreOneStepEachAndRestoreTheSameInstances),
        ["Station.PlatformId"] = nameof(SolutionSessionHistoryTests.PlatformDelete_ClearsTheStationReference_AndUndoRestoresBothAsOneStep),
        ["Project.Journeys"] = nameof(SolutionSessionHistoryTests.JourneyAndStopEdits_AreOneStepEach_AndStopsKeepTheirNumbers),
        ["Journey.Id"] = nameof(SolutionSessionHistoryTests.JourneyAndStopEdits_AreOneStepEach_AndStopsKeepTheirNumbers),
        ["Journey.Stations"] = nameof(SolutionSessionHistoryTests.StopReorder_IsOneStep_AndUndoKeepsTheWrapperInstances),

        // Slice 3A2b: projects and Z21 removal (the Z21 assignment of 3A0 shares the members).
        ["Solution.Projects"] = nameof(SolutionSessionHistoryTests.ProjectAddAndDelete_AreOneStepEachAndRestoreTheSameProjectAtItsIndex),
        ["Project.Id"] = nameof(SolutionSessionHistoryTests.ProjectAddAndDelete_AreOneStepEachAndRestoreTheSameProjectAtItsIndex),
        ["Project.Z21"] = nameof(SolutionSessionHistoryTests.Z21Removal_IsOneStepAndUndoRestoresAddressPortAndSerialNumber),
        ["Z21Endpoint.IpAddress"] = nameof(SolutionSessionHistoryTests.Z21Removal_IsOneStepAndUndoRestoresAddressPortAndSerialNumber),
        ["Z21Endpoint.Port"] = nameof(SolutionSessionHistoryTests.Z21Removal_IsOneStepAndUndoRestoresAddressPortAndSerialNumber),
        ["Z21Endpoint.SerialNumber"] = nameof(SolutionSessionHistoryTests.Z21Removal_IsOneStepAndUndoRestoresAddressPortAndSerialNumber),

        // Slice 3B1: workflows and actions (add, duplicate, delete, reorder, multi-property command edit, payloads).
        ["Project.Workflows"] = nameof(SolutionSessionHistoryTests.WorkflowAddDuplicateAndDelete_AreOneStepEach_AndRestoreTheSameInstances),
        ["Workflow.Id"] = nameof(SolutionSessionHistoryTests.WorkflowAddDuplicateAndDelete_AreOneStepEach_AndRestoreTheSameInstances),
        ["Workflow.Actions"] = nameof(SolutionSessionHistoryTests.ActionReorder_IsOneStep_AndUndoMovesTheExistingWrappers),
        ["WorkflowAction.Id"] = nameof(SolutionSessionHistoryTests.ActionAddAndDelete_AreOneStepEach_AndTheNumbersFollowEveryStep),
        ["WorkflowAction.Number"] = nameof(SolutionSessionHistoryTests.ActionAddAndDelete_AreOneStepEach_AndTheNumbersFollowEveryStep),
        ["WorkflowAction.DelayAfterMs"] = nameof(SolutionSessionHistoryTests.ActionEdit_IsOneUndoStepAndOneSaveRequest_AndAReplayAfterItsRemovalIsSkipped),
        ["WorkflowAction.Command"] = nameof(SolutionSessionHistoryTests.CommandActionEdit_OfAddressSpeedAndDirection_IsOneStepEach),
        ["CommandActionPayload.Address"] = nameof(SolutionSessionHistoryTests.CommandActionEdit_OfAddressSpeedAndDirection_IsOneStepEach),
        ["CommandActionPayload.Speed"] = nameof(SolutionSessionHistoryTests.CommandActionEdit_OfAddressSpeedAndDirection_IsOneStepEach),
        ["CommandActionPayload.Direction"] = nameof(SolutionSessionHistoryTests.CommandActionEdit_OfAddressSpeedAndDirection_IsOneStepEach),
        ["CommandActionPayload.BytesBase64"] = nameof(SolutionSessionHistoryTests.CommandActionEdit_OfAddressSpeedAndDirection_IsOneStepEach),
        ["Workflow.Description"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["AnnouncementActionPayload.Message"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["WorkflowAction.Announcement"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["AudioActionPayload.FilePath"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["WorkflowAction.Audio"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["PowerShellActionPayload.ScriptPath"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["WorkflowAction.PowerShell"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["SelectSignalAspectActionPayload.BaseAddress"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["WorkflowAction.SelectSignalAspect"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["ChangeJourneyStopActionPayload.MoveToNextStop"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["WorkflowAction.ChangeJourneyStop"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["TrainDestinationDisplayActionPayload.ClearBeforeRender"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),
        ["WorkflowAction.TrainDestinationDisplay"] = nameof(SolutionSessionHistoryTests.ActionPayloadEdits_OfEveryActionType_AreUndoable),

        // Slice 3B2: EventManager, SignalBox, Matrix, and Timetable definitions/policy.
        ["Journey.EventPlan"] = nameof(EventManagerEventPlanTests.ConstructorGuardsDeleteFirstIndexAndMoveRedoAndHistoryNotificationsWork),
        ["JourneyEventPlan.Events"] = nameof(EventManagerEventPlanTests.ConstructorGuardsDeleteFirstIndexAndMoveRedoAndHistoryNotificationsWork),
        ["JourneyEvent.Id"] = nameof(EventManagerEventPlanTests.ConstructorGuardsDeleteFirstIndexAndMoveRedoAndHistoryNotificationsWork),
        ["JourneyEvent.InPort"] = nameof(EventManagerEventPlanTests.UndoAndRedoCoverAllJourneyEventPropertiesAndMissingTargetSkip),
        ["JourneyEvent.Count"] = nameof(EventManagerEventPlanTests.UndoAndRedoCoverAllJourneyEventPropertiesAndMissingTargetSkip),
        ["JourneyEvent.WorkflowId"] = nameof(EventManagerEventPlanTests.UndoAndRedoCoverAllJourneyEventPropertiesAndMissingTargetSkip),
        ["JourneyEvent.Enabled"] = nameof(EventManagerEventPlanTests.UndoAndRedoCoverAllJourneyEventPropertiesAndMissingTargetSkip),
        ["Project.SignalBoxPlan"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxPlan.Id"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxPlan.Name"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxPlan.Grid"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["GridConfig.Width"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["GridConfig.Height"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["GridConfig.CellSize"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxPlan.Elements"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxPlan.Connections"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SbElement.Id"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SbElement.Name"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SbElement.Rotation"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SbElement.X"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SbElement.Y"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxConnection.FromDirection"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxConnection.FromElementId"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxConnection.ToDirection"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["SignalBoxConnection.ToElementId"] = nameof(MultiPageUndoRedoAcceptanceTests.SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections),
        ["Project.Matrices"] = nameof(MultiPageUndoRedoAcceptanceTests.MatrixImages_DomainHistoryThroughSolutionSession_IsUndoableAndRestoresInstances),
        ["MatrixImage.Id"] = nameof(MultiPageUndoRedoAcceptanceTests.MatrixImages_DomainHistoryThroughSolutionSession_IsUndoableAndRestoresInstances),
        ["MatrixImage.Name"] = nameof(MultiPageUndoRedoAcceptanceTests.MatrixImages_DomainHistoryThroughSolutionSession_IsUndoableAndRestoresInstances),
        ["MatrixImage.Cells"] = nameof(MultiPageUndoRedoAcceptanceTests.MatrixImages_DomainHistoryThroughSolutionSession_IsUndoableAndRestoresInstances),
        ["Project.TimetableServices"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["Project.TimetablePolicy"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetablePolicy.MinimumTurnaround"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.Id"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.ServiceNumber"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.Name"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.JourneyId"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.TrainId"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.ServiceDate"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableService.Calls"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableCall.Id"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableCall.JourneyStopId"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableCall.StationId"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableCall.PlatformId"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableCall.ScheduledArrival"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),
        ["TimetableCall.ScheduledDeparture"] = nameof(MultiPageUndoRedoAcceptanceTests.TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded),

        // Slice 4: TrackPlan editor integration (place, snap connections, grouped move, rotate, disconnect, delete, feedback InPort).
        ["Project.TrackPlan"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanDocument.Segments"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanDocument.Connections"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.Id"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.Code"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.LibraryId"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.X"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.Y"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.RotationDegrees"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanSegment.InPort"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanConnection.SourceSegment"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanConnection.SourcePort"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanConnection.TargetSegment"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
        ["TrackPlanConnection.TargetPort"] = nameof(TrackPlanUndoRedoAcceptanceTests.CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder),
    };

    /// <summary>Members that are persisted but deliberately not part of the shared history.</summary>
    private static readonly Dictionary<string, string> Excluded = new(StringComparer.Ordinal)
    {
        ["Solution.SchemaVersion"] = "Format marker written by the serializer, never edited by the user.",
        ["TrackPlanDocument.Version"] = "Schema version marker (default 1) copied across document snapshots, never edited directly by the user.",
        ["TrackPlanDocument.LibraryId"] = "Default track catalog identifier for segments without an explicit library override, resolved from the active track catalog rather than edited directly by the user.",
        ["TrackPlanDocument.OffsetX"] = "Viewport scroll/pan state, deliberately outside solution undo/redo history.",
        ["TrackPlanDocument.OffsetY"] = "Viewport scroll/pan state, deliberately outside solution undo/redo history.",
        ["TrackPlanDocument.ZoomFactor"] = "Viewport zoom factor, deliberately outside solution undo/redo history.",
    };

    [Test]
    public static void PersistedMembers_AreCoveredOrExcluded_WarnsUntilSliceFive()
    {
        var members = PersistedMembers();
        var uncovered = members.Where(m => !Covered.ContainsKey(m) && !Excluded.ContainsKey(m)).Order().ToList();
        var stale = Covered.Keys.Concat(Excluded.Keys).Where(k => !members.Contains(k)).Order().ToList();
        var missingTests = Covered.Where(c => !TestExists(c.Value)).Select(c => c.Key).Order().ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(stale, Is.Empty, "Registry entries that are not persisted members any more");
            Assert.That(missingTests, Is.Empty, "Covered members whose test does not exist");
        }

        if (uncovered.Count > 0)
        {
            TestContext.Out.WriteLine($"Warning: {uncovered.Count} persisted member(s) have no registered history coverage yet: {string.Join(", ", uncovered)}");
        }
    }

    private static HashSet<string> PersistedMembers()
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<Type>();
        Walk(typeof(Solution), visited, members);
        return members;
    }

    private static void Walk(Type type, HashSet<Type> visited, HashSet<string> members)
    {
        if (!visited.Add(type))
        {
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0
                || property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
            {
                continue;
            }

            // Inherited members belong to the base type's key, so a derived wrapper never hides a base member.
            members.Add($"{(property.DeclaringType ?? type).Name}.{property.Name}");
            var target = ElementTypeOf(property.PropertyType);
            if (target.Namespace is { } ns && ns.StartsWith("Moba.Domain", StringComparison.Ordinal) && !target.IsEnum)
            {
                Walk(target, visited, members);
            }
        }
    }

    private static Type ElementTypeOf(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying != typeof(string) && typeof(IEnumerable).IsAssignableFrom(underlying)
            && underlying.IsGenericType && underlying.GetGenericArguments().Length == 1)
        {
            return underlying.GetGenericArguments()[0];
        }

        return underlying;
    }

    private static bool TestExists(string name) =>
        typeof(SolutionSessionHistoryTests).Assembly.GetTypes().Any(t =>
            t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(m => m.Name == name && m.GetCustomAttribute<TestAttribute>() is not null));
}
