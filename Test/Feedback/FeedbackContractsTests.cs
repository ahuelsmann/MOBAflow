// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using System.Text.Json;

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
    public void Project_WithoutFeedbackKeys_LoadsEmptyCollections()
    {
        var project = JsonSerializer.Deserialize<Project>("""{ "name": "Lakeside" }""", JsonOptions.Default)!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.FeedbackSources, Is.Empty);
            Assert.That(project.FeedbackVehicleBindings, Is.Empty);
        }
    }

    [Test]
    public void Project_FeedbackConfiguration_RoundTripsWithCamelCaseKeysAndEnumNames()
    {
        var locomotiveId = Guid.NewGuid();
        var project = new Project
        {
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "simulated-rfid",
                    CoalescingWindowMilliseconds = 250,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "reader-a", InPort = 4294967295, AllowSharedInPort = true }],
                },
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { RawIdentifier = "TAG-4711", LocomotiveId = locomotiveId, SourceType = FeedbackSourceType.Camera },
            ],
        };

        var json = JsonSerializer.Serialize(project, JsonOptions.Default);
        var loaded = JsonSerializer.Deserialize<Project>(json, JsonOptions.Default)!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(json, Does.Contain("\"feedbackSources\""));
            Assert.That(json, Does.Contain("\"feedbackVehicleBindings\""));
            Assert.That(json, Does.Contain("\"sourceType\": \"Rfid\""));
            Assert.That(json, Does.Contain("\"sourceType\": \"Camera\""));
            var source = loaded.FeedbackSources.Single();
            Assert.That(source.SourceInstanceId, Is.EqualTo("rfid-1"));
            Assert.That(source.SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
            Assert.That(source.CoalescingWindowMilliseconds, Is.EqualTo(250));
            var mapping = source.PortMappings.Single();
            Assert.That(mapping.TechnicalChannel, Is.EqualTo("reader-a"));
            Assert.That(mapping.InPort, Is.EqualTo(uint.MaxValue));
            Assert.That(mapping.AllowSharedInPort, Is.True);
            var binding = loaded.FeedbackVehicleBindings.Single();
            Assert.That(binding.RawIdentifier, Is.EqualTo("TAG-4711"));
            Assert.That(binding.LocomotiveId, Is.EqualTo(locomotiveId));
            Assert.That(binding.SourceType, Is.EqualTo(FeedbackSourceType.Camera));
        }
    }

    [Test]
    public void Project_ExplicitNullFeedbackSources_IsRejected()
    {
        Assert.That(
            () => JsonSerializer.Deserialize<Project>("""{ "feedbackSources": null }""", JsonOptions.Default),
            Throws.InstanceOf<ArgumentNullException>());
    }
}
