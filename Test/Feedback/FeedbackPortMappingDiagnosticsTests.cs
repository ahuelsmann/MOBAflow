// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Moba.Backend.Service.Feedback;
using Moba.Backend.Service.Validation;
using Moba.Common.Configuration;
using Moba.Common.Multiplex;
using Moba.Domain;

[TestFixture]
internal sealed class FeedbackPortMappingDiagnosticsTests
{
    [Test]
    public void Analyze_ValidMultiSourceProjectWithMutualSharedInPort_HasNoFeedbackDiagnostics()
    {
        var locomotive = new Locomotive { Id = Guid.NewGuid(), Name = "BR 103", DigitalAddress = 10 };
        var project = new Project
        {
            Name = "Valid Modular Layout",
            Locomotives = [locomotive],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "RFID 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1, AllowSharedInPort = true }
                    ]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-1",
                    Name = "Camera 1",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "ZONE-1", InPort = 1, AllowSharedInPort = true }
                    ]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    RawIdentifier = "E0040150",
                    LocomotiveId = locomotive.Id,
                    SourceType = FeedbackSourceType.Rfid
                }
            ]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 8);
        var diagnostics = service.Analyze(project);

        Assert.That(diagnostics, Is.Empty);
    }

    [Test]
    public void Analyze_ZeroInPortAndDuplicateChannelAndUnknownProvider_EmitErrors()
    {
        var project = new Project
        {
            Name = "Broken Feedback Config",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "RFID 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "nonexistent-provider",
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 0 },
                        new FeedbackPortMapping { TechnicalChannel = "ant-1", InPort = 2 }
                    ]
                }
            ]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 8);
        var diagnostics = service.Analyze(project);
        var ruleCodes = diagnostics.Select(d => d.RuleCode).ToArray();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostics.All(d => d.Severity == ProjectDiagnosticSeverity.Error), Is.True);
            Assert.That(ruleCodes, Does.Contain("FB001")); // InPort == 0
            Assert.That(ruleCodes, Does.Contain("FB002")); // Duplicate (SourceInstanceId, TechnicalChannel)
            Assert.That(ruleCodes, Does.Contain("FB004")); // Unknown ProviderKey
        }
    }

    [Test]
    public void Analyze_UnapprovedSharedInPortCollision_EmitsError_UnlessSecondSourceIsDisabled()
    {
        var source1 = new FeedbackSourceDefinition
        {
            SourceInstanceId = "rfid-1",
            Name = "RFID One",
            SourceType = FeedbackSourceType.Rfid,
            ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 3, AllowSharedInPort = true }]
        };
        var source2 = new FeedbackSourceDefinition
        {
            SourceInstanceId = "cam-1",
            Name = "Camera One",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z", InPort = 3, AllowSharedInPort = false }]
        };
        var project = new Project
        {
            Name = "Shared Port Collision",
            FeedbackSources = [source1, source2]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 8);
        var diagnostics = service.Analyze(project);
        var collision = diagnostics.Single(d => d.RuleCode == "FB003");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(collision.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Error));
            Assert.That(collision.Message, Does.Contain("3"));
            Assert.That(collision.Message, Does.Contain("RFID One"));
            Assert.That(collision.Message, Does.Contain("Camera One"));
            Assert.That(collision.TargetIds, Is.EquivalentTo(new[] { source1.Id, source2.Id }));
        }

        source2.IsEnabled = false;
        Assert.That(service.Analyze(project).Any(d => d.RuleCode == "FB003"), Is.False);
    }

    [Test]
    public void Analyze_ProviderTypeMismatchAndMissingLocomotiveBinding_EmitErrors()
    {
        var missingLocoId = Guid.NewGuid();
        var project = new Project
        {
            Name = "Type Mismatch and Missing Loco",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-as-rfid",
                    Name = "Mismatched Source",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 2 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    RawIdentifier = "TAG-ORPHAN",
                    LocomotiveId = missingLocoId,
                    SourceType = FeedbackSourceType.Rfid
                }
            ]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 8);
        var diagnostics = service.Analyze(project);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostics.Any(d => d.RuleCode == "FB005" && d.Severity == ProjectDiagnosticSeverity.Error), Is.True);
            var bindingError = diagnostics.Single(d => d.RuleCode == "FB008");
            Assert.That(bindingError.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Error));
            Assert.That(bindingError.TargetIds, Does.Contain(missingLocoId));
        }
    }

    [Test]
    public void Analyze_InPortExceedingHostLimit_EmitsWarningNamingConfiguredLimit()
    {
        var project = new Project
        {
            Name = "Beyond Host Feedback Limit",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-high",
                    Name = "High Port Reader",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 24 }]
                }
            ]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 16);
        var diagnostics = service.Analyze(project);
        var warning = diagnostics.Single(d => d.RuleCode == "FB007");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(warning.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Warning));
            Assert.That(warning.Message, Does.Contain("16"));
            Assert.That(warning.Message, Does.Contain("24"));
        }
    }

    [TestCase("zone-1", TestName = "{m}(non_numeric_channel)")]
    [TestCase("0", TestName = "{m}(zero_channel)")]
    [TestCase("161", TestName = "{m}(above_rbus_max_channel)")]
    public void Analyze_InvalidZ21RBusChannel_EmitsError(string invalidChannel)
    {
        var project = new Project
        {
            Name = "Invalid Z21 Channel",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-bad",
                    Name = "Bad Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = invalidChannel, InPort = 1 }]
                }
            ]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 16);
        var diagnostics = service.Analyze(project);
        var error = diagnostics.Single(d => d.RuleCode == "FB009");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(error.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Error));
            Assert.That(error.Message, Does.Contain(invalidChannel));
        }
    }

    [Test]
    public void Analyze_ValidMaxZ21RBusChannel160_DoesNotEmitInvalidChannelError()
    {
        var project = new Project
        {
            Name = "Valid Z21 Max Channel",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-max",
                    Name = "Max Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "160", InPort = 1 }]
                }
            ]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 16);
        var diagnostics = service.Analyze(project);

        Assert.That(diagnostics.Any(d => d.RuleCode == "FB009"), Is.False);
    }

    [Test]
    public void Analyze_NullEntryInFeedbackSources_EmitsError()
    {
        var project = new Project
        {
            Name = "Null Source Entry",
            FeedbackSources = [null!]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 16);
        var diagnostics = service.Analyze(project);
        var error = diagnostics.Single(d => d.RuleCode == "FB009");

        Assert.That(error.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Error));
    }

    [Test]
    public void Analyze_JourneyEventWithMissingRequiredLocomotive_EmitsError()
    {
        var missingLocomotiveId = Guid.NewGuid();
        var journeyEvent = new JourneyEvent
        {
            InPort = 1,
            Count = 1,
            RequiredLocomotiveId = missingLocomotiveId,
            Enabled = true
        };
        var journey = new Journey
        {
            Name = "Missing Loco Filter Journey",
            EventPlan = new JourneyEventPlan { Events = [journeyEvent] }
        };
        var project = new Project
        {
            Name = "Journey Filter Missing Loco",
            Journeys = [journey]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 16);
        var diagnostics = service.Analyze(project);
        var error = diagnostics.Single(d => d.RuleCode == "FB010");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(error.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Error));
            Assert.That(error.TargetIds, Is.EquivalentTo(new[] { journey.Id, journeyEvent.Id, missingLocomotiveId }));
        }
    }

    [Test]
    public void Analyze_NegativeCoalescingWindow_EmitsError()
    {
        var source = new FeedbackSourceDefinition
        {
            SourceInstanceId = "rfid-neg",
            Name = "RFID Negative Window",
            SourceType = FeedbackSourceType.Rfid,
            ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
            CoalescingWindowMilliseconds = -100,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
        };
        var project = new Project
        {
            Name = "Negative Coalescing Project",
            FeedbackSources = [source]
        };

        var service = CreateDiagnosticsService(countOfFeedbackPoints: 16);
        var diagnostics = service.Analyze(project);
        var error = diagnostics.Single(d => d.RuleCode == "FB011");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(error.Severity, Is.EqualTo(ProjectDiagnosticSeverity.Error));
            Assert.That(error.TargetIds, Is.EquivalentTo(new[] { source.Id }));
        }
    }

    private static ProjectDiagnosticsService CreateDiagnosticsService(int countOfFeedbackPoints)
    {
        var settings = new AppSettings();
        settings.Counter.CountOfFeedbackPoints = countOfFeedbackPoints;
        return new ProjectDiagnosticsService(
            new DigitalAddressConflictDetector(new DefaultMultiplexerProvider()),
            new InterlockingDefinitionValidator(),
            new LocomotiveTrainReferenceAnalyzer(),
            settings);
    }
}
