// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.Test.Helpers;

using Moq;

using System.Text.Json;

[TestFixture]
internal static class AutomationScenarioEditingTests
{
    [Test]
    public static void DeepDuplicate_RenewsOwnedIds_RemapsGroupReferences_PreservesProjectIds_AndIsolatesLists()
    {
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        var journey = new Journey { Name = "Line 1", Stations = [stop1, stop2] };
        var action = new WorkflowAction { Name = "Drive", Type = ActionType.Command };
        var workflow = new Workflow { Name = "Departure", Actions = [action] };
        var loco = new Locomotive { Name = "BR 101", DigitalAddress = 7 };
        var displayId = Guid.NewGuid();

        var input = new FeedbackSyntheticInput
        {
            Id = Guid.NewGuid(),
            AtTicks = TimeSpan.FromMilliseconds(200).Ticks,
            Order = 0,
            InPort = 2,
            IsActive = true
        };
        var invocation = new InvocationExpectation
        {
            Id = Guid.NewGuid(),
            Label = "Triggered",
            WorkflowId = workflow.Id,
            JourneyId = journey.Id,
            InPort = 2
        };
        var effect = new EffectExpectation
        {
            Id = Guid.NewGuid(),
            Label = "Command sent",
            Kind = AutomationEffectKind.Command,
            WorkflowId = workflow.Id,
            ActionId = action.Id,
            JourneyId = journey.Id,
            LocomotiveId = loco.Id,
            DisplayDeviceId = displayId,
            TargetStationId = stop2.Id,
            InPort = 2
        };
        var stateExp = new StateExpectation
        {
            Id = Guid.NewGuid(),
            Scope = AutomationStateScope.Final,
            TargetKind = AutomationStateTargetKind.Journey,
            JourneyId = journey.Id,
            ExpectedIsActive = true,
            ExpectedCurrentStopId = stop2.Id,
            ExpectedCurrentStopIndex = 1
        };
        var absenceTarget = new EffectExpectation { Id = Guid.NewGuid(), Kind = AutomationEffectKind.Audio };
        var absence = new AbsenceExpectation
        {
            Id = Guid.NewGuid(),
            Target = absenceTarget
        };
        var orderedGroup = new OrderedGroupExpectation
        {
            Id = Guid.NewGuid(),
            SlotExpectationIds = { invocation.Id, effect.Id }
        };

        var source = new AutomationScenario
        {
            Id = Guid.NewGuid(),
            Name = "Morning Dispatch",
            PlaybackSpeed = 1.5,
            SelectedJourneyIds = { journey.Id },
            SelectedWorkflowIds = { workflow.Id },
            InitialState = new AutomationInitialState
            {
                CounterSeeds = { new AutomationCounterSeed { InPort = 2, Count = 4 } },
                JourneyStates =
                {
                    new JourneyInitialState
                    {
                        JourneyId = journey.Id,
                        IsActive = true,
                        CurrentStopId = stop1.Id,
                        CurrentStopIndex = 0
                    }
                }
            },
            Inputs = { input },
            Expectations = { invocation, effect, stateExp, absence, orderedGroup }
        };

        var project = new Project
        {
            Name = "Main Layout",
            Locomotives = [loco],
            Workflows = [workflow],
            Journeys = [journey],
            AutomationScenarios = [source]
        };

        var firstCopy = AutomationScenarioEditingService.Duplicate(source, project);
        project.AutomationScenarios.Add(firstCopy);
        var secondCopy = AutomationScenarioEditingService.Duplicate(source, project);

        var copyInvocation = firstCopy.Expectations.OfType<InvocationExpectation>().Single();
        var copyEffect = firstCopy.Expectations.OfType<EffectExpectation>().Single();
        var copyState = firstCopy.Expectations.OfType<StateExpectation>().Single();
        var copyAbsence = firstCopy.Expectations.OfType<AbsenceExpectation>().Single();
        var copyGroup = firstCopy.Expectations.OfType<OrderedGroupExpectation>().Single();
        var copyInput = (FeedbackSyntheticInput)firstCopy.Inputs.Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(firstCopy.Id, Is.Not.EqualTo(source.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(firstCopy.Name, Is.EqualTo("Morning Dispatch Copy"));
            Assert.That(secondCopy.Name, Is.EqualTo("Morning Dispatch Copy 2"));
            Assert.That(firstCopy.PlaybackSpeed, Is.EqualTo(1.5));

            // Renewed owned IDs
            Assert.That(copyInput.Id, Is.Not.EqualTo(input.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(copyInvocation.Id, Is.Not.EqualTo(invocation.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(copyEffect.Id, Is.Not.EqualTo(effect.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(copyState.Id, Is.Not.EqualTo(stateExp.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(copyAbsence.Id, Is.Not.EqualTo(absence.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(copyAbsence.Target!.Id, Is.Not.EqualTo(absenceTarget.Id).And.Not.EqualTo(Guid.Empty));
            Assert.That(copyGroup.Id, Is.Not.EqualTo(orderedGroup.Id).And.Not.EqualTo(Guid.Empty));

            // Remapped internal group slot references
            Assert.That(copyGroup.SlotExpectationIds, Is.EqualTo(new[] { copyInvocation.Id, copyEffect.Id }));

            // Preserved project references
            Assert.That(firstCopy.SelectedJourneyIds, Is.EqualTo(new[] { journey.Id }));
            Assert.That(firstCopy.SelectedWorkflowIds, Is.EqualTo(new[] { workflow.Id }));
            Assert.That(firstCopy.InitialState.JourneyStates.Single().JourneyId, Is.EqualTo(journey.Id));
            Assert.That(firstCopy.InitialState.JourneyStates.Single().CurrentStopId, Is.EqualTo(stop1.Id));
            Assert.That(copyEffect.WorkflowId, Is.EqualTo(workflow.Id));
            Assert.That(copyEffect.ActionId, Is.EqualTo(action.Id));
            Assert.That(copyEffect.JourneyId, Is.EqualTo(journey.Id));
            Assert.That(copyEffect.LocomotiveId, Is.EqualTo(loco.Id));
            Assert.That(copyEffect.DisplayDeviceId, Is.EqualTo(displayId));
            Assert.That(copyEffect.TargetStationId, Is.EqualTo(stop2.Id));
            Assert.That(copyState.ExpectedCurrentStopId, Is.EqualTo(stop2.Id));

            // Valid against project
            Assert.That(firstCopy.FindDefinitionIssues(project, project.AutomationScenarios), Is.Empty);
        }

        // Mutating copy collections must not mutate source.
        firstCopy.SelectedJourneyIds.Clear();
        firstCopy.SelectedWorkflowIds.Clear();
        firstCopy.InitialState.CounterSeeds.Clear();
        firstCopy.InitialState.JourneyStates.Clear();
        firstCopy.Inputs.Clear();
        copyGroup.SlotExpectationIds.Clear();
        firstCopy.Expectations.Clear();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(source.SelectedJourneyIds, Has.Count.EqualTo(1));
            Assert.That(source.SelectedWorkflowIds, Has.Count.EqualTo(1));
            Assert.That(source.InitialState.CounterSeeds, Has.Count.EqualTo(1));
            Assert.That(source.InitialState.JourneyStates, Has.Count.EqualTo(1));
            Assert.That(source.Inputs, Has.Count.EqualTo(1));
            Assert.That(source.Expectations, Has.Count.EqualTo(5));
            Assert.That(orderedGroup.SlotExpectationIds, Is.EqualTo(new[] { invocation.Id, effect.Id }));
        }
    }

    [Test]
    public static void ScenarioCreateDuplicateAndDelete_AreUndoableAndPreserveProjectData()
    {
        var emptyJourney = new Journey { Name = "Empty", IsActive = true };
        var stop = new Station { Name = "Central" };
        var populatedJourney = new Journey { Name = "Populated", IsActive = true, Stations = [stop] };
        var project = new Project { Name = "P", Journeys = [emptyJourney, populatedJourney] };

        var session = CreateSession(new Solution { Projects = [project] }, io: null);
        var projectVm = session.SelectedProject!;

        var created = AutomationScenarioEditingService.CreateDefaultScenario(project);
        var createdVm = AutomationScenarioEditingService.AddScenario(session, projectVm, created);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(created.Name, Is.EqualTo("New Scenario"));
            Assert.That(created.PlaybackSpeed, Is.EqualTo(1.0));
            Assert.That(created.InitialState.JourneyStates, Has.Count.EqualTo(2));
            Assert.That(created.InitialState.JourneyStates.All(j => !j.IsActive), Is.True, "No inherited live activation.");
            Assert.That(created.InitialState.JourneyStates[0].CurrentStopId, Is.Null);
            Assert.That(created.InitialState.JourneyStates[0].CurrentStopIndex, Is.Null);
            Assert.That(created.InitialState.JourneyStates[1].CurrentStopId, Is.EqualTo(stop.Id));
            Assert.That(created.InitialState.JourneyStates[1].CurrentStopIndex, Is.Zero);
            Assert.That(project.AutomationScenarios, Is.EqualTo(new[] { created }));
            Assert.That(projectVm.AutomationScenarios, Is.EqualTo(new[] { createdVm }));
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }

        var duplicateVm = AutomationScenarioEditingService.DuplicateScenario(session, projectVm, created);
        var duplicate = duplicateVm.Model;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.AutomationScenarios, Is.EqualTo(new[] { created, duplicate }));
            Assert.That(duplicate.Name, Is.EqualTo("New Scenario Copy"));
        }

        var deleted = AutomationScenarioEditingService.DeleteScenario(session, projectVm, duplicateVm);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(deleted, Is.True);
            Assert.That(project.AutomationScenarios, Is.EqualTo(new[] { created }));
            Assert.That(projectVm.AutomationScenarios, Is.EqualTo(new[] { createdVm }));
            Assert.That(session.History.UndoCount, Is.EqualTo(3));
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.AutomationScenarios, Is.EqualTo(new[] { created, duplicate }));
            Assert.That(projectVm.AutomationScenarios[1], Is.SameAs(duplicateVm));
            Assert.That(projectVm.AutomationScenarios[1].Model, Is.SameAs(duplicate));
        }

        session.History.Undo();
        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.AutomationScenarios, Is.Empty);
            Assert.That(projectVm.AutomationScenarios, Is.Empty);
        }

        session.History.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.AutomationScenarios.Single(), Is.SameAs(created));
            Assert.That(projectVm.AutomationScenarios.Single(), Is.SameAs(createdVm));
        }
    }

    [Test]
    public static async Task ScenarioDefinitionEdits_NameSpeedAndInitialState_AreUndoableAndSave()
    {
        var tempDir = Directory.CreateTempSubdirectory("mobaflow-scenario-editing-");
        var solutionPath = Path.Combine(tempDir.FullName, "solution.json");
        SolutionSession? session = null;

        try
        {
            var journey = new Journey { Name = "Line 1", Stations = [new Station { Name = "Stop A" }] };
            var scenario = new AutomationScenario
            {
                Name = "Initial Name",
                PlaybackSpeed = 1.0,
                InitialState = new AutomationInitialState
                {
                    JourneyStates =
                    {
                        new JourneyInitialState
                        {
                            JourneyId = journey.Id,
                            IsActive = false,
                            CurrentStopId = journey.Stations[0].Id,
                            CurrentStopIndex = 0
                        }
                    }
                }
            };
            var project = new Project
            {
                Name = "Layout",
                Journeys = [journey],
                AutomationScenarios = [scenario]
            };

            var savedPayloads = new List<string>();
            var io = CreateTempDiskSolutionIo(savedPayloads);
            session = CreateSession(new Solution { Name = "Test Solution", Projects = [project] }, io);
            session.CurrentSolutionPath = solutionPath;

            var scenarioVm = session.SelectedProject!.AutomationScenarios.Single();

            scenarioVm.Name = "Renamed Scenario";
            session.History.CommitCoalescing();
            scenarioVm.PlaybackSpeed = 2.5;
            session.History.CommitCoalescing();
            var updatedInitialState = new AutomationInitialState
            {
                CounterSeeds = { new AutomationCounterSeed { InPort = 4, Count = 9 } },
                JourneyStates =
                {
                    new JourneyInitialState
                    {
                        JourneyId = journey.Id,
                        IsActive = true,
                        CurrentStopId = journey.Stations[0].Id,
                        CurrentStopIndex = 0
                    }
                }
            };
            scenarioVm.InitialState = updatedInitialState;
            session.History.CommitCoalescing();

            await WaitUntilAsync(() => !session.HasUnsavedChanges && GetSavedCount(savedPayloads) >= 3).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(session.History.UndoCount, Is.EqualTo(3));
                Assert.That(scenario.Name, Is.EqualTo("Renamed Scenario"));
                Assert.That(scenario.PlaybackSpeed, Is.EqualTo(2.5));
                Assert.That(scenario.InitialState, Is.SameAs(updatedInitialState));
                Assert.That(scenarioVm.CounterSeeds.Single().InPort, Is.EqualTo(4u));
                Assert.That(scenarioVm.JourneyStates.Single().IsActive, Is.True);
            }

            // Reopen from disk in a fresh Solution instance.
            var reopened = new Solution();
            await reopened.LoadAsync(solutionPath).ConfigureAwait(false);
            var reopenedScenario = reopened.Projects.Single().AutomationScenarios.Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(reopenedScenario.Name, Is.EqualTo("Renamed Scenario"));
                Assert.That(reopenedScenario.PlaybackSpeed, Is.EqualTo(2.5));
                Assert.That(reopenedScenario.InitialState.CounterSeeds.Single().Count, Is.EqualTo(9UL));
                Assert.That(reopenedScenario.InitialState.JourneyStates.Single().IsActive, Is.True);
            }

            // Undo all 3 edits in reverse order.
            var savesBeforeHistoryReplay = GetSavedCount(savedPayloads);
            Assert.That(session.History.Undo(), Is.True);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(scenario.InitialState.CounterSeeds, Is.Empty);
                Assert.That(scenario.InitialState.JourneyStates.Single().IsActive, Is.False);
                Assert.That(scenarioVm.CounterSeeds, Is.Empty);
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(session.History.Undo(), Is.True);
                Assert.That(scenario.PlaybackSpeed, Is.EqualTo(1.0));

                Assert.That(session.History.Undo(), Is.True);
                Assert.That(scenario.Name, Is.EqualTo("Initial Name"));

                // Redo back to final state.
                Assert.That(session.History.Redo(), Is.True);
                Assert.That(session.History.Redo(), Is.True);
                Assert.That(session.History.Redo(), Is.True);
                Assert.That(scenario.Name, Is.EqualTo("Renamed Scenario"));
                Assert.That(scenario.PlaybackSpeed, Is.EqualTo(2.5));
                Assert.That(scenario.InitialState.CounterSeeds.Single().Count, Is.EqualTo(9UL));
            }

