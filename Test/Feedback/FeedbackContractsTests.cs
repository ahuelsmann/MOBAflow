// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Moba.Domain;
using Moba.Feedback.Base;

[TestFixture]
internal sealed class FeedbackContractsTests
{
    [Test]
    public void Project_DefaultsFeedbackCollectionsToEmpty()
    {
        var project = new Project();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.FeedbackSources, Is.Not.Null.And.Empty);
            Assert.That(project.FeedbackVehicleBindings, Is.Not.Null.And.Empty);
        }
    }

    [Test]
    public void FeedbackSourceDefinition_ResolveSourceInstanceId_FallsBackToIdWhenBlank()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var implicitSource = new FeedbackSourceDefinition { Id = id, SourceInstanceId = "  " };
        var explicitSource = new FeedbackSourceDefinition { Id = id, SourceInstanceId = " rfid-east " };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(implicitSource.ResolveSourceInstanceId(), Is.EqualTo(id.ToString("D")));
            Assert.That(explicitSource.ResolveSourceInstanceId(), Is.EqualTo("rfid-east"));
        }
    }

    [Test]
    public void FeedbackVehicleIdentity_FactoriesPreserveKindAndIdentifiers()
    {
        var locoId = Guid.NewGuid();
        var known = FeedbackVehicleIdentity.Known(locoId, "TAG-4711");
        var unknown = FeedbackVehicleIdentity.Unknown("TAG-DEAD");
        var ambiguous = FeedbackVehicleIdentity.Ambiguous("CAM-ZONE-1");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(FeedbackVehicleIdentity.None.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.None));
            Assert.That(FeedbackVehicleIdentity.None.LocomotiveId, Is.Null);
            Assert.That(known.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.Known));
            Assert.That(known.LocomotiveId, Is.EqualTo(locoId));
            Assert.That(known.RawIdentifier, Is.EqualTo("TAG-4711"));
            Assert.That(unknown.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.Unknown));
            Assert.That(unknown.RawIdentifier, Is.EqualTo("TAG-DEAD"));
            Assert.That(ambiguous.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.Ambiguous));
            Assert.Throws<ArgumentException>(() => FeedbackVehicleIdentity.Known(Guid.Empty));
            Assert.Throws<ArgumentException>(() => FeedbackVehicleIdentity.Unknown(" "));
        }
    }

    [Test]
    public void NullFeedbackSource_ExposesDefaultHealthAndAcceptsBindingUpdates()
    {
        using var source = new NullFeedbackSource("null-1", "Disabled Reader", FeedbackSourceType.Rfid);
        source.UpdateVehicleBindings((FeedbackVehicleBinding[])[new FeedbackVehicleBinding { RawIdentifier = "TAG-1", LocomotiveId = Guid.NewGuid() }]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(source.SourceInstanceId, Is.EqualTo("null-1"));
            Assert.That(source.SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
            Assert.That(source.CurrentHealth.DisplayName, Is.EqualTo("Disabled Reader"));
            Assert.That(source.CurrentHealth.State, Is.EqualTo(FeedbackSourceConnectionState.Disconnected));
        }
    }

    [Test]
    public void FeedbackCountedObservation_CarriesSharedCoreAndMetadata()
    {
        var now = new DateTimeOffset(2026, 12, 3, 14, 32, 8, TimeSpan.Zero);
        var correlation = Guid.NewGuid();
        var identity = FeedbackVehicleIdentity.Known(Guid.NewGuid(), "TAG-4711");

        var counted = new FeedbackCountedObservation(
            InPort: 2,
            Count: 1,
            ObservedAtUtc: now,
            LastLapTime: TimeSpan.FromSeconds(12),
            SourceType: FeedbackSourceType.Rfid,
            SourceInstanceId: "rfid-1",
            CorrelationId: correlation,
            VehicleIdentity: identity,
            Generation: 3,
            InputRevision: 4);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counted.InPort, Is.EqualTo(2u));
            Assert.That(counted.Count, Is.EqualTo(1UL));
            Assert.That(counted.ObservedAtUtc, Is.EqualTo(now));
            Assert.That(counted.LastLapTime, Is.EqualTo(TimeSpan.FromSeconds(12)));
            Assert.That(counted.SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
            Assert.That(counted.SourceInstanceId, Is.EqualTo("rfid-1"));
            Assert.That(counted.CorrelationId, Is.EqualTo(correlation));
            Assert.That(counted.VehicleIdentity, Is.EqualTo(identity));
            Assert.That(counted.Generation, Is.EqualTo(3));
            Assert.That(counted.InputRevision, Is.EqualTo(4));
        }
    }
}
