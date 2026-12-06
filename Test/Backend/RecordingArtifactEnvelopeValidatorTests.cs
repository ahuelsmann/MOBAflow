// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Service.Recording;
using Moba.Common.Recording;
using System.Text.Json;

[TestFixture]
[Category("Unit")]
internal static class RecordingArtifactEnvelopeValidatorTests
{
    [Test]
    public static void ValidateMetadataEnvelope_RejectsInvalidIdsNamesAndTimestamps()
    {
        var baseTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var emptyId = new RecordingSessionMetadata(Guid.Empty, "Valid", baseTime, baseTime);
        var untrimmedName = new RecordingSessionMetadata(Guid.NewGuid(), " Valid ", baseTime, baseTime);
        var blankName = new RecordingSessionMetadata(Guid.NewGuid(), "   ", baseTime, baseTime);
        var longName = new RecordingSessionMetadata(Guid.NewGuid(), new string('a', RecordingFormat.MaxSessionNameLength + 1), baseTime, baseTime);
        var nonUtcStart = new RecordingSessionMetadata(Guid.NewGuid(), "Valid", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(1)), baseTime);
        var missingCompleted = new RecordingSessionMetadata(Guid.NewGuid(), "Valid", baseTime, null);
        var nonUtcCompleted = new RecordingSessionMetadata(Guid.NewGuid(), "Valid", baseTime, new DateTimeOffset(2026, 1, 2, 4, 4, 5, TimeSpan.FromHours(1)));
        var completedBeforeStart = new RecordingSessionMetadata(Guid.NewGuid(), "Valid", baseTime, baseTime.AddSeconds(-1));
        var maxName = new RecordingSessionMetadata(Guid.NewGuid(), new string('a', RecordingFormat.MaxSessionNameLength), baseTime, baseTime);

