// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Domain;

using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;

/// <summary>
/// <c>FR-017</c> coverage guard: every persisted member reachable from <see cref="Solution"/> MUST be registered
/// either in <see cref="Covered"/> with the test that proves its edit is undoable, or in <see cref="Excluded"/> with
/// an explicit reason. Uncovered, stale, or missing-test entries fail the build.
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
        ["CommandActionPayload.Encoding"] = nameof(SolutionSessionHistoryTests.ConfirmingTheDirectionOfALegacyDriveAction_IsOneUndoableStepThatRestoresThePayload),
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

        // Slice 5: complete registration of tracked Domain property wrappers across rolling stock, trains, stations, journeys, platforms, and workflow action payloads.
        ["Locomotive.Pos"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.DigitalAddress"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.Manufacturer"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.ArticleNumber"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.ColorPrimary"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.ColorSecondary"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.IsPushing"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.Details"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.InvoiceDate"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.DeliveryDate"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Locomotive.PhotoPath"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.Pos"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.DigitalAddress"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.Manufacturer"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.ArticleNumber"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.Series"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.ColorPrimary"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.ColorSecondary"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.Details"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.InvoiceDate"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.DeliveryDate"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Wagon.PhotoPath"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["PassengerWagon.WagonClass"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["GoodsWagon.Cargo"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Train.Name"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Train.Description"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Train.IsDoubleTraction"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Train.ServiceType"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Train.TrainType"] = nameof(SolutionSessionHistoryTests.RollingStockAndTrainProperties_EditsAreUndoableAndRedoable),
        ["Journey.Description"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Journey.IsActive"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Journey.Text"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Station.Name"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Station.Description"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Station.IsExitOnLeft"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Station.Arrival"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Station.Departure"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Platform.Number"] = nameof(SolutionSessionHistoryTests.ActionRenumbering_IsNotAStepButPlatformNumberIsStillRecorded),
        ["Platform.InPort"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["Platform.WorkflowId"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["AnnouncementActionPayload.VoiceName"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["AnnouncementActionPayload.Rate"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["PowerShellActionPayload.Arguments"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["SelectSignalAspectActionPayload.SignalAspect"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["SelectSignalAspectActionPayload.MultiplexerArticleNumber"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["SelectSignalAspectActionPayload.SignalArticleNumber"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["ChangeJourneyStopActionPayload.TargetStationId"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),
        ["TrainDestinationDisplayActionPayload.DisplayDeviceId"] = nameof(SolutionSessionHistoryTests.JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable),

        // Slice 4c: TrainControl function button appearance, CV backup imports, and inline whistle rule edits.
        ["Locomotive.FunctionSymbols"] = nameof(SolutionSessionHistoryTests.TrainControlFunctionAppearance_EditsAreUndoableAndRedoable),
        ["Locomotive.FunctionColors"] = nameof(SolutionSessionHistoryTests.TrainControlFunctionAppearance_EditsAreUndoableAndRedoable),
        ["Locomotive.Decoder"] = nameof(SolutionSessionHistoryTests.ImportCvSnapshot_IsUndoableAndRedoable_WithoutRetainingViewModelOrCrossLocoBleed),
        ["LocomotiveDecoderProfile.CvSnapshots"] = nameof(SolutionSessionHistoryTests.ImportCvSnapshot_IsUndoableAndRedoable_WithoutRetainingViewModelOrCrossLocoBleed),
        ["LocomotiveWhistleRule.Name"] = nameof(SolutionSessionHistoryTests.WhistleRulePropertyEdits_AreUndoableAndRedoable),
        ["LocomotiveWhistleRule.InPort"] = nameof(SolutionSessionHistoryTests.WhistleRulePropertyEdits_AreUndoableAndRedoable),
        ["LocomotiveWhistleRule.FunctionIndex"] = nameof(SolutionSessionHistoryTests.WhistleRulePropertyEdits_AreUndoableAndRedoable),
        ["LocomotiveWhistleRule.DelayMilliseconds"] = nameof(SolutionSessionHistoryTests.WhistleRulePropertyEdits_AreUndoableAndRedoable),
        ["LocomotiveWhistleRule.ActiveDurationMilliseconds"] = nameof(SolutionSessionHistoryTests.WhistleRulePropertyEdits_AreUndoableAndRedoable),
        ["LocomotiveWhistleRule.Enabled"] = nameof(SolutionSessionHistoryTests.WhistleRulePropertyEdits_AreUndoableAndRedoable),

        // US4a: Automation testbench scenario CRUD and definition edits.
        ["Project.AutomationScenarios"] = nameof(AutomationScenarioEditingTests.ScenarioCreateDuplicateAndDelete_AreUndoableAndPreserveProjectData),
        ["AutomationScenario.Id"] = nameof(AutomationScenarioEditingTests.ScenarioCreateDuplicateAndDelete_AreUndoableAndPreserveProjectData),
        ["AutomationScenario.Name"] = nameof(AutomationScenarioEditingTests.ScenarioDefinitionEdits_NameSpeedAndInitialState_AreUndoableAndSave),
        ["AutomationScenario.PlaybackSpeed"] = nameof(AutomationScenarioEditingTests.ScenarioDefinitionEdits_NameSpeedAndInitialState_AreUndoableAndSave),
        ["AutomationScenario.InitialState"] = nameof(AutomationScenarioEditingTests.ScenarioDefinitionEdits_NameSpeedAndInitialState_AreUndoableAndSave),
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

        // Immutable or non-user-editable metadata, legacy fields, and upcoming Domain stubs with no UI editors.
        ["CommandActionPayload.BytesBase64"] = "No editor control binds to the raw bytes; the editor only clears them when it converts a legacy or placeholder action (covered by the confirm and placeholder undo tests).",
        ["WorkflowAction.Type"] = "Immutable action discriminator assigned when the action wrapper is constructed; never edited in place.",
        ["Station.CityId"] = "City library lookup identifier; never edited after station creation (AddStationFromCity copies the station name).",
        ["Station.PlatformNumber"] = "Legacy flat platform number superseded by Station.Platforms; no ViewModel or XAML editor binds it.",
        ["Station.PlatformTag"] = "Legacy flat platform tag superseded by Station.Platforms; no ViewModel or XAML editor binds it.",
        ["Station.Connections"] = "Upcoming travel-connections stub; ConnectingServiceViewModel exposes no editable properties.",
        ["ConnectingService.Name"] = "Upcoming travel-connections stub; ConnectingServiceViewModel exposes no editable properties.",
        ["Details.Axles"] = "Upcoming rolling-stock detail stub; no ViewModel or XAML editor exposes Details sub-fields.",
        ["Details.Description"] = "Upcoming rolling-stock detail stub; no ViewModel or XAML editor exposes Details sub-fields.",
        ["Details.Digital"] = "Upcoming rolling-stock detail stub; no ViewModel or XAML editor exposes Details sub-fields.",
        ["Details.Epoch"] = "Upcoming rolling-stock detail stub; no ViewModel or XAML editor exposes Details sub-fields.",
        ["Details.Power"] = "Upcoming rolling-stock detail stub; no ViewModel or XAML editor exposes Details sub-fields.",
        ["Details.RailroadCompany"] = "Upcoming rolling-stock detail stub; no ViewModel or XAML editor exposes Details sub-fields.",

        // Read-only / non-user-editable metadata (handbook function labels, decoder inventory/snapshot fields, whistle rule FK).
        ["Locomotive.FunctionLabels"] = "Read-only handbook label metadata; no UI editor mutates it.",
        ["LocomotiveDecoderProfile.Manufacturer"] = "Read-only decoder inventory metadata; no UI editor mutates it.",
        ["LocomotiveDecoderProfile.Model"] = "Read-only decoder inventory metadata; no UI editor mutates it.",
        ["LocomotiveDecoderProfile.SerialNumber"] = "Read-only decoder inventory metadata; no UI editor mutates it.",
        ["LocomotiveDecoderProfile.FirmwareVersion"] = "Read-only decoder inventory metadata; no UI editor mutates it.",
        ["LocomotiveDecoderProfile.Protocol"] = "Set from existing profile or DCC default on CV snapshot import; restored with Locomotive.Decoder and never edited individually.",
        ["LocomotiveDecoderProfile.InstalledAt"] = "Read-only decoder inventory metadata; no UI editor mutates it.",
        ["LocomotiveDecoderProfile.Notes"] = "Read-only decoder inventory metadata; no UI editor mutates it.",
        ["DecoderCvSnapshot.Id"] = "Read-only imported snapshot identifier; adding/removing the snapshot is covered by LocomotiveDecoderProfile.CvSnapshots.",
        ["DecoderCvSnapshot.Name"] = "Read-only imported CV snapshot metadata; adding/removing the snapshot is covered by LocomotiveDecoderProfile.CvSnapshots.",
        ["DecoderCvSnapshot.CapturedAt"] = "Read-only imported CV snapshot timestamp; adding/removing the snapshot is covered by LocomotiveDecoderProfile.CvSnapshots.",
        ["DecoderCvSnapshot.Source"] = "Read-only imported CV snapshot source; adding/removing the snapshot is covered by LocomotiveDecoderProfile.CvSnapshots.",
        ["DecoderCvSnapshot.Values"] = "Read-only imported CV snapshot entries; adding/removing the snapshot is covered by LocomotiveDecoderProfile.CvSnapshots.",
        ["DecoderCvValue.Number"] = "Read-only imported CV number; never edited in MOBAflow UI.",
        ["DecoderCvValue.Value"] = "Read-only imported CV value; never edited in MOBAflow UI.",
        ["DecoderCvValue.Description"] = "Read-only imported CV description; never edited in MOBAflow UI.",
        ["LocomotiveWhistleRule.LocomotiveId"] = "Foreign key assigned on whistle rule creation; never edited by the user.",

        // Interlocking definitions: no editor exists in MOBAflow yet (InterlockingControlViewModel is strictly read-only).
        ["Project.Interlocking"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only); any future editor must record via ISolutionHistoryService and move these members to Covered.",
        ["InterlockingDefinition.Turnouts"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["InterlockingDefinition.Signals"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["InterlockingDefinition.Blocks"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["InterlockingDefinition.Connections"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["InterlockingDefinition.Bindings"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutDefinition.Id"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutDefinition.Name"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutDefinition.Kind"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutDefinition.DecoderAddress"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutDefinition.Commands"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutDefinition.Confirmations"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutCommandMapping.Position"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutCommandMapping.Commands"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutAccessoryCommand.AddressOffset"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutAccessoryCommand.Output"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutAccessoryCommand.Activate"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutAccessoryCommand.Queue"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutConfirmationMapping.Position"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutConfirmationMapping.Conditions"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutFeedbackCondition.FunctionAddress"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["TurnoutFeedbackCondition.OutputPosition"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.Id"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.Name"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.BaseAddress"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.SignalSystem"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.IsMultiplexed"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.MultiplexerArticleNumber"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.MainSignalArticleNumber"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["SignalDefinition.DistantSignalArticleNumber"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockDefinition.Id"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockDefinition.Name"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockDefinition.Direction"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockDefinition.BoundaryElementIds"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockDefinition.FeedbackInputs"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockFeedbackInput.InPort"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockFeedbackInput.Role"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["BlockFeedbackInput.ActiveState"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["OperationalConnection.FromOperationalId"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["OperationalConnection.ToOperationalId"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["OperationalConnection.IsBidirectional"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["OperationalBinding.OperationalId"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["OperationalBinding.TrackSegmentIds"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["OperationalBinding.SignalBoxElementIds"] = "No interlocking editor exists in MOBAflow yet (InterlockingControlViewModel is read-only).",
        ["Project.FeedbackSources"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["Project.FeedbackVehicleBindings"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.Id"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.SourceInstanceId"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.Name"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.SourceType"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.ProviderKey"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.IsEnabled"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.CoalescingWindowMilliseconds"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackSourceDefinition.PortMappings"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackPortMapping.TechnicalChannel"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackPortMapping.InPort"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackPortMapping.AllowSharedInPort"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackVehicleBinding.Id"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackVehicleBinding.RawIdentifier"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackVehicleBinding.LocomotiveId"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
        ["FeedbackVehicleBinding.SourceType"] = "Modular feedback configuration (#142); no editor binds it yet, so there is no user edit to record. Cover it when the editor slice lands.",
    };

    [Test]
    public static void PersistedMembers_AreAllCoveredOrExplicitlyExcluded()
    {
        var members = PersistedMembers();
        var uncovered = members.Where(m => !Covered.ContainsKey(m) && !Excluded.ContainsKey(m)).Order().ToList();
        var stale = Covered.Keys.Concat(Excluded.Keys).Where(k => !members.Contains(k)).Order().ToList();
        var missingTests = Covered.Where(c => !TestExists(c.Value)).Select(c => c.Key).Order().ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(uncovered, Is.Empty, "Persisted Domain members without registered history coverage or an explicit exclusion");
            Assert.That(stale, Is.Empty, "Registry entries that are not persisted members any more");
            Assert.That(missingTests, Is.Empty, "Covered members whose test does not exist");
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
