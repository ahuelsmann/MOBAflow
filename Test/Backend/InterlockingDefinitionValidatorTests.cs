// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using global::Moba.Backend.Service.Validation;
using global::Moba.Domain;

internal sealed class InterlockingDefinitionValidatorTests
{
    private readonly InterlockingDefinitionValidator _validator = new();

    [Test]
    public void Validate_CompleteDefinition_ReturnsValidReport()
    {
        var project = CreateValidProject();

        var report = _validator.Validate(project);

        Assert.Multiple(() =>
        {
            Assert.That(report.IsValid, Is.True);
            Assert.That(report.Findings, Is.Empty);
        });
    }

    [Test]
    public void Validate_BindingToUnknownPresentation_ReturnsBothMissingReferences()
    {
        var project = CreateValidProject();
        var binding = project.Interlocking.Bindings.Single();
        binding.TrackSegmentIds = [Guid.Parse("00000000-0000-0000-0000-000000000091")];
        binding.SignalBoxElementIds = [Guid.Parse("00000000-0000-0000-0000-000000000092")];

        var report = _validator.Validate(project);

        Assert.That(
            report.Findings.Select(finding => finding.Code),
            Is.SupersetOf(new[] { "binding.track.missing", "binding.signalbox.missing" }));
    }

    [Test]
    public void Validate_MissingClearObservation_ReturnsActionableFinding()
    {
        var project = CreateValidProject();
        project.Interlocking.Blocks.Single().FeedbackInputs.RemoveAll(input => input.Role == BlockFeedbackRole.Clear);

        var report = _validator.Validate(project);

        Assert.That(
            report.Findings.Select(finding => finding.Code),
            Does.Contain("block.feedback.clear.missing"));
    }

