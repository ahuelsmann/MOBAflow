// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Domain;

using Moba.Domain;

using System.Text.Json;

[TestFixture]
internal static class AutomationScenarioSerializationTests
{
    private static readonly string?[] ExpectedExpectationDiscriminators =
        ["effect", "invocation", "state", "absence", "orderedGroup"];
    [Test]
    public static void Project_MissingOrEmptyAutomationScenarios_DeserializesToEmptyCollection()
    {
        const string withoutPropertyJson = "{\"name\":\"LegacyProject\"}";
        const string emptyPropertyJson = "{\"name\":\"EmptyScenarios\",\"automationScenarios\":[]}";

        var withoutProperty = JsonSerializer.Deserialize<Project>(withoutPropertyJson, JsonOptions.Default);
        var emptyProperty = JsonSerializer.Deserialize<Project>(emptyPropertyJson, JsonOptions.Default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withoutProperty, Is.Not.Null);
            Assert.That(withoutProperty!.AutomationScenarios, Is.Not.Null.And.Empty);
            Assert.That(emptyProperty, Is.Not.Null);
            Assert.That(emptyProperty!.AutomationScenarios, Is.Not.Null.And.Empty);
        }
    }

    [Test]
    public static async Task Solution_RoundTripInTemporaryDirectory_PreservesVersion4DefinitionsWithoutRunState()
    {
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        var journey = new Journey { Name = "Line 1", Stations = [stop1, stop2] };
        var workflow = new Workflow { Name = "Arrival" };
        var action = new WorkflowAction { Name = "Cmd", Type = global::Moba.Domain.Enum.ActionType.Command };
        workflow.Actions.Add(action);
        var loco = new Locomotive { Name = "BR 101", DigitalAddress = 7 };

        var effectId = Guid.NewGuid();
        var invocationId = Guid.NewGuid();
        var stateId = Guid.NewGuid();
        var absenceId = Guid.NewGuid();
        var absenceTargetId = Guid.NewGuid();
        var orderedGroupId = Guid.NewGuid();
        var inputId = Guid.NewGuid();
        var scenarioId = Guid.NewGuid();
        var displayDeviceId = Guid.NewGuid();

        var scenario = new AutomationScenario
        {
            Id = scenarioId,
            Name = "Station Stop Verification",
            PlaybackSpeed = 1.75,
            SelectedJourneyIds = { journey.Id },
            SelectedWorkflowIds = { workflow.Id },
            InitialState = new AutomationInitialState
            {
                CounterSeeds = { new AutomationCounterSeed { InPort = 3, Count = 10 } },
                JourneyStates =
                {
                    new JourneyInitialState
                    {
                        JourneyId = journey.Id,
                        IsActive = true,
                        CurrentStopId = stop2.Id,
                        CurrentStopIndex = 1
                    }
                }
            },
            Inputs =
            {
                new FeedbackSyntheticInput
                {
                    Id = inputId,
                    AtTicks = TimeSpan.FromMilliseconds(500).Ticks,
                    Order = 0,
                    InPort = 3,
                    IsActive = true
                }
            },
            Expectations =
            {
                new EffectExpectation
                {
                    Id = effectId,
                    Label = "Command fires",
                    Kind = AutomationEffectKind.Command,
                    WorkflowId = workflow.Id,
                    ActionId = action.Id,
                    JourneyId = journey.Id,
                    LocomotiveId = loco.Id,
                    InPort = 3,
                    Address = 7,
                    DisplayDeviceId = displayDeviceId,
                    SignalAspect = SignalAspect.Ks1,
                    TimeWindow = new AutomationTimeWindow
                    {
                        FromTicks = 0,
                        ToTicks = TimeSpan.FromSeconds(5).Ticks
                    },
                    Count = OccurrenceConstraint.Range(1, 2)
                },
                new InvocationExpectation
                {
                    Id = invocationId,
                    Label = "Arrival invoked",
                    WorkflowId = workflow.Id,
                    JourneyId = journey.Id,
                    InPort = 3,
                    Count = OccurrenceConstraint.Exact(1)
                },
                new StateExpectation
                {
                    Id = stateId,
                    Label = "Final counter 12",
                    Scope = AutomationStateScope.Final,
                    TargetKind = AutomationStateTargetKind.Counter,
                    InPort = 3,
                    ExpectedCount = 12
                },
                new AbsenceExpectation
                {
                    Id = absenceId,
                    Label = "No audio",
                    Target = new EffectExpectation
                    {
                        Id = absenceTargetId,
                        Kind = AutomationEffectKind.Audio
                    },
                    TimeWindow = new AutomationTimeWindow { FromTicks = 0, ToTicks = TimeSpan.FromSeconds(10).Ticks }
                },
                new OrderedGroupExpectation
                {
                    Id = orderedGroupId,
                    Label = "Invoke then command",
                    SlotExpectationIds = { invocationId, effectId }
                }
            }
        };

        var project = new Project
        {
            Name = "Roundtrip Project",
            Locomotives = [loco],
            Workflows = [workflow],
            Journeys = [journey],
            AutomationScenarios = [scenario]
        };

        var solution = new Solution
        {
            Name = "Roundtrip Solution",
            Projects = [project]
        };

        var tempDir = Directory.CreateTempSubdirectory("mobaflow-scenario-serialization-");
        var filePath = Path.Combine(tempDir.FullName, "solution.json");

        try
        {
            var json = JsonSerializer.Serialize(solution, JsonOptions.Default);
            await File.WriteAllTextAsync(filePath, json).ConfigureAwait(false);

            var reloaded = new Solution();
            await reloaded.LoadAsync(filePath).ConfigureAwait(false);

            using var document = JsonDocument.Parse(json);
            var scenarioJson = document.RootElement
                .GetProperty("projects")[0]
                .GetProperty("automationScenarios")[0];

            var restoredProject = reloaded.Projects.Single();
            var restoredScenario = restoredProject.AutomationScenarios.Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(reloaded.SchemaVersion, Is.EqualTo(Solution.CurrentSchemaVersion));
                Assert.That(Solution.CurrentSchemaVersion, Is.EqualTo(4));

                Assert.That(scenarioJson.TryGetProperty("projectId", out _), Is.False, "Containing project owns scenarios without redundant projectId.");
                Assert.That(scenarioJson.TryGetProperty("runId", out _), Is.False);
                Assert.That(scenarioJson.TryGetProperty("trace", out _), Is.False);
                Assert.That(scenarioJson.TryGetProperty("status", out _), Is.False);
                Assert.That(scenarioJson.TryGetProperty("comparisonOutcomes", out _), Is.False);
                Assert.That(scenarioJson.TryGetProperty("firstMismatch", out _), Is.False);
                Assert.That(scenarioJson.TryGetProperty("history", out _), Is.False);

                Assert.That(restoredScenario.Id, Is.EqualTo(scenarioId));
                Assert.That(restoredScenario.Name, Is.EqualTo("Station Stop Verification"));
                Assert.That(restoredScenario.PlaybackSpeed, Is.EqualTo(1.75));
                Assert.That(restoredScenario.SelectedJourneyIds, Is.EqualTo(new[] { journey.Id }));
                Assert.That(restoredScenario.SelectedWorkflowIds, Is.EqualTo(new[] { workflow.Id }));
                Assert.That(restoredScenario.InitialState.CounterSeeds.Single().InPort, Is.EqualTo(3u));
                Assert.That(restoredScenario.InitialState.CounterSeeds.Single().Count, Is.EqualTo(10UL));
                Assert.That(restoredScenario.InitialState.JourneyStates.Single().CurrentStopId, Is.EqualTo(stop2.Id));
                Assert.That(restoredScenario.InitialState.JourneyStates.Single().CurrentStopIndex, Is.EqualTo(1));
                Assert.That(restoredScenario.Inputs.Single().Id, Is.EqualTo(inputId));
                Assert.That(restoredScenario.Inputs.Single().AtTicks, Is.EqualTo(TimeSpan.FromMilliseconds(500).Ticks));
                Assert.That(restoredScenario.Expectations, Has.Count.EqualTo(5));
                Assert.That(((EffectExpectation)restoredScenario.Expectations[0]).SignalAspect, Is.EqualTo(SignalAspect.Ks1));
                Assert.That(((EffectExpectation)restoredScenario.Expectations[0]).DisplayDeviceId, Is.EqualTo(displayDeviceId));
                Assert.That(((InvocationExpectation)restoredScenario.Expectations[1]).Id, Is.EqualTo(invocationId));
                Assert.That(((StateExpectation)restoredScenario.Expectations[2]).ExpectedCount, Is.EqualTo(12UL));
                Assert.That(((AbsenceExpectation)restoredScenario.Expectations[3]).Target!.Id, Is.EqualTo(absenceTargetId));
                Assert.That(((OrderedGroupExpectation)restoredScenario.Expectations[4]).SlotExpectationIds, Is.EqualTo(new[] { invocationId, effectId }));
                Assert.That(restoredScenario.FindDefinitionIssues(restoredProject), Is.Empty);
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public static void SolutionSchema_RetainsVersion4_AndDeclaresExplicitScenarioDefinitionVariantsWithoutRunFields()
    {
        var schemaPath = Path.Combine(FindRepositoryRoot(), "MOBAflow", "Build", "Schemas", "solution.schema.json");
        using var document = JsonDocument.Parse(File.ReadAllText(schemaPath));
        var root = document.RootElement;

        var schemaVersionConst = root.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32();
        var projectSchema = root.GetProperty("properties").GetProperty("projects").GetProperty("items");
        var projectRequired = projectSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        var projectProperties = projectSchema.GetProperty("properties");
        var definitions = root.GetProperty("definitions");

        var scenarioProps = definitions.GetProperty("automationScenario").GetProperty("properties");
        var feedbackDiscriminator = definitions.GetProperty("feedbackSyntheticInput")
            .GetProperty("properties").GetProperty("$type").GetProperty("const").GetString();

        var expectationDiscriminators = new[]
        {
            definitions.GetProperty("effectExpectation").GetProperty("properties").GetProperty("$type").GetProperty("const").GetString(),
            definitions.GetProperty("invocationExpectation").GetProperty("properties").GetProperty("$type").GetProperty("const").GetString(),
            definitions.GetProperty("stateExpectation").GetProperty("properties").GetProperty("$type").GetProperty("const").GetString(),
            definitions.GetProperty("absenceExpectation").GetProperty("properties").GetProperty("$type").GetProperty("const").GetString(),
            definitions.GetProperty("orderedGroupExpectation").GetProperty("properties").GetProperty("$type").GetProperty("const").GetString(),
        };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(schemaVersionConst, Is.EqualTo(4));
            Assert.That(projectProperties.TryGetProperty("automationScenarios", out _), Is.True);
            Assert.That(projectRequired, Does.Not.Contain("automationScenarios"));
            Assert.That(definitions.GetProperty("automationScenario").GetProperty("additionalProperties").GetBoolean(), Is.False);
            Assert.That(scenarioProps.TryGetProperty("projectId", out _), Is.False);
            Assert.That(scenarioProps.TryGetProperty("runId", out _), Is.False);
            Assert.That(scenarioProps.TryGetProperty("trace", out _), Is.False);
            Assert.That(scenarioProps.TryGetProperty("status", out _), Is.False);
            Assert.That(feedbackDiscriminator, Is.EqualTo("feedback"));
            Assert.That(expectationDiscriminators, Is.EqualTo(ExpectedExpectationDiscriminators));
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Moba.slnx was not found above the test directory.");
    }
}
