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
    public static async Task Solution_RoundTripInTemporaryDirectory_PreservesVersion4DefinitionsWithoutRunState_AndValidatesAgainstSchema()
    {
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        var journey = new Journey { Name = "Line 1", Stations = [stop1, stop2] };
        var workflow = new Workflow { Name = "Arrival" };
        var action = new WorkflowAction { Name = "Cmd", Type = global::Moba.Domain.Enum.ActionType.Command };
        workflow.Actions.Add(action);
        var loco = new Locomotive { Name = "BR 101", DigitalAddress = 7 };

        var commandEffectId = Guid.NewGuid();
        var signalEffectId = Guid.NewGuid();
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
                CounterSeeds =
                {
                    new AutomationCounterSeed { InPort = 3, Count = 10 },
                    new AutomationCounterSeed { InPort = 4, Count = ulong.MaxValue }
                },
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
                // Effect WITHOUT signalAspect (nullable/omitted enum).
                new EffectExpectation
                {
                    Id = commandEffectId,
                    Label = "Command fires",
                    Kind = AutomationEffectKind.Command,
                    WorkflowId = workflow.Id,
                    ActionId = action.Id,
                    JourneyId = journey.Id,
                    LocomotiveId = loco.Id,
                    InPort = 3,
                    Address = 7,
                    DisplayDeviceId = displayDeviceId,
                    TargetStationId = stop2.Id,
                    SignalAspect = null,
                    TimeWindow = new AutomationTimeWindow
                    {
                        FromTicks = 0,
                        ToTicks = TimeSpan.FromSeconds(5).Ticks
                    },
                    Count = OccurrenceConstraint.Range(1, 2)
                },
                // Effect WITH signalAspect.
                new EffectExpectation
                {
                    Id = signalEffectId,
                    Label = "Signal aspect set",
                    Kind = AutomationEffectKind.SignalAspect,
                    SignalAspect = SignalAspect.Ks1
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
                    SlotExpectationIds = { invocationId, commandEffectId }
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

            var schemaPath = Path.Combine(FindRepositoryRoot(), "MOBAflow", "Build", "Schemas", "solution.schema.json");
            using var schemaDoc = JsonDocument.Parse(await File.ReadAllTextAsync(schemaPath).ConfigureAwait(false));
            using var document = JsonDocument.Parse(json);

            var schemaErrors = ValidateAgainstSchema(document.RootElement, schemaDoc.RootElement, schemaDoc.RootElement);
            var scenarioJson = document.RootElement
                .GetProperty("projects")[0]
                .GetProperty("automationScenarios")[0];

            var restoredProject = reloaded.Projects.Single();
            var restoredScenario = restoredProject.AutomationScenarios.Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(schemaErrors, Is.Empty, "Serialized solution must validate cleanly against solution.schema.json.");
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
                Assert.That(restoredScenario.InitialState.CounterSeeds, Has.Count.EqualTo(2));
                Assert.That(restoredScenario.InitialState.CounterSeeds[0].InPort, Is.EqualTo(3u));
                Assert.That(restoredScenario.InitialState.CounterSeeds[0].Count, Is.EqualTo(10UL));
                Assert.That(restoredScenario.InitialState.CounterSeeds[1].InPort, Is.EqualTo(4u));
                Assert.That(restoredScenario.InitialState.CounterSeeds[1].Count, Is.EqualTo(ulong.MaxValue));
                Assert.That(restoredScenario.InitialState.JourneyStates.Single().CurrentStopId, Is.EqualTo(stop2.Id));
                Assert.That(restoredScenario.InitialState.JourneyStates.Single().CurrentStopIndex, Is.EqualTo(1));
                Assert.That(restoredScenario.Inputs.Single().Id, Is.EqualTo(inputId));
                Assert.That(restoredScenario.Inputs.Single().AtTicks, Is.EqualTo(TimeSpan.FromMilliseconds(500).Ticks));
                Assert.That(restoredScenario.Expectations, Has.Count.EqualTo(6));
                Assert.That(((EffectExpectation)restoredScenario.Expectations[0]).SignalAspect, Is.Null);
                Assert.That(((EffectExpectation)restoredScenario.Expectations[0]).DisplayDeviceId, Is.EqualTo(displayDeviceId));
                Assert.That(((EffectExpectation)restoredScenario.Expectations[1]).SignalAspect, Is.EqualTo(SignalAspect.Ks1));
                Assert.That(((InvocationExpectation)restoredScenario.Expectations[2]).Id, Is.EqualTo(invocationId));
                Assert.That(((StateExpectation)restoredScenario.Expectations[3]).ExpectedCount, Is.EqualTo(12UL));
                Assert.That(((AbsenceExpectation)restoredScenario.Expectations[4]).Target!.Id, Is.EqualTo(absenceTargetId));
                Assert.That(((OrderedGroupExpectation)restoredScenario.Expectations[5]).SlotExpectationIds, Is.EqualTo(new[] { invocationId, commandEffectId }));
                Assert.That(restoredScenario.FindDefinitionIssues(restoredProject), Is.Empty);
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Test]
    public static void SolutionSchema_RetainsVersion4_DeclaresVariants_AndRejectsRunFieldsAndUnknownDiscriminators()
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

        var scenarioWithRunFieldJson = $$"""
            {
              "id": "{{Guid.NewGuid()}}",
              "name": "Invalid With Run Field",
              "initialState": { "counterSeeds": [], "journeyStates": [] },
              "runId": "{{Guid.NewGuid()}}"
            }
            """;
        var scenarioWithBadInputJson = $$"""
            {
              "id": "{{Guid.NewGuid()}}",
              "name": "Invalid Input Discriminator",
              "initialState": { "counterSeeds": [], "journeyStates": [] },
              "inputs": [ { "$type": "unknown", "id": "{{Guid.NewGuid()}}", "atTicks": 0, "order": 0 } ]
            }
            """;

        using var badRunDoc = JsonDocument.Parse(scenarioWithRunFieldJson);
        using var badInputDoc = JsonDocument.Parse(scenarioWithBadInputJson);
        var scenarioDef = definitions.GetProperty("automationScenario");

        var badRunErrors = ValidateAgainstSchema(badRunDoc.RootElement, scenarioDef, root);
        var badInputErrors = ValidateAgainstSchema(badInputDoc.RootElement, scenarioDef, root);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(schemaVersionConst, Is.EqualTo(4));
            Assert.That(projectProperties.TryGetProperty("automationScenarios", out _), Is.True);
            Assert.That(projectRequired, Does.Not.Contain("automationScenarios"));
            Assert.That(scenarioDef.GetProperty("additionalProperties").GetBoolean(), Is.False);
            Assert.That(scenarioProps.TryGetProperty("projectId", out _), Is.False);
            Assert.That(scenarioProps.TryGetProperty("runId", out _), Is.False);
            Assert.That(scenarioProps.TryGetProperty("trace", out _), Is.False);
            Assert.That(scenarioProps.TryGetProperty("status", out _), Is.False);
            Assert.That(feedbackDiscriminator, Is.EqualTo("feedback"));
            Assert.That(expectationDiscriminators, Is.EqualTo(ExpectedExpectationDiscriminators));
            Assert.That(badRunErrors, Is.Not.Empty, "Schema must reject run-state properties on scenarios.");
            Assert.That(badInputErrors, Is.Not.Empty, "Schema must reject unknown $type discriminators.");
        }
    }

    private static List<string> ValidateAgainstSchema(JsonElement instance, JsonElement schema, JsonElement root, string path = "$")
    {
        var errors = new List<string>();
        ValidateNode(instance, schema, root, path, errors);
        return errors;
    }

    private static void ValidateNode(JsonElement instance, JsonElement schema, JsonElement root, string path, List<string> errors)
    {
        if (schema.TryGetProperty("$ref", out var refProp))
        {
            var resolved = ResolveRef(refProp.GetString()!, root);
            ValidateNode(instance, resolved, root, path, errors);
            return;
        }

        if (schema.TryGetProperty("oneOf", out var oneOfProp))
        {
            var matchCount = 0;
            foreach (var branch in oneOfProp.EnumerateArray())
            {
                var branchErrors = new List<string>();
                ValidateNode(instance, branch, root, path, branchErrors);
                if (branchErrors.Count == 0)
                {
                    matchCount++;
                }
            }

            if (matchCount != 1)
            {
                errors.Add($"{path}: expected exactly 1 oneOf match, found {matchCount}.");
            }

            return;
        }

        if (schema.TryGetProperty("const", out var constProp)
            && !JsonEquals(instance, constProp))
        {
            errors.Add($"{path}: expected const {constProp.GetRawText()}, got {instance.GetRawText()}.");
        }

        if (schema.TryGetProperty("enum", out var enumProp)
            && !enumProp.EnumerateArray().Any(allowed => JsonEquals(instance, allowed)))
        {
            errors.Add($"{path}: value {instance.GetRawText()} is not in enum.");
        }

        if (schema.TryGetProperty("type", out var typeProp)
            && !MatchesType(instance, typeProp))
        {
            errors.Add($"{path}: JSON kind {instance.ValueKind} does not match schema type {typeProp.GetRawText()}.");
            return;
        }

        if (instance.ValueKind == JsonValueKind.String)
        {
            var str = instance.GetString() ?? string.Empty;
            if (schema.TryGetProperty("minLength", out var minLen) && str.Length < minLen.GetInt32())
            {
                errors.Add($"{path}: string length {str.Length} < minLength {minLen.GetInt32()}.");
            }

            if (schema.TryGetProperty("maxLength", out var maxLen) && str.Length > maxLen.GetInt32())
            {
                errors.Add($"{path}: string length {str.Length} > maxLength {maxLen.GetInt32()}.");
            }

            if (schema.TryGetProperty("format", out var formatProp)
                && string.Equals(formatProp.GetString(), "uuid", StringComparison.Ordinal)
                && !Guid.TryParse(str, out _))
            {
                errors.Add($"{path}: invalid uuid '{str}'.");
            }
        }

        if (instance.ValueKind == JsonValueKind.Number)
        {
            var number = instance.GetDouble();
            if (schema.TryGetProperty("minimum", out var minProp) && number < minProp.GetDouble())
            {
                errors.Add($"{path}: {number} < minimum {minProp.GetDouble()}.");
            }

            if (schema.TryGetProperty("exclusiveMinimum", out var exMinProp) && number <= exMinProp.GetDouble())
            {
                errors.Add($"{path}: {number} <= exclusiveMinimum {exMinProp.GetDouble()}.");
            }
        }

        if (instance.ValueKind == JsonValueKind.Array)
        {
            var count = instance.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItemsProp) && count < minItemsProp.GetInt32())
            {
                errors.Add($"{path}: array count {count} < minItems {minItemsProp.GetInt32()}.");
            }

            if (schema.TryGetProperty("items", out var itemsSchema))
            {
                var idx = 0;
                foreach (var item in instance.EnumerateArray())
                {
                    ValidateNode(item, itemsSchema, root, $"{path}[{idx++}]", errors);
                }
            }
        }

        if (instance.ValueKind == JsonValueKind.Object)
        {
            if (schema.TryGetProperty("required", out var reqProp))
            {
                foreach (var req in reqProp.EnumerateArray())
                {
                    var reqName = req.GetString()!;
                    if (!instance.TryGetProperty(reqName, out _))
                    {
                        errors.Add($"{path}: missing required property '{reqName}'.");
                    }
                }
            }

            var hasProps = schema.TryGetProperty("properties", out var propsSchema);
            var disallowAdditional = schema.TryGetProperty("additionalProperties", out var addProp)
                && addProp.ValueKind == JsonValueKind.False;

            foreach (var property in instance.EnumerateObject())
            {
                if (hasProps && propsSchema.TryGetProperty(property.Name, out var propSchema))
                {
                    ValidateNode(property.Value, propSchema, root, $"{path}.{property.Name}", errors);
                }
                else if (disallowAdditional)
                {
                    errors.Add($"{path}: additional property '{property.Name}' is not allowed.");
                }
            }
        }
    }

    private static JsonElement ResolveRef(string refValue, JsonElement root)
    {
        if (!refValue.StartsWith("#/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unsupported schema $ref '{refValue}'.");
        }

        var current = root;
        foreach (var segment in refValue[2..].Split('/'))
        {
            if (!current.TryGetProperty(segment, out var next))
            {
                throw new InvalidOperationException($"Broken schema $ref '{refValue}' at segment '{segment}'.");
            }

            current = next;
        }

        return current;
    }

    private static bool MatchesType(JsonElement instance, JsonElement typeSchema)
    {
        if (typeSchema.ValueKind == JsonValueKind.String)
        {
            return MatchesSingleType(instance, typeSchema.GetString()!);
        }

        if (typeSchema.ValueKind == JsonValueKind.Array)
        {
            return typeSchema.EnumerateArray().Any(t => MatchesSingleType(instance, t.GetString()!));
        }

        return true;
    }

    private static bool MatchesSingleType(JsonElement instance, string schemaType) => schemaType switch
    {
        "object" => instance.ValueKind == JsonValueKind.Object,
        "array" => instance.ValueKind == JsonValueKind.Array,
        "string" => instance.ValueKind == JsonValueKind.String,
        "boolean" => instance.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "null" => instance.ValueKind == JsonValueKind.Null,
        "integer" => instance.ValueKind == JsonValueKind.Number && (instance.TryGetInt64(out _) || instance.TryGetUInt64(out _)),
        "number" => instance.ValueKind == JsonValueKind.Number,
        _ => true
    };

    private static bool JsonEquals(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        return a.ValueKind switch
        {
            JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => a.TryGetDecimal(out var da) && b.TryGetDecimal(out var db)
                ? da == db
                : string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
            _ => string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal)
        };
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