    [Test]
    public void Validate_NullProjectOrNullInterlocking_ThrowsOrReportsMissing()
    {
        Assert.Throws<ArgumentNullException>(() => _validator.Validate(null!));

        var project = new Project { Interlocking = null! };
        var report = _validator.Validate(project);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.IsValid, Is.False);
            AssertFinding(report, "interlocking.missing", Guid.Empty, "interlocking configuration");
        }
    }

    [Test]
    public void Validate_EmptyAndDuplicateOperationalIds_ReportsExactFindings()
    {
        var sharedId = Guid.Parse("00000000-0000-0000-0000-000000000010");
        var project = CreateValidProject();
        project.Interlocking.Turnouts.Add(new TurnoutDefinition { Id = Guid.Empty, Name = "EmptyTurnout", DecoderAddress = 1 });
        project.Interlocking.Signals.Add(new SignalDefinition { Id = Guid.Empty, Name = "EmptySignal", BaseAddress = 2044 });
        project.Interlocking.Blocks.Add(new BlockDefinition { Id = Guid.Empty, Name = "EmptyBlock" });
        project.Interlocking.Turnouts.Add(new TurnoutDefinition { Id = sharedId, Name = "DupTurnout", DecoderAddress = 10 });
        project.Interlocking.Signals.Add(new SignalDefinition { Id = sharedId, Name = "DupSignal", BaseAddress = 10 });

        var report = _validator.Validate(project);

        using (Assert.EnterMultipleScope())
        {
            AssertFinding(report, "turnout.id.empty", Guid.Empty, "turnout");
            AssertFinding(report, "signal.id.empty", Guid.Empty, "signal");
            AssertFinding(report, "block.id.empty", Guid.Empty, "block");
            AssertFinding(report, "operational.id.duplicate", sharedId, "multiple definitions");
        }
    }

    [Test]
    public void Validate_TurnoutBoundariesCommandsAndConfirmations_EnforcesAllRules()
    {
        var project = CreateValidProject();
        var validTurnout = project.Interlocking.Turnouts[0];
        validTurnout.DecoderAddress = 1;
        validTurnout.Confirmations.Add(new TurnoutConfirmationMapping
        {
            Position = TurnoutPosition.Straight,
            Conditions = [new TurnoutFeedbackCondition { FunctionAddress = 1 }, new TurnoutFeedbackCondition { FunctionAddress = 2044 }]
        });

        var invalidLow = new TurnoutDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000021"),
            Name = "   ",
            Kind = TurnoutKind.TwoWay,
            DecoderAddress = 0,
            Commands =
            [
                new TurnoutCommandMapping { Position = TurnoutPosition.Straight, Commands = [] },
                new TurnoutCommandMapping { Position = TurnoutPosition.Straight, Commands = [new TurnoutAccessoryCommand { AddressOffset = -1, Output = -1 }] },
                new TurnoutCommandMapping { Position = TurnoutPosition.DivergingRight, Commands = [new TurnoutAccessoryCommand { AddressOffset = 2045, Output = 2 }] },
            ],
            Confirmations =
            [
                new TurnoutConfirmationMapping { Position = TurnoutPosition.Straight, Conditions = [] },
                new TurnoutConfirmationMapping { Position = TurnoutPosition.Straight, Conditions = [new TurnoutFeedbackCondition { FunctionAddress = 0 }, new TurnoutFeedbackCondition { FunctionAddress = 2045 }] },
            ]
        };
        var invalidThreeWay = new TurnoutDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000022"),
            Name = "W3",
            Kind = TurnoutKind.ThreeWay,
            DecoderAddress = 2045,
            Commands =
            [
                new TurnoutCommandMapping { Position = TurnoutPosition.Straight, Commands = [new TurnoutAccessoryCommand { AddressOffset = 0, Output = 0 }] },
                new TurnoutCommandMapping { Position = TurnoutPosition.DivergingLeft, Commands = [new TurnoutAccessoryCommand { AddressOffset = 0, Output = 1 }] },
            ]
        };
        var validThreeWay = new TurnoutDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000023"),
            Name = "W3Valid",
            Kind = TurnoutKind.ThreeWay,
            DecoderAddress = 2044,
            Commands =
            [
                new TurnoutCommandMapping { Position = TurnoutPosition.Straight, Commands = [new TurnoutAccessoryCommand { AddressOffset = 0, Output = 0 }] },
                new TurnoutCommandMapping { Position = TurnoutPosition.DivergingLeft, Commands = [new TurnoutAccessoryCommand { AddressOffset = 0, Output = 1 }] },
                new TurnoutCommandMapping { Position = TurnoutPosition.DivergingRight, Commands = [new TurnoutAccessoryCommand { AddressOffset = 0, Output = 0 }] },
            ]
        };
        project.Interlocking.Turnouts.AddRange((TurnoutDefinition[])[invalidLow, invalidThreeWay, validThreeWay]);

        var report = _validator.Validate(project);

        using (Assert.EnterMultipleScope())
        {
            AssertFinding(report, "turnout.name.missing", invalidLow.Id, "turnout");
            AssertFinding(report, "turnout.address.range", invalidLow.Id, "1 and 2044");
            AssertFinding(report, "turnout.address.range", invalidThreeWay.Id, "1 and 2044");
            Assert.That(report.Findings.Any(f => f.EntityId == validTurnout.Id), Is.False);
            Assert.That(report.Findings.Any(f => f.EntityId == validThreeWay.Id), Is.False);
            AssertFinding(report, "turnout.command.missing", invalidLow.Id, "DivergingLeft");
            AssertFinding(report, "turnout.command.missing", invalidThreeWay.Id, "DivergingRight");
            AssertFinding(report, "turnout.command.duplicate", invalidLow.Id, "Straight");
            AssertFinding(report, "turnout.command.unsupported", invalidLow.Id, "DivergingRight");
            AssertFinding(report, "turnout.command.sequence.missing", invalidLow.Id, "accessory command");
            AssertFinding(report, "turnout.command.address", invalidLow.Id, "1 and 2044");
            AssertFinding(report, "turnout.command.output", invalidLow.Id, "0 or 1");
            AssertFinding(report, "turnout.confirmation.duplicate", invalidLow.Id, "Straight");
            AssertFinding(report, "turnout.confirmation.conditions.missing", invalidLow.Id, "feedback condition");
            AssertFinding(report, "turnout.confirmation.address", invalidLow.Id, "1 and 2044");
        }
    }

    [Test]
    public void Validate_SignalsBlocksConnectionsAndBindings_EnforcesAllRulesAndDeterministicOrdering()
    {
        var project = CreateValidProject();
        var turnoutId = project.Interlocking.Turnouts[0].Id;
        var signalId = project.Interlocking.Signals[0].Id;
        var blockId = project.Interlocking.Blocks[0].Id;
        var trackSegmentId = project.TrackPlan!.Segments[0].Id;
        var signalBoxElementId = project.SignalBoxPlan!.Elements[0].Id;

        var badSignalLow = new SignalDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000031"),
            Name = "",
            BaseAddress = 0,
            IsMultiplexed = true,
            MultiplexerArticleNumber = "",
            MainSignalArticleNumber = null
        };
        var badSignalHigh = new SignalDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000032"),
            Name = "S2",
            BaseAddress = 2045,
            IsMultiplexed = true,
            MultiplexerArticleNumber = "5229",
            MainSignalArticleNumber = "4042"
        };
        project.Interlocking.Signals.AddRange((SignalDefinition[])[badSignalLow, badSignalHigh]);

        var badBlock = new BlockDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000041"),
            Name = " ",
            BoundaryElementIds = [turnoutId, turnoutId, Guid.Parse("00000000-0000-0000-0000-000000000099")],
            FeedbackInputs = []
        };
        var contradictoryBlock = new BlockDefinition
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000042"),
            Name = "B2",
            BoundaryElementIds = [turnoutId],
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 0, Role = BlockFeedbackRole.Clear, ActiveState = true },
                new BlockFeedbackInput { InPort = 513, Role = BlockFeedbackRole.Clear, ActiveState = true },
                new BlockFeedbackInput { InPort = 513, Role = BlockFeedbackRole.Clear, ActiveState = true },
                new BlockFeedbackInput { InPort = 0, Role = BlockFeedbackRole.Occupied, ActiveState = true },
            ]
        };
        project.Interlocking.Blocks.AddRange((BlockDefinition[])[badBlock, contradictoryBlock]);

        var missingConnId = Guid.Parse("00000000-0000-0000-0000-000000000098");
        project.Interlocking.Connections.AddRange((OperationalConnection[])[
            new OperationalConnection { FromOperationalId = turnoutId, ToOperationalId = turnoutId },
            new OperationalConnection { FromOperationalId = turnoutId, ToOperationalId = missingConnId },
            new OperationalConnection { FromOperationalId = blockId, ToOperationalId = turnoutId, IsBidirectional = true },
            new OperationalConnection { FromOperationalId = signalId, ToOperationalId = blockId, IsBidirectional = false },
            new OperationalConnection { FromOperationalId = blockId, ToOperationalId = signalId, IsBidirectional = false },
        ]);

        var emptyBindingId = Guid.Parse("00000000-0000-0000-0000-000000000097");
        project.Interlocking.Bindings.AddRange((OperationalBinding[])[
            new OperationalBinding { OperationalId = emptyBindingId, TrackSegmentIds = [], SignalBoxElementIds = [] },
            new OperationalBinding { OperationalId = signalId, TrackSegmentIds = [trackSegmentId, trackSegmentId], SignalBoxElementIds = [signalBoxElementId, signalBoxElementId] },
            new OperationalBinding { OperationalId = signalId, TrackSegmentIds = [trackSegmentId], SignalBoxElementIds = [] },
        ]);

        var report = _validator.Validate(project);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.IsValid, Is.False);
            AssertFinding(report, "signal.name.missing", badSignalLow.Id, "signal");
            AssertFinding(report, "signal.address.range", badSignalLow.Id, "1 and 2044");
            AssertFinding(report, "signal.address.range", badSignalHigh.Id, "1 and 2044");
            AssertFinding(report, "signal.multiplexer.missing", badSignalLow.Id, "multiplexer");
            AssertFinding(report, "signal.article.missing", badSignalLow.Id, "main signal");
            AssertFinding(report, "block.name.missing", badBlock.Id, "block");
            AssertFinding(report, "block.boundary.duplicate", badBlock.Id, "listed more than once");
            AssertFinding(report, "block.boundary.missing", badBlock.Id, "does not exist");
            AssertFinding(report, "block.feedback.missing", badBlock.Id, "occupancy feedback");
            AssertFinding(report, "block.feedback.occupied.missing", badBlock.Id, "occupied observation");
            AssertFinding(report, "block.feedback.range", contradictoryBlock.Id, "1 and 512");
            AssertFinding(report, "block.feedback.duplicate", contradictoryBlock.Id, "duplicated");
            AssertFinding(report, "block.feedback.contradictory", contradictoryBlock.Id, "occupied and clear");
            AssertFinding(report, "connection.endpoint.same", turnoutId, "two different objects");
            AssertFinding(report, "connection.endpoint.missing", turnoutId, "does not exist");
            AssertFinding(report, "connection.duplicate", turnoutId, "more than once");
            Assert.That(report.Findings.Any(f => f.Code == "connection.duplicate" && f.EntityId == signalId), Is.False);
            AssertFinding(report, "binding.operational.missing", emptyBindingId, "unknown operational object");
            AssertFinding(report, "binding.representation.missing", emptyBindingId, "page representation");
            AssertFinding(report, "binding.track.duplicate", signalId, "listed more than once");
            AssertFinding(report, "binding.signalbox.duplicate", signalId, "listed more than once");
            AssertFinding(report, "binding.operational.duplicate", signalId, "multiple binding records");
            AssertFinding(report, "binding.track.conflict", trackSegmentId, "multiple operational objects");
            AssertFinding(report, "binding.signalbox.conflict", signalBoxElementId, "multiple operational objects");

            var trackConflict = report.Findings.Single(f => f.Code == "binding.track.conflict");
            Assert.That(trackConflict.RelatedIds, Is.EqualTo(new[] { turnoutId, signalId }));
            Assert.That(trackConflict.Id, Does.StartWith("binding.track.conflict:"));

            var sortedIds = report.Findings
                .OrderBy(f => f.Code, StringComparer.Ordinal)
                .ThenBy(f => f.EntityId)
                .ThenBy(f => f.Id, StringComparer.Ordinal)
                .Select(f => f.Id)
                .ToArray();
            Assert.That(report.Findings.Select(f => f.Id).ToArray(), Is.EqualTo(sortedIds));
        }

        var warningOnlyReport = new InterlockingValidationReport((InterlockingValidationFinding[])[
            new InterlockingValidationFinding("warn.only", InterlockingValidationSeverity.Warning, Guid.Empty, [], "warning")
        ]);
        Assert.That(warningOnlyReport.IsValid, Is.True);
    }

    [Test]
    public void Validate_NullTrackAndSignalBoxPlans_StillReportsMissingRepresentationReferences()
    {
        var project = CreateValidProject();
        project.TrackPlan = null!;
        project.SignalBoxPlan = null!;

        var report = _validator.Validate(project);

        using (Assert.EnterMultipleScope())
        {
            AssertFinding(report, "binding.track.missing", project.Interlocking.Turnouts[0].Id, "does not exist");
            AssertFinding(report, "binding.signalbox.missing", project.Interlocking.Turnouts[0].Id, "does not exist");
        }
    }

    private static void AssertFinding(InterlockingValidationReport report, string code, Guid entityId, string messageSubstring)
    {
        Assert.That(
            report.Findings.Any(f =>
                f.Code == code
                && f.EntityId == entityId
                && f.Message.Contains(messageSubstring, StringComparison.Ordinal)),
            Is.True,
            $"Expected finding {code} for {entityId} containing '{messageSubstring}'.");
    }

    private static Project CreateValidProject()
    {
        var turnoutId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var signalId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var blockId = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var trackSegmentId = Guid.Parse("00000000-0000-0000-0000-000000000005");
        var signalBoxElementId = Guid.Parse("00000000-0000-0000-0000-000000000006");

        return new Project
        {
            TrackPlan = new TrackPlanDocument
            {
                Segments = [new TrackPlanSegment { Id = trackSegmentId, Code = "WR" }]
            },
            SignalBoxPlan = new SignalBoxPlan
            {
                Elements = [new SbSwitch { Id = signalBoxElementId, Name = "W1" }]
            },
            Interlocking = new InterlockingDefinition
            {
                Turnouts =
                [
                    new TurnoutDefinition
                    {
                        Id = turnoutId,
                        Name = "W1",
                        DecoderAddress = 10,
                        Commands =
                        [
                            new TurnoutCommandMapping
                            {
                                Position = TurnoutPosition.Straight,
                                Commands = [new TurnoutAccessoryCommand { Output = 0 }]
                            },
                            new TurnoutCommandMapping
                            {
                                Position = TurnoutPosition.DivergingLeft,
                                Commands = [new TurnoutAccessoryCommand { Output = 1 }]
                            }
                        ]
                    }
                ],
                Signals =
                [
                    new SignalDefinition { Id = signalId, Name = "N1", BaseAddress = 20 }
                ],
                Blocks =
                [
                    new BlockDefinition
                    {
                        Id = blockId,
                        Name = "Platform",
                        BoundaryElementIds = [turnoutId, signalId],
                        FeedbackInputs =
                        [
                            new BlockFeedbackInput
                            {
                                InPort = 1,
                                Role = BlockFeedbackRole.Occupied,
                                ActiveState = true
                            },
                            new BlockFeedbackInput
                            {
                                InPort = 1,
                                Role = BlockFeedbackRole.Clear,
                                ActiveState = false
                            }
                        ]
                    }
                ],
                Connections =
                [
                    new OperationalConnection { FromOperationalId = signalId, ToOperationalId = turnoutId },
                    new OperationalConnection { FromOperationalId = turnoutId, ToOperationalId = blockId }
                ],
                Bindings =
                [
                    new OperationalBinding
                    {
                        OperationalId = turnoutId,
                        TrackSegmentIds = [trackSegmentId],
                        SignalBoxElementIds = [signalBoxElementId]
                    }
                ]
            }
        };
    }
}
