// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Domain;

using System.Text.Json;

using Moba.Domain;

[TestFixture]
internal static class AutomationScenarioDefinitionTests
{
    [Test]
    public static void Scenario_RoundTripWithDomainJsonOptions_PreservesCamelCaseAndTypedDiscriminators()
    {
        var journeyId = Guid.NewGuid();
        var stopId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var inputId = Guid.NewGuid();
        var effectExpectationId = Guid.NewGuid();
        var invocationExpectationId = Guid.NewGuid();
        var stateExpectationId = Guid.NewGuid();
        var absenceExpectationId = Guid.NewGuid();
        var orderedGroupId = Guid.NewGuid();

        var scenario = new AutomationScenario
        {
            Id = Guid.NewGuid(),
            Name = "Station arrival test",
            PlaybackSpeed = 2.5,
            SelectedJourneyIds = { journeyId },
            SelectedWorkflowIds = { workflowId },
            InitialState = new AutomationInitialState
            {
                CounterSeeds = { new AutomationCounterSeed { InPort = 1, Count = 10 } },
                JourneyStates =
                {
                    new JourneyInitialState
                    {
                        JourneyId = journeyId,
                        IsActive = true,
                        CurrentStopId = stopId,
                        CurrentStopIndex = 1
                    }
                }
            },
            Inputs =
            {
                new FeedbackSyntheticInput
                {
                    Id = inputId,
                    AtTicks = TimeSpan.FromMilliseconds(250).Ticks,
                    Order = 0,
                    InPort = 1,
                    IsActive = true
                }
            },
            Expectations =
            {
                new EffectExpectation
                {
                    Id = effectExpectationId,
                    Kind = AutomationEffectKind.Command,
                    WorkflowId = workflowId,
                    ActionId = actionId,
                    Address = 12,
                    TimeWindow = new AutomationTimeWindow { FromTicks = 0, ToTicks = TimeSpan.FromSeconds(5).Ticks },
                    Count = OccurrenceConstraint.Range(1, 2)
                },
                new InvocationExpectation
                {
                    Id = invocationExpectationId,
                    WorkflowId = workflowId,
                    JourneyId = journeyId,
                    InPort = 1
                },
                new StateExpectation
                {
                    Id = stateExpectationId,
                    Scope = AutomationStateScope.Final,
                    TargetKind = AutomationStateTargetKind.Counter,
                    InPort = 1,
                    ExpectedCount = 12
                },
                new AbsenceExpectation
                {
                    Id = absenceExpectationId,
                    Target = new InvocationExpectation
                    {
                        Id = Guid.NewGuid(),
                        WorkflowId = Guid.NewGuid()
                    }
                },
                new OrderedGroupExpectation
                {
                    Id = orderedGroupId,
                    SlotExpectationIds = { effectExpectationId, invocationExpectationId }
                }
            }
        };

        var json = JsonSerializer.Serialize(scenario, JsonOptions.Default);
        var roundTripped = JsonSerializer.Deserialize<AutomationScenario>(json, JsonOptions.Default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(json, Does.Contain("\"playbackSpeed\": 2.5"));
            Assert.That(json, Does.Contain("\"$type\": \"feedback\""));
            Assert.That(json, Does.Contain("\"$type\": \"effect\""));
            Assert.That(json, Does.Contain("\"$type\": \"invocation\""));
            Assert.That(json, Does.Contain("\"$type\": \"state\""));
            Assert.That(json, Does.Contain("\"$type\": \"absence\""));
            Assert.That(json, Does.Contain("\"$type\": \"orderedGroup\""));
            Assert.That(json, Does.Not.Contain("runId").IgnoreCase);
            Assert.That(json, Does.Not.Contain("trace").IgnoreCase);

            Assert.That(roundTripped, Is.Not.Null);
            Assert.That(roundTripped!.Id, Is.EqualTo(scenario.Id));
            Assert.That(roundTripped.Name, Is.EqualTo("Station arrival test"));
            Assert.That(roundTripped.PlaybackSpeed, Is.EqualTo(2.5));
            Assert.That(roundTripped.InitialState.CounterSeeds, Has.Count.EqualTo(1));
            Assert.That(roundTripped.InitialState.CounterSeeds[0].Count, Is.EqualTo(10UL));
            Assert.That(roundTripped.InitialState.JourneyStates[0].CurrentStopIndex, Is.EqualTo(1));
            Assert.That(roundTripped.Inputs[0], Is.TypeOf<FeedbackSyntheticInput>());
            Assert.That(((FeedbackSyntheticInput)roundTripped.Inputs[0]).InPort, Is.EqualTo(1U));
            Assert.That(roundTripped.Expectations, Has.Count.EqualTo(5));
            Assert.That(roundTripped.Expectations[0], Is.TypeOf<EffectExpectation>());
            Assert.That(((EffectExpectation)roundTripped.Expectations[0]).Count.MaxCount, Is.EqualTo(2));
            Assert.That(roundTripped.Expectations[3], Is.TypeOf<AbsenceExpectation>());
            Assert.That(roundTripped.Expectations[4], Is.TypeOf<OrderedGroupExpectation>());
        }
    }