        using (Assert.EnterMultipleScope())
        {
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(emptyId), "invalid-id", "$.metadata.sessionId", "Session ID");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(untrimmedName), "invalid-session-name", "$.metadata.name", "Session name");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(blankName), "invalid-session-name", "$.metadata.name", "Session name");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(longName), "invalid-session-name", "$.metadata.name", "Session name");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(nonUtcStart), "invalid-session-time", "$.metadata", "UTC");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(missingCompleted), "invalid-session-time", "$.metadata", "UTC");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(nonUtcCompleted), "invalid-session-time", "$.metadata", "UTC");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(completedBeforeStart), "invalid-session-time", "$.metadata", "UTC");
            Assert.That(RecordingArtifactEnvelopeValidator.ValidateMetadataEnvelope(maxName), Is.Null);
        }
    }

    [Test]
    public static void ValidateApplicationProjectAndOptions_EnforceAllBoundaries()
    {
        var longVersion = new string('1', RecordingFormat.MaxApplicationVersionLength + 1);
        var maxVersion = new string('1', RecordingFormat.MaxApplicationVersionLength);
        var longProjectName = new string('p', RecordingFormat.MaxProjectNameLength + 1);
        var maxProjectName = new string('p', RecordingFormat.MaxProjectNameLength);

        using (Assert.EnterMultipleScope())
        {
            AssertError(RecordingArtifactEnvelopeValidator.ValidateApplicationEnvelope("  "), "invalid-application-version", "$.application.version", "Application version");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateApplicationEnvelope(longVersion), "invalid-application-version", "$.application.version", "Application version");
            Assert.That(RecordingArtifactEnvelopeValidator.ValidateApplicationEnvelope(maxVersion), Is.Null);

            Assert.That(RecordingArtifactEnvelopeValidator.ValidateProjectEnvelope(null), Is.Null);
            AssertError(RecordingArtifactEnvelopeValidator.ValidateProjectEnvelope(new RecordingProjectIdentity(Guid.Empty, "P")), "invalid-project", "$.project", "Project identity");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateProjectEnvelope(new RecordingProjectIdentity(Guid.NewGuid(), " ")), "invalid-project", "$.project", "Project identity");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateProjectEnvelope(new RecordingProjectIdentity(Guid.NewGuid(), longProjectName)), "invalid-project", "$.project", "Project identity");
            Assert.That(RecordingArtifactEnvelopeValidator.ValidateProjectEnvelope(new RecordingProjectIdentity(Guid.NewGuid(), maxProjectName)), Is.Null);

            AssertError(RecordingArtifactEnvelopeValidator.ValidateOptionsEnvelope(new RecordingArtifactOptions(EntryLimit: 0)), "invalid-entry-limit", "$.options.entryLimit", "Entry limit");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateOptionsEnvelope(new RecordingArtifactOptions(EntryLimit: RecordingFormat.DefaultMaxEntries + 1)), "invalid-entry-limit", "$.options.entryLimit", "Entry limit");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateOptionsEnvelope(new RecordingArtifactOptions(EstimatedPayloadByteLimit: 0)), "invalid-byte-limit", "$.options.estimatedPayloadByteLimit", "byte limit");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateOptionsEnvelope(new RecordingArtifactOptions(EstimatedPayloadByteLimit: RecordingFormat.DefaultMaxArtifactBytes + 1)), "invalid-byte-limit", "$.options.estimatedPayloadByteLimit", "byte limit");
            Assert.That(RecordingArtifactEnvelopeValidator.ValidateOptionsEnvelope(new RecordingArtifactOptions(RecordingFormat.DefaultMaxEntries, RecordingFormat.DefaultMaxArtifactBytes)), Is.Null);
        }
    }

    [Test]
    public static void ValidateArtifactEnvelope_EnforcesEntryCountTimestampsElapsedKeysReferencesAndPayloads()
    {
        var baseTime = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var metadata = new RecordingSessionMetadata(Guid.NewGuid(), "Session", baseTime, baseTime);
        using var validPayloadDoc = JsonDocument.Parse("""{"ok":true}""");
        using var arrayPayloadDoc = JsonDocument.Parse("""[1,2,3]""");
        using var hugePayloadDoc = JsonDocument.Parse($$"""{"text":"{{new string('x', RecordingFormat.MaxPayloadBytes)}}"}""");

        RecordingEntry MakeEntry(
            long seq = 1,
            DateTimeOffset? ts = null,
            TimeSpan? elapsed = null,
            string category = "runtime",
            string source = "test",
            string typeKey = "runtime.state.changed",
            string severity = "information",
            Guid? correlationId = null,
            RecordingEntityReference[]? refs = null,
            JsonElement? payload = null,
            string displayText = "ok") =>
            new(
                seq,
                ts ?? baseTime,
                elapsed ?? TimeSpan.Zero,
                category,
                source,
                typeKey,
                severity,
                correlationId ?? Guid.NewGuid(),
                refs ?? [],
                payload ?? validPayloadDoc.RootElement,
                displayText,
                RecordingReplayApplicability.DisplayOnly);

        var validArtifact = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(EntryLimit: 2), (RecordingEntry[])[MakeEntry(1), MakeEntry(2, elapsed: TimeSpan.FromMilliseconds(1))]);
        var tooManyEntries = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(EntryLimit: 1), (RecordingEntry[])[MakeEntry(1), MakeEntry(2)]);
        var nonIncreasingSeq = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1), MakeEntry(1)]);
        var nonUtcEntryTs = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, ts: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)))]);
        var negativeElapsed = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, elapsed: TimeSpan.FromTicks(-1))]);
        var decreasingElapsed = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, elapsed: TimeSpan.FromTicks(10)), MakeEntry(2, elapsed: TimeSpan.FromTicks(5))]);
        var invalidCategory = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, category: " ")]);
        var invalidSource = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, source: " ")]);
        var invalidTypeKey = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, typeKey: " ")]);
        var invalidSeverity = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, severity: " ")]);
        var emptyCorrelation = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, correlationId: Guid.Empty)]);
        var tooManyRefs = new RecordingArtifact(
            metadata,
            "1.0",
            null,
            new RecordingArtifactOptions(),
            (RecordingEntry[])[MakeEntry(1, refs: Enumerable.Range(0, RecordingFormat.MaxEntityReferencesPerEntry + 1).Select(_ => new RecordingEntityReference("loco", Guid.NewGuid())).ToArray())]);
        var emptyRefId = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, refs: [new RecordingEntityReference("loco", Guid.Empty)])]);
        var invalidRefKind = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, refs: [new RecordingEntityReference(" ", Guid.NewGuid())])]);
        var nonObjectPayload = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, payload: arrayPayloadDoc.RootElement)]);
        var oversizePayload = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, payload: hugePayloadDoc.RootElement)]);
        var longDisplayText = new RecordingArtifact(metadata, "1.0", null, new RecordingArtifactOptions(), (RecordingEntry[])[MakeEntry(1, displayText: new string('d', RecordingFormat.MaxDisplayTextLength + 1))]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(validArtifact), Is.Null);
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(tooManyEntries), "entry-limit", "$.entries", "entry limit");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(nonIncreasingSeq), "invalid-sequence", "$.entries[1].sequence", "strictly increasing");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(nonUtcEntryTs), "invalid-timestamp", "$.entries[0].timestampUtc", "UTC");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(negativeElapsed), "invalid-elapsed", "$.entries[0].elapsedTicks", "non-negative");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(decreasingElapsed), "invalid-elapsed", "$.entries[1].elapsedTicks", "nondecreasing");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(invalidCategory), "invalid-key", "$.entries[0].category", "Stable key");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(invalidSource), "invalid-key", "$.entries[0].source", "Stable key");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(invalidTypeKey), "invalid-key", "$.entries[0].typeKey", "Stable key");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(invalidSeverity), "invalid-key", "$.entries[0].severity", "Stable key");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(emptyCorrelation), "invalid-id", "$.entries[0].correlationId", "Correlation ID");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(tooManyRefs), "invalid-entity-reference", "$.entries[0].entityReferences", "Entity reference");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(emptyRefId), "invalid-entity-reference", "$.entries[0].entityReferences", "Entity reference");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(invalidRefKind), "invalid-entity-reference", "$.entries[0].entityReferences", "Entity reference");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(nonObjectPayload), "invalid-payload", "$.entries[0].payload", "Payload");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(oversizePayload), "invalid-payload", "$.entries[0].payload", "Payload");
            AssertError(RecordingArtifactEnvelopeValidator.ValidateArtifactEnvelope(longDisplayText), "display-text-limit", "$.entries[0].displayText", "Display text");
        }
    }

    private static void AssertError(RecordingValidationError? error, string code, string path, string messageSubstring)
    {
        Assert.That(error, Is.Not.Null, $"Expected error {code} at {path}");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(error!.Code, Is.EqualTo(code));
            Assert.That(error.Path, Is.EqualTo(path));
            Assert.That(error.Message, Does.Contain(messageSubstring));
        }
    }
}
