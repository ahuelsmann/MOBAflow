// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Domain;

using Moba.Domain;

/// <summary>
/// Exact-message validation tests for automation scenario definitions. They pin every issue text and branch so the
/// Domain mutation lane (#583) detects removed checks, inverted conditions and blanked messages.
/// </summary>
// Issue lists are appended by sequential checks in source order, so exact-order assertions are deterministic by construction.
// Messages embed numbers, so the culture is pinned to keep formatting (for example the minus sign) stable.
[TestFixture]
[SetCulture("en-US")]
[SetUICulture("en-US")]
internal static class AutomationDefinitionValidationTests
{
    private static readonly Guid IdA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid IdB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid IdC = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static string[] Issues(params string[] issues) => issues;

    private static AutomationScenario ValidScenario(string name = "S") => new() { Id = IdA, Name = name };

    private static (Project Project, Journey Journey) ProjectWithJourney(int stationCount)
    {
        var project = new Project();
        var journey = new Journey { Id = IdA, Name = "J1" };
        for (var i = 0; i < stationCount; i++)
        {
            journey.Stations.Add(new Station { Id = Guid.NewGuid(), Name = "St" + i });
        }

        project.Journeys.Add(journey);
        return (project, journey);
    }

    // ---- AutomationTimeWindow ----