            await WaitUntilAsync(() => !session.HasUnsavedChanges && GetSavedCount(savedPayloads) >= savesBeforeHistoryReplay + 6)
                .ConfigureAwait(false);

            // Structured mutation for inputs & expectations is also undoable and triggers save.
            var savesBeforeMutation = GetSavedCount(savedPayloads);
            AutomationScenarioEditingService.ApplyScenarioMutation(
                session,
                project,
                scenarioVm,
                "Add synthetic input",
                model => model.Inputs.Add(new FeedbackSyntheticInput
                {
                    AtTicks = TimeSpan.FromMilliseconds(150).Ticks,
                    Order = 0,
                    InPort = 1,
                    IsActive = true
                }));

            await WaitUntilAsync(() => !session.HasUnsavedChanges && GetSavedCount(savedPayloads) >= savesBeforeMutation + 1)
                .ConfigureAwait(false);
            Assert.That(scenarioVm.Inputs.Single().AtMilliseconds, Is.EqualTo(150.0));
            var savesBeforeInputReplay = GetSavedCount(savedPayloads);
            session.History.Undo();
            Assert.That(scenarioVm.Inputs, Is.Empty);
            session.History.Redo();
            Assert.That(scenarioVm.Inputs, Has.Count.EqualTo(1));
            await WaitUntilAsync(() => !session.HasUnsavedChanges && GetSavedCount(savedPayloads) >= savesBeforeInputReplay + 2)
                .ConfigureAwait(false);
        }
        finally
        {
            if (session is not null)
            {
                session.BeginShutdown();
                await session.DrainPendingSaveAsync().ConfigureAwait(false);
            }

            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public static async Task StructuredNestedEdits_CreateSingleHistoryStep_SuppressRefreshDuplicates_AndValidateNames()
    {
        var stop = new Station { Name = "Stop 1" };
        var journey = new Journey { Name = "Line 1", Stations = [stop] };
        var workflow = new Workflow { Name = "Arrival" };
        var primary = new AutomationScenario { Name = "Primary" };
        var sibling = new AutomationScenario { Name = "Sibling" };
        var project = new Project
        {
            Name = "Layout",
            Journeys = [journey],
            Workflows = [workflow],
            AutomationScenarios = [primary, sibling]
        };

        var savedPayloads = new List<string>();
        var io = CreateTempDiskSolutionIo(savedPayloads);
        var tempDir = Directory.CreateTempSubdirectory("mobaflow-scenario-nested-");
        var session = CreateSession(new Solution { Name = "Nested Solution", Projects = [project] }, io);
        session.CurrentSolutionPath = Path.Combine(tempDir.FullName, "solution.json");

        try
        {
            var primaryVm = session.SelectedProject!.AutomationScenarios[0];
            var historyBefore = session.History.UndoCount;
            var savesBefore = savedPayloads.Count;

            // 1. Scalar mutation via ApplyScenarioMutation produces exactly 1 history entry & 1 save (no duplicate Refresh save).
            var applied = AutomationScenarioEditingService.ApplyScenarioMutation(
                session,
                project,
                primaryVm,
                "Bulk scalar update",
                m =>
                {
                    m.Name = "Primary Updated";
                    m.PlaybackSpeed = 1.5;
                });

            await WaitUntilAsync(() => GetSavedCount(savedPayloads) > savesBefore).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(applied, Is.True);
                Assert.That(session.History.UndoCount, Is.EqualTo(historyBefore + 1));
                Assert.That(GetSavedCount(savedPayloads), Is.EqualTo(savesBefore + 1));
            }

            // 2. Direct Refresh() triggers zero history entries and zero saves.
            primaryVm.Refresh();
            await Task.Delay(30).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(session.History.UndoCount, Is.EqualTo(historyBefore + 1));
                Assert.That(GetSavedCount(savedPayloads), Is.EqualTo(savesBefore + 1));
            }

            // 3. Name uniqueness check (case-insensitive, trimmed, excludes own scenario ID).
            using (Assert.EnterMultipleScope())
            {
                Assert.That(AutomationScenarioEditingService.IsNameInvalidOrDuplicate(project, "  sibling  ", primary.Id), Is.True);
                Assert.That(AutomationScenarioEditingService.IsNameInvalidOrDuplicate(project, "   ", primary.Id), Is.True);
                Assert.That(AutomationScenarioEditingService.IsNameInvalidOrDuplicate(project, "Primary Updated", primary.Id), Is.False);
                Assert.That(AutomationScenarioEditingService.IsNameInvalidOrDuplicate(project, "Unique Name", primary.Id), Is.False);
            }

            // 4. Nested CRUD helpers are each undoable, redoable, and keep read-only wrapper projections synchronized.
            var savesBeforeNestedEdits = GetSavedCount(savedPayloads);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(AutomationScenarioEditingService.SetJourneySelected(session, project, primaryVm, journey.Id, true), Is.True);
                Assert.That(primaryVm.SelectedJourneyIds, Is.EqualTo(new[] { journey.Id }));
                Assert.That(AutomationScenarioEditingService.SetWorkflowSelected(session, project, primaryVm, workflow.Id, true), Is.True);
                Assert.That(primaryVm.SelectedWorkflowIds, Is.EqualTo(new[] { workflow.Id }));

                Assert.That(AutomationScenarioEditingService.SetCounterSeed(session, project, primaryVm, 5, 42), Is.True);
                Assert.That(primaryVm.CounterSeeds.Single().Count, Is.EqualTo(42UL));
                Assert.That(AutomationScenarioEditingService.SetCounterSeed(session, project, primaryVm, 5, 99), Is.True);
                Assert.That(primaryVm.CounterSeeds.Single().Count, Is.EqualTo(99UL));
                Assert.That(AutomationScenarioEditingService.RemoveCounterSeed(session, project, primaryVm, 5), Is.True);
                Assert.That(primaryVm.CounterSeeds, Is.Empty);

                Assert.That(AutomationScenarioEditingService.SetJourneyInitialState(session, project, primaryVm, journey.Id, true, stop.Id, 0), Is.True);
                Assert.That(primaryVm.JourneyStates.Single().IsActive, Is.True);

                var input = new FeedbackSyntheticInput { AtTicks = 250 * TimeSpan.TicksPerMillisecond, Order = 0, InPort = 2, IsActive = true };
                Assert.That(AutomationScenarioEditingService.AddOrUpdateFeedbackInput(session, project, primaryVm, input), Is.True);
                Assert.That(primaryVm.Inputs.Single().AtMilliseconds, Is.EqualTo(250.0));
                Assert.That(AutomationScenarioEditingService.RemoveInput(session, project, primaryVm, input.Id), Is.True);
                Assert.That(primaryVm.Inputs, Is.Empty);

                var expectation = new InvocationExpectation { Label = "Arrive", WorkflowId = workflow.Id };
                Assert.That(AutomationScenarioEditingService.AddOrUpdateExpectation(session, project, primaryVm, expectation), Is.True);
                Assert.That(primaryVm.Expectations.Single().Label, Is.EqualTo("Arrive"));
                Assert.That(AutomationScenarioEditingService.RemoveExpectation(session, project, primaryVm, expectation.Id), Is.True);
                Assert.That(primaryVm.Expectations, Is.Empty);

                // Undo expectation removal and verify restoration.
                Assert.That(session.History.Undo(), Is.True);
                Assert.That(primaryVm.Expectations.Single().Id, Is.EqualTo(expectation.Id));
                Assert.That(session.History.Redo(), Is.True);
                Assert.That(primaryVm.Expectations, Is.Empty);
            }

            // Wait for all 12 queued saves from step 4 (10 nested edits + Undo + Redo) to complete before
            // baselining save counts for negative guard assertions. Waiting only on !session.HasUnsavedChanges
            // is insufficient because an earlier queued save can take a snapshot containing the latest
            // _saveRequestedVersion and clear HasUnsavedChanges while subsequent queued saves are still pending.
            const int expectedNestedEditSaves = 12;
            await WaitUntilAsync(() => !session.HasUnsavedChanges
                && GetSavedCount(savedPayloads) >= savesBeforeNestedEdits + expectedNestedEditSaves).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(session.HasUnsavedChanges, Is.False);
                Assert.That(GetSavedCount(savedPayloads), Is.EqualTo(savesBeforeNestedEdits + expectedNestedEditSaves));
            }

            // 5. Validation & exception rollback inside ApplyScenarioMutation:
            var undoBeforeGuards = session.History.UndoCount;
            var savesBeforeGuards = GetSavedCount(savedPayloads);
            var originalId = primary.Id;

            var dupRejected = AutomationScenarioEditingService.ApplyScenarioMutation(
                session, project, primaryVm, "Duplicate rename", m => m.Name = "  sibling ");
            var blankRejected = AutomationScenarioEditingService.ApplyScenarioMutation(
                session, project, primaryVm, "Blank rename", m => m.Name = "  ");
            var idRejected = AutomationScenarioEditingService.ApplyScenarioMutation(
                session, project, primaryVm, "Mutate ID", m => m.Id = Guid.NewGuid());
            Assert.Throws<InvalidOperationException>(() =>
                AutomationScenarioEditingService.ApplyScenarioMutation(
                    session,
                    project,
                    primaryVm,
                    "Partial fault",
                    m =>
                    {
                        m.PlaybackSpeed = 9.0;
                        throw new InvalidOperationException("Boom");
                    }));

            await Task.Delay(30).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(dupRejected, Is.False);
                Assert.That(blankRejected, Is.False);
                Assert.That(idRejected, Is.False);
                Assert.That(primary.Id, Is.EqualTo(originalId));
                Assert.That(primary.Name, Is.EqualTo("Primary Updated"));
                Assert.That(primary.PlaybackSpeed, Is.EqualTo(1.5));
                Assert.That(session.History.UndoCount, Is.EqualTo(undoBeforeGuards));
                Assert.That(session.HasUnsavedChanges, Is.False);
                Assert.That(GetSavedCount(savedPayloads), Is.EqualTo(savesBeforeGuards));
            }
        }
        finally
        {
            session.BeginShutdown();
            await session.DrainPendingSaveAsync().ConfigureAwait(false);
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public static void ReconcileInitialState_UpdatesMissingRemovedAndStaleJourneysOnlyWhenInvoked()
    {
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        var keptJourney = new Journey { Name = "Kept", Stations = [stop1, stop2] };
        var addedJourney = new Journey { Name = "Added" };
        var removedJourneyId = Guid.NewGuid();

        var scenario = new AutomationScenario
        {
            Name = "Needs Reconcile",
            InitialState = new AutomationInitialState
            {
                JourneyStates =
                {
                    new JourneyInitialState
                    {
                        JourneyId = keptJourney.Id,
                        IsActive = true,
                        CurrentStopId = stop2.Id,
                        CurrentStopIndex = 0
                    },
                    new JourneyInitialState
                    {
                        JourneyId = removedJourneyId,
                        IsActive = true
                    }
                }
            }
        };

        var project = new Project { Journeys = [keptJourney, addedJourney], AutomationScenarios = [scenario] };
        Assert.That(scenario.FindDefinitionIssues(project), Is.Not.Empty);

        var changed = AutomationScenarioEditingService.ReconcileInitialState(scenario, project);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(changed, Is.True);
            Assert.That(scenario.FindDefinitionIssues(project), Is.Empty);
            Assert.That(scenario.InitialState.JourneyStates, Has.Count.EqualTo(2));
            Assert.That(scenario.InitialState.JourneyStates.First(s => s.JourneyId == keptJourney.Id).CurrentStopIndex, Is.EqualTo(1));
            Assert.That(scenario.InitialState.JourneyStates.First(s => s.JourneyId == addedJourney.Id).IsActive, Is.False);
            Assert.That(scenario.InitialState.JourneyStates.First(s => s.JourneyId == addedJourney.Id).CurrentStopId, Is.Null);
        }
    }

    private static SolutionSession CreateSession(Solution solution, ISolutionIoService? io)
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(d => d.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(a => a());
        dispatcher.Setup(d => d.InvokeOnUiAsync(It.IsAny<Func<Task<SolutionSaveResult>>>()))
            .Returns<Func<Task<SolutionSaveResult>>>(f => f());

        var runtimeHost = new Mock<IProjectRuntimeHost>();
        runtimeHost.SetupGet(r => r.ConnectedProjectIds).Returns(Array.Empty<Guid>());

        return new SolutionSession(
            solution,
            io ?? TestFileServices.CreateMock().Object,
            dispatcher.Object,
            runtimeHost.Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default);
    }

    private static ISolutionIoService CreateTempDiskSolutionIo(List<string> savedPayloads)
    {
        var io = new Mock<ISolutionIoService>();
        io.SetupGet(x => x.CanPersist).Returns(true);
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()))
            .Returns<Solution, string>(async (solution, path) =>
            {
                var json = JsonSerializer.Serialize(solution, JsonOptions.Default);
                await File.WriteAllTextAsync(path, json).ConfigureAwait(false);
                lock (savedPayloads)
                {
                    savedPayloads.Add(json);
                }

                return (true, path, (string?)null);
            });
        return io.Object;
    }

    private static int GetSavedCount(List<string> savedPayloads)
    {
        lock (savedPayloads)
        {
            return savedPayloads.Count;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}
