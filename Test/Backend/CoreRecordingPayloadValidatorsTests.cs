// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Service.Recording;
using Moba.Common.Recording;
using System.Text.Json;

[TestFixture]
[Category("Unit")]
internal static class CoreRecordingPayloadValidatorsTests
{
    [Test]
    public static void Create_RegistersExpectedSchemasAndReplayApplicabilities()
    {
        var validators = CoreRecordingPayloadValidators.Create()
            .ToDictionary(v => v.TypeKey, StringComparer.Ordinal);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validators["z21.connection.established"].ReplayApplicability, Is.EqualTo(RecordingReplayApplicability.ReplayApplicable));
            Assert.That(validators["command.locomotive-info.request"].ReplayApplicability, Is.EqualTo(RecordingReplayApplicability.DisplayOnly));
            Assert.That(validators["command.turnout.result"].ReplayApplicability, Is.EqualTo(RecordingReplayApplicability.DisplayOnly));
            Assert.That(validators["command.turnout.failure"].ReplayApplicability, Is.EqualTo(RecordingReplayApplicability.DisplayOnly));
            Assert.That(validators, Has.Count.EqualTo(50));
        }
    }

    [Test]
    public static void SchemaValidator_RejectsNonObjectDuplicateUnknownAndMissingProperties()
    {
        var validators = CoreRecordingPayloadValidators.Create()
            .ToDictionary(v => v.TypeKey, StringComparer.Ordinal);
        var validator = validators["z21.connection.established"];

        using var arrayDoc = JsonDocument.Parse("[]");
        using var dupDoc = JsonDocument.Parse("""{"connected":true,"connected":false}""");
        using var unknownDoc = JsonDocument.Parse("""{"connected":true,"extra":1}""");
        using var missingDoc = JsonDocument.Parse("{}");
        using var validDoc = JsonDocument.Parse("""{"connected":true}""");

        using (Assert.EnterMultipleScope())
        {
            AssertFailure(validator.Validate(arrayDoc.RootElement), "must be an object");
            AssertFailure(validator.Validate(dupDoc.RootElement), "duplicated");
            AssertFailure(validator.Validate(unknownDoc.RootElement), "unknown or invalid");
            AssertFailure(validator.Validate(missingDoc.RootElement), "is required");
            Assert.That(validator.Validate(validDoc.RootElement).IsValid, Is.True);
        }
    }

    [Test]
    public static void AllCoreSchemas_AcceptValidPayloadsAndRejectBoundaryViolations()
    {
        var validators = CoreRecordingPayloadValidators.Create()
            .ToDictionary(v => v.TypeKey, StringComparer.Ordinal);
        var validGuid = Guid.NewGuid().ToString();
        var maxTypeKey = new string('a', RecordingFormat.MaxTypeKeyLength);
        var overTypeKey = new string('a', RecordingFormat.MaxTypeKeyLength + 1);

        AssertValid(validators["z21.connection.lost"], """{"connected":false}""");
        AssertValid(validators["z21.track-power.changed"], """{"isOn":true}""");
        AssertInvalid(validators["z21.track-power.changed"], """{"isOn":"true"}""");
        AssertValid(validators["z21.xbus-status.changed"], """{"emergencyStop":false,"trackOff":false,"shortCircuit":false,"programming":false}""");
        AssertValid(validators["z21.system-state.changed"], """{"mainCurrent":-1,"progCurrent":0,"filteredMainCurrent":1,"temperature":25,"supplyVoltage":18000,"vccVoltage":5000,"centralState":0,"centralStateEx":0}""");
        AssertInvalid(validators["z21.system-state.changed"], """{"mainCurrent":1.5,"progCurrent":0,"filteredMainCurrent":1,"temperature":25,"supplyVoltage":18000,"vccVoltage":5000,"centralState":0,"centralStateEx":0}""");
        AssertValid(validators["z21.feedback.activated"], """{"inPort":1}""");
        AssertInvalid(validators["z21.feedback.activated"], """{"inPort":0}""");

        AssertValid(validators["z21.signal-aspect.changed"], $$"""{"signalId":1,"aspect":"{{maxTypeKey}}","previousAspect":null}""");
        AssertValid(validators["z21.signal-aspect.changed"], """{"signalId":1,"aspect":"Ks1","previousAspect":"Hp0"}""");
        AssertInvalid(validators["z21.signal-aspect.changed"], """{"signalId":1,"aspect":"","previousAspect":null}""");
        AssertInvalid(validators["z21.signal-aspect.changed"], $$"""{"signalId":1,"aspect":"{{overTypeKey}}","previousAspect":null}""");
        AssertInvalid(validators["z21.signal-aspect.changed"], """{"signalId":1,"aspect":"Ks1","previousAspect":""}""");

        AssertValid(validators["z21.switch-position.changed"], """{"switchId":1,"isLeft":true,"previousPosition":null}""");
        AssertValid(validators["z21.switch-position.changed"], """{"switchId":1,"isLeft":false,"previousPosition":true}""");
        AssertInvalid(validators["z21.switch-position.changed"], """{"switchId":1,"isLeft":true,"previousPosition":1}""");

        AssertValid(validators["runtime.state.changed"], """{"isConnected":true,"isTrackPowerOn":false,"isZ21Connecting":false,"isManualDisconnectRequested":false,"isEmergencyStopActive":false,"isShortCircuitActive":false,"isProgrammingModeActive":false,"isOperatorAckRequired":false}""");

        AssertValid(validators["journey.transition"], $$"""{"projectId":"{{validGuid}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"FeedbackAccepted","inPort":null,"stationId":null,"stationIndex":-1,"isActive":true}""");
        AssertValid(validators["journey.transition"], $$"""{"projectId":"{{validGuid}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"StopChanged","inPort":1,"stationId":"{{validGuid}}","stationIndex":0,"isActive":false}""");
        AssertInvalid(validators["journey.transition"], $$"""{"projectId":"{{Guid.Empty}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"FeedbackAccepted","inPort":null,"stationId":null,"stationIndex":-1,"isActive":true}""");
        AssertInvalid(validators["journey.transition"], $$"""{"projectId":"{{validGuid}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"Invalid","inPort":null,"stationId":null,"stationIndex":-1,"isActive":true}""");
        AssertInvalid(validators["journey.transition"], $$"""{"projectId":"{{validGuid}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"FeedbackAccepted","inPort":0,"stationId":null,"stationIndex":-1,"isActive":true}""");
        AssertInvalid(validators["journey.transition"], $$"""{"projectId":"{{validGuid}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"FeedbackAccepted","inPort":null,"stationId":"{{Guid.Empty}}","stationIndex":-1,"isActive":true}""");
        AssertInvalid(validators["journey.transition"], $$"""{"projectId":"{{validGuid}}","journeyId":"{{validGuid}}","journeyRunId":"{{validGuid}}","kind":"FeedbackAccepted","inPort":null,"stationId":null,"stationIndex":-2,"isActive":true}""");

        AssertValid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowStarted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":1,"attempt":0,"mode":"Live","elapsedTicks":null,"result":null}""");
        AssertValid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowCompleted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":"{{validGuid}}","workflowId":"{{validGuid}}","stepId":"{{validGuid}}","sourceSequence":2,"attempt":1,"mode":"DryRun","elapsedTicks":0,"result":"True"}""");
        AssertValid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowCompleted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":2,"attempt":1,"mode":"DryRun","elapsedTicks":5,"result":"Succeeded"}""");
        AssertInvalid(validators["workflow.lifecycle"], $$"""{"kind":"999","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":1,"attempt":0,"mode":"Live","elapsedTicks":null,"result":null}""");
        AssertInvalid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowStarted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":0,"attempt":0,"mode":"Live","elapsedTicks":null,"result":null}""");
        AssertInvalid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowStarted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":1,"attempt":-1,"mode":"Live","elapsedTicks":null,"result":null}""");
        AssertInvalid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowStarted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":1,"attempt":0,"mode":"999","elapsedTicks":null,"result":null}""");
        AssertInvalid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowStarted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":1,"attempt":0,"mode":"Live","elapsedTicks":-1,"result":null}""");
        AssertInvalid(validators["workflow.lifecycle"], $$"""{"kind":"WorkflowStarted","sourceCorrelationId":"{{validGuid}}","executionId":"{{validGuid}}","parentExecutionId":null,"workflowId":"{{validGuid}}","stepId":null,"sourceSequence":1,"attempt":0,"mode":"Live","elapsedTicks":null,"result":"999"}""");

        AssertValid(validators["command.track-power.request"], """{"isOn":true}""");
        AssertValid(validators["command.fail-safe-acknowledge.request"], "{}");
        AssertValid(validators["command.simulate-feedback.request"], """{"inPort":1}""");
        AssertValid(validators["command.journey-reset.request"], $$"""{"journeyId":"{{validGuid}}"}""");
        AssertValid(validators["command.inport-counters-reset.request"], "{}");
        AssertValid(validators["command.inport-counter-set.request"], """{"inPort":1,"value":0}""");
        AssertInvalid(validators["command.inport-counter-set.request"], """{"inPort":1,"value":-1}""");
        AssertValid(validators["command.inport-counter-reset.request"], """{"inPort":1}""");
        AssertValid(validators["command.signal-aspect.request"], $$"""{"signalId":"{{validGuid}}","aspect":"Hp1"}""");
        AssertValid(validators["command.locomotive-drive.request"], """{"address":3,"speed":0,"forward":true}""");
        AssertValid(validators["command.locomotive-function.request"], """{"address":3,"functionIndex":0,"isOn":true}""");
        AssertValid(validators["command.locomotive-functions-off.request"], """{"address":3}""");
        AssertValid(validators["command.locomotive-info.request"], """{"address":3}""");
        AssertValid(validators["command.turnout.request"], """{"decoderAddress":1,"output":0,"activate":true,"queue":false}""");

        AssertValid(validators["command.turnout.result"], """{"outcome":"succeeded"}""");
        AssertInvalid(validators["command.turnout.result"], """{"outcome":"failed"}""");
        AssertValid(validators["command.turnout.failure"], """{"outcome":"cancelled"}""");
        AssertValid(validators["command.turnout.failure"], """{"outcome":"failed"}""");
        AssertInvalid(validators["command.turnout.failure"], """{"outcome":"succeeded"}""");
    }

    private static void AssertValid(IRecordingPayloadValidator validator, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = validator.Validate(doc.RootElement);
        Assert.That(result.IsValid, Is.True, $"{validator.TypeKey} rejected {json}: {result.ErrorMessage}");
    }

    private static void AssertInvalid(IRecordingPayloadValidator validator, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = validator.Validate(doc.RootElement);
        Assert.That(result.IsValid, Is.False, $"{validator.TypeKey} unexpectedly accepted {json}");
    }

    private static void AssertFailure(RecordingPayloadValidationResult result, string expectedSubstring)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain(expectedSubstring));
        }
    }
}