    [Test]
    public static void Scenario_DefaultValuesAndInitialStateStopConstraints_AreEnforced()
    {
        var emptyJourney = new Journey { Name = "Empty" };
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        var populatedJourney = new Journey { Name = "Line 1", Stations = [stop1, stop2] };
        var project = new Project { Journeys = [emptyJourney, populatedJourney] };

        var validScenario = new AutomationScenario
        {
            Name = "Valid",
            InitialState = new AutomationInitialState
            {
                JourneyStates =
                {
                    new JourneyInitialState { JourneyId = emptyJourney.Id, IsActive = false, CurrentStopId = null, CurrentStopIndex = null },
                    new JourneyInitialState { JourneyId = populatedJourney.Id, IsActive = true, CurrentStopId = stop2.Id, CurrentStopIndex = 1 }
                }
            }
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validScenario.PlaybackSpeed, Is.EqualTo(1.0));
            Assert.That(validScenario.FindDefinitionIssues(project), Is.Empty);
        }

        var invalidEmptyJourney = new AutomationScenario
        {
            Name = "Invalid empty stop",
            InitialState = new AutomationInitialState
            {
                JourneyStates =
                {
                    new JourneyInitialState { JourneyId = emptyJourney.Id, IsActive = true, CurrentStopId = stop1.Id, CurrentStopIndex = 0 },
                    new JourneyInitialState { JourneyId = populatedJourney.Id, IsActive = true, CurrentStopId = stop1.Id, CurrentStopIndex = 0 }
                }
            }
        };

        var mismatchedPopulated = new AutomationScenario
        {
            Name = "Mismatched stop",
            InitialState = new AutomationInitialState
            {
                JourneyStates =
                {
                    new JourneyInitialState { JourneyId = emptyJourney.Id, IsActive = false, CurrentStopId = null, CurrentStopIndex = null },
                    new JourneyInitialState { JourneyId = populatedJourney.Id, IsActive = true, CurrentStopId = stop2.Id, CurrentStopIndex = 0 }
                }
            }
        };

        var missingJourney = new AutomationScenario
        {
            Name = "Missing journey",
            InitialState = new AutomationInitialState
            {
                JourneyStates =
                {
                    new JourneyInitialState { JourneyId = emptyJourney.Id, IsActive = false, CurrentStopId = null, CurrentStopIndex = null }
                }
            }
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(invalidEmptyJourney.FindDefinitionIssues(project), Is.Not.Empty);
            Assert.That(mismatchedPopulated.FindDefinitionIssues(project), Is.Not.Empty);
            Assert.That(missingJourney.FindDefinitionIssues(project), Is.Not.Empty);
        }
    }

    [Test]
    public static void Scenario_RejectsInvalidSpeedInputsAndExpectationConstraints()
    {
        var inputTime = TimeSpan.FromMilliseconds(100).Ticks;
        var invalidSpeed = new AutomationScenario { Name = "BadSpeed", PlaybackSpeed = 0.0 };
        var nanSpeed = new AutomationScenario { Name = "NaNSpeed", PlaybackSpeed = double.NaN };
        var negativeTicks = new AutomationScenario
        {
            Name = "NegTick",
            Inputs = { new FeedbackSyntheticInput { AtTicks = -1, Order = 0, InPort = 1 } }
        };
        var overflowTicks = new AutomationScenario
        {
            Name = "OverflowTick",
            Inputs = { new FeedbackSyntheticInput { AtTicks = long.MaxValue, Order = 0, InPort = 1 } }
        };
        var duplicateTimeOrder = new AutomationScenario
        {
            Name = "DupPair",
            Inputs =
            {
                new FeedbackSyntheticInput { AtTicks = inputTime, Order = 1, InPort = 1 },
                new FeedbackSyntheticInput { AtTicks = inputTime, Order = 1, InPort = 2 }
            }
        };

        var effectId = Guid.NewGuid();
        var badAbsenceCount = new AutomationScenario
        {
            Name = "AbsenceWithCount",
            Expectations =
            {
                new AbsenceExpectation
                {
                    Target = new InvocationExpectation { WorkflowId = Guid.NewGuid() },
                    ForbiddenCount = OccurrenceConstraint.Exact(1)
                }
            }
        };
        var badOrderedGroup = new AutomationScenario
        {
            Name = "DupOrderedSlot",
            Expectations =
            {
                new EffectExpectation { Id = effectId, Kind = AutomationEffectKind.Command },
                new OrderedGroupExpectation { SlotExpectationIds = { effectId, effectId } }
            }
        };
        var badRange = new AutomationScenario
        {
            Name = "BadRange",
            Expectations =
            {
                new EffectExpectation
                {
                    Kind = AutomationEffectKind.Audio,
                    Count = new OccurrenceConstraint { MinCount = 3, MaxCount = 1 }
                }
            }
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(invalidSpeed.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(nanSpeed.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(negativeTicks.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(overflowTicks.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(duplicateTimeOrder.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(badAbsenceCount.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(badOrderedGroup.FindDefinitionIssues(), Is.Not.Empty);
            Assert.That(badRange.FindDefinitionIssues(), Is.Not.Empty);
        }
    }
}