    [Test]
    public static void TimeWindow_ValidAndUnbounded_HasNoIssues()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new AutomationTimeWindow().FindIssues(), Is.Empty);
            Assert.That(new AutomationTimeWindow { FromTicks = 0, ToTicks = 0 }.FindIssues(), Is.Empty);
            Assert.That(new AutomationTimeWindow { FromTicks = 1, ToTicks = 2 }.FindIssues(), Is.Empty);
        }
    }

    [Test]
    public static void TimeWindow_NegativeFrom_ReportsExactIssue()
    {
        Assert.That(
            new AutomationTimeWindow { FromTicks = -1 }.FindIssues(),
            Is.EqualTo(Issues("TimeWindow FromTicks must be non-negative and within virtual clock range.")));
    }

    [Test]
    public static void TimeWindow_NegativeTo_ReportsExactIssue()
    {
        Assert.That(
            new AutomationTimeWindow { ToTicks = -1 }.FindIssues(),
            Is.EqualTo(Issues("TimeWindow ToTicks must be non-negative and within virtual clock range.")));
    }

    [Test]
    public static void TimeWindow_FromAfterTo_ReportsExactIssue()
    {
        Assert.That(
            new AutomationTimeWindow { FromTicks = 5, ToTicks = 4 }.FindIssues(),
            Is.EqualTo(Issues("TimeWindow FromTicks must not exceed ToTicks.")));
    }

    // ---- AutomationVirtualClockBounds ----

    [Test]
    public static void VirtualClockBounds_AcceptsZeroAndMaxAndRejectsOutside()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(AutomationVirtualClockBounds.MaxRelativeTicks, Is.EqualTo(DateTimeOffset.MaxValue.UtcTicks - AutomationVirtualClockBounds.EpochUtc.UtcTicks));
            Assert.That(AutomationVirtualClockBounds.IsValidRelativeTicks(0), Is.True);
            Assert.That(AutomationVirtualClockBounds.IsValidRelativeTicks(AutomationVirtualClockBounds.MaxRelativeTicks), Is.True);
            Assert.That(AutomationVirtualClockBounds.IsValidRelativeTicks(AutomationVirtualClockBounds.MaxRelativeTicks + 1), Is.False);
            Assert.That(AutomationVirtualClockBounds.IsValidRelativeTicks(-1), Is.False);
        }
    }

    // ---- OccurrenceConstraint ----

    [Test]
    public static void OccurrenceConstraint_ZeroMin_IsValid_AndNegativeMinReportsOnlyMinIssue()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(OccurrenceConstraint.Exact(0).FindIssues(), Is.Empty);
            Assert.That(
                OccurrenceConstraint.Range(-1, 3).FindIssues(),
                Is.EqualTo(Issues("OccurrenceConstraint MinCount must be non-negative.")));
        }
    }

    [Test]
    public static void OccurrenceConstraint_MaxBelowMin_ReportsExactIssue()
    {
        Assert.That(
            OccurrenceConstraint.Range(3, 2).FindIssues(),
            Is.EqualTo(Issues("OccurrenceConstraint MaxCount must be greater than or equal to MinCount.")));
    }

    // ---- Expectation base / effect / invocation ----

    [Test]
    public static void Expectation_EmptyId_ReportsExactIssue_AndNonEmptyIdDoesNot()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                new EffectExpectation { Id = Guid.Empty }.FindIssues(),
                Is.EqualTo(Issues("Expectation Id must not be empty.")));
            Assert.That(new EffectExpectation { Id = IdA }.FindIssues(), Is.Empty);
        }
    }

    [Test]
    public static void EffectExpectation_ZeroInPort_TimeWindowAndCount_AreValidated()
    {
        using (Assert.EnterMultipleScope())
        {
            var expectation = new EffectExpectation
            {
                Id = IdA,
                InPort = 0,
                TimeWindow = new AutomationTimeWindow { FromTicks = -1 },
                Count = OccurrenceConstraint.Range(2, 1),
            };

            Assert.That(
                expectation.FindIssues(),
                Is.EqualTo(Issues(
                    "EffectExpectation InPort must be greater than zero when specified.",
                    "TimeWindow FromTicks must be non-negative and within virtual clock range.",
                    "OccurrenceConstraint MaxCount must be greater than or equal to MinCount.")));
            Assert.That(new EffectExpectation { Id = IdA, InPort = 1 }.FindIssues(), Is.Empty);
        }
    }

    [Test]
    public static void InvocationExpectation_ZeroInPort_TimeWindowAndCount_AreValidated()
    {
        using (Assert.EnterMultipleScope())
        {
            var expectation = new InvocationExpectation
            {
                Id = IdA,
                InPort = 0,
                TimeWindow = new AutomationTimeWindow { ToTicks = -1 },
                Count = OccurrenceConstraint.Range(-1, 1),
            };

            Assert.That(
                expectation.FindIssues(),
                Is.EqualTo(Issues(
                    "InvocationExpectation InPort must be greater than zero when specified.",
                    "TimeWindow ToTicks must be non-negative and within virtual clock range.",
                    "OccurrenceConstraint MinCount must be non-negative.")));
            Assert.That(new InvocationExpectation { Id = IdA, InPort = 1 }.FindIssues(), Is.Empty);
            Assert.That(new InvocationExpectation { Id = IdA }.FindIssues(), Is.Empty);
        }
    }

    // ---- StateExpectation ----

    [Test]
    public static void StateExpectation_CounterTarget_RequiresPositiveInPort()
    {
        using (Assert.EnterMultipleScope())
        {
            const string message = "Counter StateExpectation must specify a positive InPort.";
            Assert.That(new StateExpectation { Id = IdA, InPort = null }.FindIssues(), Is.EqualTo(Issues(message)));
            Assert.That(new StateExpectation { Id = IdA, InPort = 0 }.FindIssues(), Is.EqualTo(Issues(message)));
            Assert.That(new StateExpectation { Id = IdA, InPort = 2 }.FindIssues(), Is.Empty);
        }
    }

    [Test]
    public static void StateExpectation_JourneyTarget_RequiresNonEmptyJourneyId()
    {
        const string message = "Journey StateExpectation must specify a non-empty JourneyId.";
        static StateExpectation Create(Guid? journeyId) => new()
        {
            Id = IdA,
            TargetKind = AutomationStateTargetKind.Journey,
            JourneyId = journeyId,
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Create(null).FindIssues(), Is.EqualTo(Issues(message)));
            Assert.That(Create(Guid.Empty).FindIssues(), Is.EqualTo(Issues(message)));
            Assert.That(Create(IdB).FindIssues(), Is.Empty);
        }
    }

    [Test]
    public static void StateExpectation_SnapshotScopesRejectWindowAndCount_TransitionAllowsThem()
    {
        const string message = "Initial and Final snapshot StateExpectations evaluate once and cannot specify TimeWindow or Count.";
        foreach (var scope in new[] { AutomationStateScope.Initial, AutomationStateScope.Final })
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(
                    new StateExpectation { Id = IdA, InPort = 1, Scope = scope, TimeWindow = new AutomationTimeWindow() }.FindIssues(),
                    Is.EqualTo(Issues(message)));
                Assert.That(
                    new StateExpectation { Id = IdA, InPort = 1, Scope = scope, Count = OccurrenceConstraint.Exact(1) }.FindIssues(),
                    Is.EqualTo(Issues(message)));
                Assert.That(new StateExpectation { Id = IdA, InPort = 1, Scope = scope }.FindIssues(), Is.Empty);
            }
        }

        Assert.That(
            new StateExpectation
            {
                Id = IdA,
                InPort = 1,
                Scope = AutomationStateScope.Transition,
                TimeWindow = new AutomationTimeWindow { FromTicks = 1, ToTicks = 2 },
                Count = OccurrenceConstraint.Exact(1),
            }.FindIssues(),
            Is.Empty);
    }

    [Test]
    public static void StateExpectation_TransitionScope_ValidatesTimeWindowAndCount()
    {
        var expectation = new StateExpectation
        {
            Id = IdA,
            InPort = 1,
            Scope = AutomationStateScope.Transition,
            TimeWindow = new AutomationTimeWindow { FromTicks = 9, ToTicks = 1 },
            Count = OccurrenceConstraint.Range(3, 1),
        };

        Assert.That(
            expectation.FindIssues(),
            Is.EqualTo(Issues(
                "TimeWindow FromTicks must not exceed ToTicks.",
                "OccurrenceConstraint MaxCount must be greater than or equal to MinCount.")));
    }

    // ---- AbsenceExpectation ----

    [Test]
    public static void AbsenceExpectation_MissingTarget_ReportsExactIssue()
    {
        Assert.That(
            new AbsenceExpectation { Id = IdA }.FindIssues(),
            Is.EqualTo(Issues("AbsenceExpectation requires a Target predicate.")));
    }

    [Test]
    public static void AbsenceExpectation_UnsupportedTargets_ReportExactIssue()
    {
        using (Assert.EnterMultipleScope())
        {
            const string message = "AbsenceExpectation Target must be an effect, invocation, or transition state predicate.";
            Assert.That(
                new AbsenceExpectation { Id = IdA, Target = new OrderedGroupExpectation { Id = IdB } }.FindIssues(),
                Is.EqualTo(Issues(message)));
            Assert.That(
                new AbsenceExpectation { Id = IdA, Target = new StateExpectation { Id = IdB, InPort = 1, Scope = AutomationStateScope.Final } }.FindIssues(),
                Is.EqualTo(Issues(message)));
        }
    }

    [Test]
    public static void AbsenceExpectation_ValidTargets_AreAcceptedAndTheirIssuesPropagated()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(new AbsenceExpectation { Id = IdA, Target = new EffectExpectation { Id = IdB } }.FindIssues(), Is.Empty);
            Assert.That(new AbsenceExpectation { Id = IdA, Target = new InvocationExpectation { Id = IdB } }.FindIssues(), Is.Empty);
            Assert.That(
                new AbsenceExpectation
                {
                    Id = IdA,
                    Target = new StateExpectation { Id = IdB, InPort = 1, Scope = AutomationStateScope.Transition },
                }.FindIssues(),
                Is.Empty);
            Assert.That(
                new AbsenceExpectation { Id = IdA, Target = new EffectExpectation { Id = Guid.Empty } }.FindIssues(),
                Is.EqualTo(Issues("Expectation Id must not be empty.")));
        }
    }

    [Test]
    public static void AbsenceExpectation_ForbiddenCount_OnlyZeroIsAccepted()
    {
        const string message = "AbsenceExpectation enforces zero matches and cannot specify a positive count.";
        static AbsenceExpectation Create(int min, int max) => new()
        {
            Id = IdA,
            Target = new EffectExpectation { Id = IdB },
            ForbiddenCount = OccurrenceConstraint.Range(min, max),
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Create(0, 0).FindIssues(), Is.Empty);
            Assert.That(Create(1, 1).FindIssues(), Is.EqualTo(Issues(message)));
            Assert.That(Create(0, 2).FindIssues(), Is.EqualTo(Issues(message)));
        }
    }

    [Test]
    public static void AbsenceExpectation_TimeWindow_IsValidated()
    {
        Assert.That(
            new AbsenceExpectation
            {
                Id = IdA,
                Target = new EffectExpectation { Id = IdB },
                TimeWindow = new AutomationTimeWindow { FromTicks = 2, ToTicks = 1 },
            }.FindIssues(),
            Is.EqualTo(Issues("TimeWindow FromTicks must not exceed ToTicks.")));
    }

    // ---- OrderedGroupExpectation ----

    [Test]
    public static void OrderedGroup_TooFewSlots_ReportsExactIssue()
    {
        using (Assert.EnterMultipleScope())
        {
            var group = new OrderedGroupExpectation { Id = IdA };
            group.SlotExpectationIds.Add(IdB);
            Assert.That(group.FindIssues(), Is.EqualTo(Issues("OrderedGroupExpectation must contain at least two slots.")));

            group.SlotExpectationIds.Add(IdC);
            Assert.That(group.FindIssues(), Is.Empty);
        }
    }

    [Test]
    public static void OrderedGroup_EmptySelfAndDuplicateSlots_ReportExactIssues()
    {
        var group = new OrderedGroupExpectation { Id = IdA };
        group.SlotExpectationIds.Add(Guid.Empty);
        group.SlotExpectationIds.Add(IdA);
        group.SlotExpectationIds.Add(IdB);
        group.SlotExpectationIds.Add(IdB);

        Assert.That(
            group.FindIssues(),
            Is.EqualTo(Issues(
                "OrderedGroupExpectation slot reference must not be empty.",
                "OrderedGroupExpectation cannot reference itself.",
                $"OrderedGroupExpectation contains duplicate slot reference {IdB}.")));
    }

    // ---- SyntheticInput ----

    [Test]
    public static void SyntheticInput_Defaults_AreActiveWithNewId()
    {
        var input = new FeedbackSyntheticInput();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(input.IsActive, Is.True);
            Assert.That(input.InPort, Is.Zero);
            Assert.That(input.Id, Is.Not.EqualTo(Guid.Empty));
        }
    }

    [Test]
    public static void SyntheticInput_InvalidFields_ReportExactIssues()
    {
        var input = new FeedbackSyntheticInput
        {
            Id = Guid.Empty,
            AtTicks = -5,
            Order = -2,
            InPort = 0,
        };

        Assert.That(
            input.FindIssues(),
            Is.EqualTo(Issues(
                "Synthetic input Id must not be empty.",
                "Synthetic input AtTicks (-5) must be non-negative and within virtual clock range.",
                "Synthetic input Order (-2) must be non-negative.",
                "Feedback synthetic input InPort must be greater than zero.")));
    }

    [Test]
    public static void SyntheticInput_BoundaryValues_AreValid()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                new FeedbackSyntheticInput { Id = IdA, AtTicks = AutomationVirtualClockBounds.MaxRelativeTicks, Order = 0, InPort = 1 }.FindIssues(),
                Is.Empty);
            Assert.That(
                new FeedbackSyntheticInput { Id = IdA, AtTicks = 0, Order = 1, InPort = 1 }.FindIssues(),
                Is.Empty);
            Assert.That(
                new FeedbackSyntheticInput { Id = IdA, AtTicks = AutomationVirtualClockBounds.MaxRelativeTicks + 1, InPort = 1 }.FindIssues(),
                Has.Count.EqualTo(1));
        }
    }

    // ---- AutomationInitialState ----

    [Test]
    public static void InitialState_CounterSeeds_ReportNullZeroAndDuplicate()
    {
        var state = new AutomationInitialState();
        state.CounterSeeds.Add(null!);
        state.CounterSeeds.Add(new AutomationCounterSeed { InPort = 0 });
        state.CounterSeeds.Add(new AutomationCounterSeed { InPort = 4 });
        state.CounterSeeds.Add(new AutomationCounterSeed { InPort = 4 });

        Assert.That(
            state.FindIssues(),
            Is.EqualTo(Issues(
                "Counter seeds must not contain null entries.",
                "Counter seed InPort must be greater than zero.",
                "Duplicate counter seed for InPort 4.")));
    }

    [Test]
    public static void InitialState_JourneyStates_ReportNullEmptyAndDuplicateWithoutProject()
    {
        var state = new AutomationInitialState();
        state.JourneyStates.Add(null!);
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = Guid.Empty });
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdA });
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdA });

        Assert.That(
            state.FindIssues(),
            Is.EqualTo(Issues(
                "Journey states must not contain null entries.",
                "Journey initial state must reference a non-empty JourneyId.",
                $"Duplicate initial state for journey {IdA}.")));
    }

    [Test]
    public static void InitialState_StandaloneStop_RulesAreEnforced()
    {
        static IReadOnlyList<string> Validate(Guid? stopId, int? index)
        {
            var state = new AutomationInitialState();
            state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdA, CurrentStopId = stopId, CurrentStopIndex = index });
            return state.FindIssues();
        }

        var both = $"Journey {IdA} must specify both CurrentStopId and CurrentStopIndex or leave both null.";
        var invalid = $"Journey {IdA} has an invalid CurrentStopId or negative CurrentStopIndex.";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Validate(null, null), Is.Empty);
            Assert.That(Validate(IdB, null), Is.EqualTo(Issues(both)));
            Assert.That(Validate(null, 0), Is.EqualTo(Issues(both)));
            Assert.That(Validate(Guid.Empty, 0), Is.EqualTo(Issues(invalid)));
            Assert.That(Validate(IdB, -1), Is.EqualTo(Issues(invalid)));
            Assert.That(Validate(IdB, 0), Is.Empty);
            Assert.That(Validate(IdB, 3), Is.Empty);
        }
    }

    [Test]
    public static void InitialState_WithProject_UnknownAndMissingJourneysAreReported()
    {
        var (project, _) = ProjectWithJourney(0);
        var state = new AutomationInitialState();
        state.JourneyStates.Add(null!);
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = Guid.Empty });
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdB });

        Assert.That(
            state.FindIssues(project),
            Is.EqualTo(Issues(
                "Journey states must not contain null entries.",
                "Journey initial state must reference a non-empty JourneyId.",
                $"Journey initial state references unknown journey {IdB}.",
                $"Missing explicit initial state for journey 'J1' ({IdA}).")));
    }

    [Test]
    public static void InitialState_WithProject_DuplicateJourneyIdsInProject_UseFirstWithoutThrowing()
    {
        var (project, _) = ProjectWithJourney(0);
        var second = new Journey { Id = IdA, Name = "J2" };
        second.Stations.Add(new Station { Id = Guid.NewGuid(), Name = "Other" });
        project.Journeys.Add(second);
        var state = new AutomationInitialState();
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdA });

        Assert.That(state.FindIssues(project), Is.Empty);
    }

    [Test]
    public static void InitialState_WithProject_EmptyJourneyMustHaveNullStop()
    {
        using (Assert.EnterMultipleScope())
        {
            var (project, _) = ProjectWithJourney(0);
            var state = new AutomationInitialState();
            state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdA, CurrentStopId = IdB });
            const string message = "Empty journey 'J1' must leave CurrentStopId and CurrentStopIndex null.";
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(message)));

            state.JourneyStates[0].CurrentStopId = null;
            state.JourneyStates[0].CurrentStopIndex = 0;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(message)));

            state.JourneyStates[0].CurrentStopIndex = null;
            Assert.That(state.FindIssues(project), Is.Empty);
        }
    }

    [Test]
    public static void InitialState_WithProject_NonEmptyJourneyRequiresBothAndResolvingStop()
    {
        var (project, journey) = ProjectWithJourney(2);
        var state = new AutomationInitialState();
        var journeyState = new JourneyInitialState { JourneyId = IdA };
        state.JourneyStates.Add(journeyState);
        const string missing = "Nonempty journey 'J1' must specify both CurrentStopId and CurrentStopIndex.";
        const string mismatch = "Journey 'J1' CurrentStopId and CurrentStopIndex do not resolve to the same stop.";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(missing)));

            journeyState.CurrentStopId = journey.Stations[0].Id;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(missing)));

            journeyState.CurrentStopId = null;
            journeyState.CurrentStopIndex = 0;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(missing)));

            journeyState.CurrentStopId = journey.Stations[0].Id;
            journeyState.CurrentStopIndex = 0;
            Assert.That(state.FindIssues(project), Is.Empty);

            journeyState.CurrentStopId = journey.Stations[1].Id;
            journeyState.CurrentStopIndex = 1;
            Assert.That(state.FindIssues(project), Is.Empty);

            journeyState.CurrentStopId = journey.Stations[1].Id;
            journeyState.CurrentStopIndex = 0;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(mismatch)));

            journeyState.CurrentStopId = journey.Stations[0].Id;
            journeyState.CurrentStopIndex = -1;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(mismatch)));

            journeyState.CurrentStopIndex = 2;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(mismatch)));

            journeyState.CurrentStopIndex = 3;
            Assert.That(state.FindIssues(project), Is.EqualTo(Issues(mismatch)));
        }
    }

    [Test]
    public static void InitialState_WithProject_DoesNotRunStandaloneStopValidation()
    {
        var (project, _) = ProjectWithJourney(1);
        var state = new AutomationInitialState();
        state.JourneyStates.Add(new JourneyInitialState { JourneyId = IdA, CurrentStopId = IdB });

        Assert.That(
            state.FindIssues(project),
            Is.EqualTo(Issues("Nonempty journey 'J1' must specify both CurrentStopId and CurrentStopIndex.")));
    }

    // ---- AutomationScenario ----

    [Test]
    public static void Scenario_Defaults_AreEmptyAndSpeedOne()
    {
        var scenario = new AutomationScenario();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(scenario.Name, Is.EqualTo(string.Empty));
            Assert.That(scenario.PlaybackSpeed, Is.EqualTo(1.0));
            Assert.That(scenario.InitialState, Is.Not.Null);
        }
    }

    [Test]
    public static void Scenario_EmptyIdAndName_ReportExactIssues()
    {
        using (Assert.EnterMultipleScope())
        {
            var scenario = new AutomationScenario { Id = Guid.Empty, Name = "   " };
            Assert.That(
                scenario.FindDefinitionIssues(),
                Is.EqualTo(Issues("Scenario Id must not be empty.", "Scenario Name must not be empty.")));

            scenario.Name = null!;
            Assert.That(scenario.FindDefinitionIssues(), Does.Contain("Scenario Name must not be empty."));
            Assert.That(ValidScenario().FindDefinitionIssues(), Is.Empty);
        }
    }

    [Test]
    public static void Scenario_PlaybackSpeed_MustBeFinitePositive()
    {
        const string message = "PlaybackSpeed must be finite and greater than zero.";
        var scenario = ValidScenario();
        foreach (var speed in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
        {
            scenario.PlaybackSpeed = speed;
            Assert.That(scenario.FindDefinitionIssues(), Is.EqualTo(Issues(message)), $"speed {speed}");
        }

        scenario.PlaybackSpeed = 0.5;
        Assert.That(scenario.FindDefinitionIssues(), Is.Empty);
    }

    [Test]
    public static void Scenario_Siblings_DuplicateIdAndNameAreReported_SelfAndNullAreIgnored()
    {
        var scenario = ValidScenario("Alpha");
        var sameId = new AutomationScenario { Id = IdA, Name = "Other" };
        var sameName = new AutomationScenario { Id = IdB, Name = " alpha " };
        var unrelated = new AutomationScenario { Id = IdC, Name = "Beta" };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                scenario.FindDefinitionIssues(null, new[] { scenario, null!, unrelated }),
                Is.Empty);
            Assert.That(
                scenario.FindDefinitionIssues(null, new[] { sameId }),
                Is.EqualTo(Issues($"Duplicate scenario Id {IdA}.")));
            Assert.That(
                scenario.FindDefinitionIssues(null, new[] { sameName }),
                Is.EqualTo(Issues("Duplicate scenario Name 'Alpha'.")));
        }
    }

    [Test]
    public static void Scenario_BlankName_IsNotReportedAsDuplicateOfBlankSibling()
    {
        var scenario = new AutomationScenario { Id = IdA, Name = string.Empty };
        var sibling = new AutomationScenario { Id = IdB, Name = string.Empty };
        Assert.That(
            scenario.FindDefinitionIssues(null, new[] { sibling }),
            Is.EqualTo(Issues("Scenario Name must not be empty.")));
    }

    [Test]
    public static void Scenario_Selections_ReportEmptyAndDuplicateGuids()
    {
        var scenario = ValidScenario();
        scenario.SelectedJourneyIds.Add(Guid.Empty);
        scenario.SelectedJourneyIds.Add(IdB);
        scenario.SelectedJourneyIds.Add(IdB);
        scenario.SelectedWorkflowIds.Add(IdC);
        scenario.SelectedWorkflowIds.Add(IdC);
        scenario.SelectedWorkflowIds.Add(Guid.Empty);

        Assert.That(
            scenario.FindDefinitionIssues(),
            Is.EqualTo(Issues(
                "SelectedJourneyIds must not contain empty Guids.",
                $"SelectedJourneyIds contains duplicate Guid {IdB}.",
                $"SelectedWorkflowIds contains duplicate Guid {IdC}.",
                "SelectedWorkflowIds must not contain empty Guids.")));
    }

    [Test]
    public static void Scenario_NullInitialState_IsReported_AndProjectRelativeIssuesAreIncluded()
    {
        using (Assert.EnterMultipleScope())
        {
            var scenario = ValidScenario();
            scenario.InitialState = null!;
            Assert.That(scenario.FindDefinitionIssues(), Is.EqualTo(Issues("InitialState must not be null.")));

            scenario.InitialState = new AutomationInitialState();
            var (project, _) = ProjectWithJourney(0);
            Assert.That(
                scenario.FindDefinitionIssues(project),
                Is.EqualTo(Issues($"Missing explicit initial state for journey 'J1' ({IdA}).")));
        }
    }

    [Test]
    public static void Scenario_Inputs_ReportNullInvalidAndDuplicates()
    {
        var scenario = ValidScenario();
        scenario.Inputs.Add(null!);
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = Guid.Empty, AtTicks = 1, Order = 0, InPort = 1 });
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = Guid.Empty, AtTicks = 2, Order = 0, InPort = 1 });
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = IdB, AtTicks = 3, Order = 0, InPort = 1 });
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = IdB, AtTicks = 4, Order = 0, InPort = 1 });
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = IdC, AtTicks = 5, Order = 7, InPort = 1 });
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = Guid.NewGuid(), AtTicks = 5, Order = 7, InPort = 1 });

        Assert.That(
            scenario.FindDefinitionIssues(),
            Is.EqualTo(Issues(
                "Synthetic inputs must not contain null entries.",
                "Synthetic input Id must not be empty.",
                "Synthetic input Id must not be empty.",
                $"Duplicate synthetic input Id {IdB}.",
                "Duplicate synthetic input (AtTicks=5, Order=7) pair.")));
    }

    [Test]
    public static void Scenario_SameTicksWithDifferentOrder_IsNotADuplicatePair()
    {
        var scenario = ValidScenario();
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = IdB, AtTicks = 5, Order = 0, InPort = 1 });
        scenario.Inputs.Add(new FeedbackSyntheticInput { Id = IdC, AtTicks = 5, Order = 1, InPort = 1 });
        Assert.That(scenario.FindDefinitionIssues(), Is.Empty);
    }

    [Test]
    public static void Scenario_Expectations_ReportNullAndDuplicateIds()
    {
        var scenario = ValidScenario();
        scenario.Expectations.Add(null!);
        scenario.Expectations.Add(new EffectExpectation { Id = Guid.Empty });
        scenario.Expectations.Add(new EffectExpectation { Id = IdB });
        scenario.Expectations.Add(new InvocationExpectation { Id = IdB });

        Assert.That(
            scenario.FindDefinitionIssues(),
            Is.EqualTo(Issues(
                "Expectations must not contain null entries.",
                "Expectation Id must not be empty.",
                $"Duplicate expectation Id {IdB}.")));
    }

    [Test]
    public static void Scenario_OrderedGroupSlots_MustResolveToOccurrenceExpectations()
    {
        using (Assert.EnterMultipleScope())
        {
            var effectId = Guid.NewGuid();
            var invocationId = Guid.NewGuid();
            var transitionId = Guid.NewGuid();
            var finalStateId = Guid.NewGuid();
            var unknownId = Guid.NewGuid();
            var scenario = ValidScenario();
            scenario.Expectations.Add(new EffectExpectation { Id = effectId });
            scenario.Expectations.Add(new InvocationExpectation { Id = invocationId });
            scenario.Expectations.Add(new StateExpectation { Id = transitionId, InPort = 1, Scope = AutomationStateScope.Transition });
            scenario.Expectations.Add(new StateExpectation { Id = finalStateId, InPort = 1, Scope = AutomationStateScope.Final });
            var group = new OrderedGroupExpectation { Id = IdB };
            group.SlotExpectationIds.Add(effectId);
            group.SlotExpectationIds.Add(invocationId);
            group.SlotExpectationIds.Add(transitionId);
            scenario.Expectations.Add(group);
            Assert.That(scenario.FindDefinitionIssues(), Is.Empty);

            group.SlotExpectationIds.Add(unknownId);
            group.SlotExpectationIds.Add(finalStateId);
            Assert.That(
                scenario.FindDefinitionIssues(),
                Is.EqualTo(Issues(
                    $"OrderedGroupExpectation {IdB} references unknown slot expectation {unknownId}.",
                    $"OrderedGroupExpectation {IdB} slot {finalStateId} must reference an effect, invocation, or transition expectation.")));
        }
    }
}
