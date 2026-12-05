// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.Backend.Interface;
using Moba.Backend.Service.Validation;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Service;

[TestFixture]
internal static class TrainCardBuilderTests
{
    private static readonly DateTimeOffset FixedCreatedAt =
        new(2026, 10, 17, 21, 0, 0, TimeSpan.FromHours(2));

    private static readonly int[] PositionsOneToThree = [1, 2, 3];
    private static readonly bool[] ExpectedReversedFlags = [false, true, false];
    private static readonly string?[] ExpectedReversedLabels = [null, "Reversed", null];
    private static readonly int[] PositionsOneToFive = [1, 2, 3, 4, 5];

    private static readonly TrainCardBuilder Builder = new();

    [Test]
    public static void Build_SevenPositionSyntheticBaseline_PreservesOrderIdentitiesDiagnosticsAndDeepCopyIsolation()
    {
        var projectId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var trainId = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var loco1Id = Guid.Parse("30000000-0000-0000-0000-000000000001");
        var loco2Id = Guid.Parse("30000000-0000-0000-0000-000000000002");
        var passenger1Id = Guid.Parse("40000000-0000-0000-0000-000000000001");
        var goods1Id = Guid.Parse("50000000-0000-0000-0000-000000000001");
        var goods2Id = Guid.Parse("50000000-0000-0000-0000-000000000002");
        var missingGoodsId = Guid.Parse("50000000-0000-0000-0000-000000000404");

        var longMarkupName = "<script>alert('xss')</script> & {Binding Path=Evil}\n" + new string('X', 310) + " ÄÖÜß";

        var loco1 = new Locomotive { Id = loco1Id, Name = "Regional 01", DigitalAddress = 3 };
        var loco2 = new Locomotive { Id = loco2Id, Name = "Regional 01", DigitalAddress = null };
        var passenger1 = new PassengerWagon { Id = passenger1Id, Name = "Regional coach", DigitalAddress = 77 };
        var goods1 = new GoodsWagon { Id = goods1Id, Name = longMarkupName, DigitalAddress = 88 };
        var goods2 = new GoodsWagon { Id = goods2Id, Name = "Regional coach" };

        var train = new Train
        {
            Id = trainId,
            Name = "RE 14 Evening",
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = loco1Id, IsReversed = false },
                new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = passenger1Id, IsReversed = false },
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = goods1Id, IsReversed = false },
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = loco2Id, IsReversed = true },
                new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = passenger1Id, IsReversed = false },
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = missingGoodsId, IsReversed = false },
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = goods2Id, IsReversed = false }
            ]
        };

        var project = new Project
        {
            Id = projectId,
            Name = "Rhine Valley",
            Locomotives = [loco1, loco2],
            PassengerWagons = [passenger1],
            GoodsWagons = [goods1, goods2],
            Trains = [train]
        };
        var foreignProject = new Project
        {
            Id = Guid.Parse("10000000-0000-0000-0000-000000000002"),
            Name = "Foreign Project",
            GoodsWagons = [new GoodsWagon { Id = missingGoodsId, Name = "Foreign G404" }]
        };
        var solution = new Solution { Projects = [project, foreignProject] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            // Verify source was not mutated during generation.
            Assert.That(project.Name, Is.EqualTo("Rhine Valley"));
            Assert.That(train.Name, Is.EqualTo("RE 14 Evening"));
            Assert.That(train.Vehicles, Has.Count.EqualTo(7));
            Assert.That(loco2.DigitalAddress, Is.Null);
        }

        // Mutate the original source objects after generation to prove deep-copy isolation.
        project.Name = "Mutated Project";
        train.Name = "Mutated Train";
        loco1.Name = "Mutated Loco";
        loco1.DigitalAddress = 999;
        goods1.Name = "Shortened";
        train.Vehicles[3].IsReversed = false;
        train.Vehicles.Clear();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.SourceState, Is.EqualTo(TrainCardSourceState.Available));
            Assert.That(card.IsEmptyConsist, Is.False);
            Assert.That(card.ProjectId, Is.EqualTo(projectId));
            Assert.That(card.TrainId, Is.EqualTo(trainId));
            Assert.That(card.ProjectName, Is.EqualTo("Rhine Valley"));
            Assert.That(card.TrainName, Is.EqualTo("RE 14 Evening"));
            Assert.That(card.CreatedAt, Is.EqualTo(FixedCreatedAt));
            Assert.That(card.FormattedCreatedAt, Is.EqualTo("2026-10-17 21:00:00 +02:00"));
            Assert.That(card.SourceLabel, Is.EqualTo("Planned consist · Edited Solution data"));
            Assert.That(card.NonCertificationNotice, Does.Contain("physical train").And.Contain("runtime"));
            Assert.That(card.SourceDiagnostics, Is.Empty);
            Assert.That(card.Positions, Has.Count.EqualTo(7));
            Assert.That(card.Positions.Select(p => p.SourceIndex), Is.EqualTo(Enumerable.Range(0, 7)));
            Assert.That(card.Positions.Select(p => p.Position), Is.EqualTo(Enumerable.Range(1, 7)));

            // Position 1: Locomotive L1, configured DCC 3.
            var pos1 = card.Positions[0];
            Assert.That(pos1.IsValid, Is.True);
            Assert.That(pos1.Name, Is.EqualTo("Regional 01"));
            Assert.That(pos1.KindLabel, Is.EqualTo("Locomotive"));
            Assert.That(pos1.IdentityText, Does.Contain("Short ID 000000000001").And.Not.Contain(loco1Id.ToString("D")));
            Assert.That(pos1.ConfiguredDccAddress, Is.EqualTo(3u));
            Assert.That(pos1.DccAddressText, Is.EqualTo("Configured DCC: 3"));
            Assert.That(pos1.IsReversed, Is.False);
            Assert.That(pos1.OrientationText, Is.Null);
            Assert.That(pos1.Diagnostics, Is.Empty);

            // Position 2: Passenger wagon P1 (wagon function address is never copied as locomotive DCC).
            var pos2 = card.Positions[1];
            Assert.That(pos2.IsValid, Is.True);
            Assert.That(pos2.Name, Is.EqualTo("Regional coach"));
            Assert.That(pos2.KindLabel, Is.EqualTo("Passenger wagon"));
            Assert.That(pos2.IdentityText, Does.Contain(passenger1Id.ToString("D")));
            Assert.That(pos2.ConfiguredDccAddress, Is.Null);
            Assert.That(pos2.DccAddressText, Is.Null);

            // Position 3: Goods wagon G1 with markup, multiline and 300+ unbroken characters.
            var pos3 = card.Positions[2];
            Assert.That(pos3.IsValid, Is.True);
            Assert.That(pos3.Name, Is.EqualTo(longMarkupName));
            Assert.That(pos3.KindLabel, Is.EqualTo("Goods wagon"));
            Assert.That(pos3.ConfiguredDccAddress, Is.Null);

            // Position 4: Locomotive L2 with same name as L1, unconfigured DCC, reversed.
            var pos4 = card.Positions[3];
            Assert.That(pos4.IsValid, Is.True);
            Assert.That(pos4.Name, Is.EqualTo("Regional 01"));
            Assert.That(pos4.IdentityText, Does.Contain("Short ID 000000000002").And.Not.Contain(loco2Id.ToString("D")));
            Assert.That(pos4.ConfiguredDccAddress, Is.Null);
            Assert.That(pos4.DccAddressText, Is.EqualTo("DCC not configured"));
            Assert.That(pos4.IsReversed, Is.True);
            Assert.That(pos4.OrientationText, Is.EqualTo("Reversed"));

            // Position 5: Passenger wagon P1 repeated as separate occurrence.
            var pos5 = card.Positions[4];
            Assert.That(pos5.IsValid, Is.True);
            Assert.That(pos5.Position, Is.EqualTo(5));
            Assert.That(pos5.VehicleId, Is.EqualTo(passenger1Id));
            Assert.That(pos5.Name, Is.EqualTo("Regional coach"));

            // Position 6: Missing goods wagon G404 (not resolved from foreign project; never labeled LTU002).
            var pos6 = card.Positions[5];
            Assert.That(pos6.IsValid, Is.False);
            Assert.That(pos6.Position, Is.EqualTo(6));
            Assert.That(pos6.VehicleId, Is.EqualTo(missingGoodsId));
            Assert.That(pos6.VehicleKind, Is.EqualTo(TrainVehicleKind.GoodsWagon));
            Assert.That(pos6.IdentityText, Does.Contain(missingGoodsId.ToString("D")));
            Assert.That(pos6.Diagnostics, Has.Count.EqualTo(1));
            Assert.That(pos6.Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.MissingReference));
            Assert.That(pos6.Diagnostics[0].Location.FieldPath, Is.EqualTo("vehicles[5].vehicleId"));
            Assert.That(pos6.Diagnostics[0].Location.VehiclePosition, Is.EqualTo(6));
            Assert.That(pos6.Diagnostics[0].AssociatedRuleCode, Is.Null);
            Assert.That(pos6.Diagnostics[0].AssociatedFindingId, Is.Null);

            // Position 7: Goods wagon G2 with same name as P1, distinguished by kind and full ID.
            var pos7 = card.Positions[6];
            Assert.That(pos7.IsValid, Is.True);
            Assert.That(pos7.Position, Is.EqualTo(7));
            Assert.That(pos7.Name, Is.EqualTo("Regional coach"));
            Assert.That(pos7.KindLabel, Is.EqualTo("Goods wagon"));
            Assert.That(pos7.IdentityText, Does.Contain(goods2Id.ToString("D")).And.Not.Contain(passenger1Id.ToString("D")));
        }
    }

    [Test]
    public static void Build_RepeatedVehicleMoreThanTwice_PreservesEveryOccurrenceAndPerPositionOrientation()
    {
        var wagon = new GoodsWagon { Name = "Tank car" };
        var train = new Train
        {
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = wagon.Id, IsReversed = false },
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = wagon.Id, IsReversed = true },
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = wagon.Id, IsReversed = false }
            ]
        };
        var project = new Project { GoodsWagons = [wagon], Trains = [train] };
        var solution = new Solution { Projects = [project] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.Positions, Has.Count.EqualTo(3));
            Assert.That(card.Positions.Select(p => p.Position), Is.EqualTo(PositionsOneToThree));
            Assert.That(card.Positions.Select(p => p.IsReversed), Is.EqualTo(ExpectedReversedFlags));
            Assert.That(card.Positions.Select(p => p.OrientationText), Is.EqualTo(ExpectedReversedLabels));
        }
    }

    [Test]
    public static void Build_LocomotiveIdentity_ShowsUppercaseLastGuidBlockAndNeverTheFullGuid()
    {
        var projectId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var trainId = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var locoId = Guid.Parse("3f2a9c0b-1d4e-4a7b-8c91-0a1b2c3d4e5f");
        var missingId = Guid.Parse("3f2a9c0b-1d4e-4a7b-8c91-ffffffffffff");
        var train = new Train
        {
            Id = trainId,
            Name = "Short ID",
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = locoId },
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = missingId }
            ]
        };
        var project = new Project
        {
            Id = projectId,
            Name = "P",
            Trains = [train],
            Locomotives = [new Locomotive { Id = locoId, Name = "BR 218" }]
        };
        var solution = new Solution { Projects = [project] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.Positions[0].IdentityText, Is.EqualTo("Locomotive · Short ID 0A1B2C3D4E5F"));
            Assert.That(card.Positions[0].VehicleId, Is.EqualTo(locoId));
            // A reference without a record keeps its full ID: it is the only handle to find the broken entry.
            Assert.That(card.Positions[1].IdentityText, Does.Contain(missingId.ToString("D")));
        }
    }

    [Test]
    public static void Build_EmptyVehiclesList_ProducesAvailableEmptyConsistWithoutDiagnostics()
    {
        var train = new Train { Name = "Light engine slot", Vehicles = [] };
        var project = new Project { Name = "Depot", Trains = [train] };
        var solution = new Solution { Projects = [project] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.SourceState, Is.EqualTo(TrainCardSourceState.Available));
            Assert.That(card.IsEmptyConsist, Is.True);
            Assert.That(card.Positions, Is.Empty);
            Assert.That(card.SourceDiagnostics, Is.Empty);
        }
    }

    [Test]
    public static void Build_LocomotivePhoto_CopiesTheStoredReferenceOnlyForValidLocomotives()
    {
        var locoId = Guid.Parse("30000000-0000-0000-0000-000000000001");
        var blankId = Guid.Parse("30000000-0000-0000-0000-000000000002");
        var missingId = Guid.Parse("30000000-0000-0000-0000-000000000003");
        var wagonId = Guid.Parse("40000000-0000-0000-0000-000000000001");
        var train = new Train
        {
            Id = Guid.Parse("20000000-0000-0000-0000-000000000001"),
            Name = "Photos",
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = locoId },
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = blankId },
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = missingId },
                new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = wagonId }
            ]
        };
        var project = new Project
        {
            Id = Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Name = "P",
            Trains = [train],
            Locomotives =
            [
                new Locomotive { Id = locoId, Name = "BR 218", PhotoPath = "photos/locomotives/a.jpg" },
                new Locomotive { Id = blankId, Name = "Blank", PhotoPath = "  " }
            ],
            PassengerWagons = [new PassengerWagon { Id = wagonId, Name = "Coach", PhotoPath = "photos/passenger-wagons/b.jpg" }]
        };

        var card = Builder.Build(new Solution { Projects = [project] }, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.Positions[0].PhotoPath, Is.EqualTo("photos/locomotives/a.jpg"));
            Assert.That(card.Positions[0].HasPhoto, Is.True);
            Assert.That(card.Positions[1].PhotoPath, Is.Null);
            Assert.That(card.Positions[1].HasPhoto, Is.False);
            Assert.That(card.Positions[2].PhotoPath, Is.Null);
            Assert.That(card.Positions[3].PhotoPath, Is.Null);
        }

        // Editing the stored path after generation must not alter the frozen card.
        project.Locomotives[0].PhotoPath = "photos/locomotives/changed.jpg";
        Assert.That(card.Positions[0].PhotoPath, Is.EqualTo("photos/locomotives/a.jpg"));
    }

    [Test]
    public static void Build_NullVehiclesOrStaleMembership_ProducesUnavailableStateDistinctFromEmptyConsist()
    {
        var activeTrain = new Train { Name = "Active" };
        var nullVehiclesTrain = new Train { Name = "Corrupted", Vehicles = null! };
        var activeProject = new Project { Name = "Active Project", Trains = [activeTrain, nullVehiclesTrain] };
        var staleTrainSameId = new Train { Id = activeTrain.Id, Name = "Stale clone" };
        var detachedProject = new Project { Name = "Detached", Trains = [activeTrain] };
        var solution = new Solution { Projects = [activeProject] };

        var nullListCard = Builder.Build(solution, activeProject, nullVehiclesTrain, FixedCreatedAt);
        var staleTrainCard = Builder.Build(solution, activeProject, staleTrainSameId, FixedCreatedAt);
        var detachedProjectCard = Builder.Build(solution, detachedProject, activeTrain, FixedCreatedAt);
        var missingArgsCard = Builder.Build(null, null, null, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            foreach (var unavailable in new[] { nullListCard, staleTrainCard, detachedProjectCard, missingArgsCard })
            {
                Assert.That(unavailable.SourceState, Is.EqualTo(TrainCardSourceState.Unavailable));
                Assert.That(unavailable.IsEmptyConsist, Is.False);
                Assert.That(unavailable.Positions, Is.Empty);
                Assert.That(unavailable.SourceDiagnostics, Is.Not.Empty);
                Assert.That(unavailable.SourceDiagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.UnavailableSource));
            }
        }
    }

    [Test]
    public static void Build_SameGuidInOtherKindOrProject_NeverResolvesAcrossBoundaries()
    {
        var sharedId = Guid.Parse("60000000-0000-0000-0000-000000000001");
        var train = new Train
        {
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = sharedId },
                new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = sharedId },
                new Vehicle { VehicleKind = TrainVehicleKind.GoodsWagon, VehicleId = sharedId }
            ]
        };
        var project = new Project
        {
            // sharedId exists in GoodsWagons only, so Locomotive and PassengerWagon must fail while GoodsWagon resolves.
            GoodsWagons = [new GoodsWagon { Id = sharedId, Name = "Local Goods" }],
            Trains = [train]
        };
        var otherProject = new Project
        {
            Locomotives = [new Locomotive { Id = sharedId, Name = "Other Project Loco" }],
            PassengerWagons = [new PassengerWagon { Id = sharedId, Name = "Other Project Coach" }]
        };
        var solution = new Solution { Projects = [project, otherProject] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.Positions[0].IsValid, Is.False);
            Assert.That(card.Positions[0].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.MissingReference));
            Assert.That(card.Positions[0].DccAddressText, Is.Null);

            Assert.That(card.Positions[1].IsValid, Is.False);
            Assert.That(card.Positions[1].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.MissingReference));

            Assert.That(card.Positions[2].IsValid, Is.True);
            Assert.That(card.Positions[2].Name, Is.EqualTo("Local Goods"));
        }
    }

    [Test]
    public static void Build_MissingLocomotiveWithUnambiguousIdentities_AssociatesExactLtu002FindingCoordinates()
    {
        var missingLocoId = Guid.Parse("70000000-0000-0000-0000-000000000001");
        var train = new Train
        {
            Name = "Intercity",
            Vehicles = [new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = missingLocoId }]
        };
        var project = new Project { Name = "Mainline", Trains = [train] };
        var solution = new Solution { Projects = [project] };

        var analyzerResult = new LocomotiveTrainReferenceAnalyzer().Analyze(project, LocomotiveTrainSource.EditedProjectData);
        var expectedFinding = analyzerResult.Findings.Single();
        var card = Builder.Build(solution, project, train, FixedCreatedAt);
        var diagnostic = card.Positions[0].Diagnostics.Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diagnostic.Kind, Is.EqualTo(TrainCardDiagnosticKind.MissingReference));
            Assert.That(diagnostic.AssociatedRuleCode, Is.EqualTo("LTU002"));
            Assert.That(diagnostic.AssociatedFindingId, Is.EqualTo(expectedFinding.FindingId));
            Assert.That(diagnostic.Location.ProjectId, Is.EqualTo(expectedFinding.Location.ProjectId));
            Assert.That(diagnostic.Location.TrainId, Is.EqualTo(expectedFinding.Location.TrainId));
            Assert.That(diagnostic.Location.OccurrenceIndex, Is.EqualTo(expectedFinding.Location.VehicleIndex));
            Assert.That(diagnostic.Location.VehiclePosition, Is.EqualTo(expectedFinding.Location.VehiclePosition));
            Assert.That(diagnostic.Location.FieldPath, Is.EqualTo(expectedFinding.Location.FieldPath));
        }
    }

    [Test]
    public static void Build_MalformedSlotsAndDuplicateTargets_RetainPositionsWithoutCompaction()
    {
        var duplicateId = Guid.Parse("80000000-0000-0000-0000-000000000001");
        var validCoach = new PassengerWagon { Name = "Tail coach" };
        var train = new Train
        {
            Vehicles =
            [
                null!,
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = Guid.Empty },
                new Vehicle { VehicleKind = (TrainVehicleKind)999, VehicleId = Guid.NewGuid() },
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = duplicateId },
                new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = validCoach.Id }
            ]
        };
        var project = new Project
        {
            Locomotives =
            [
                new Locomotive { Id = duplicateId, Name = "Dup A", DigitalAddress = 10 },
                new Locomotive { Id = duplicateId, Name = "Dup B", DigitalAddress = 11 }
            ],
            PassengerWagons = [validCoach],
            Trains = [train]
        };
        var solution = new Solution { Projects = [project] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.Positions, Has.Count.EqualTo(5));
            Assert.That(card.Positions.Select(p => p.Position), Is.EqualTo(PositionsOneToFive));

            // Slot 0: null occurrence.
            Assert.That(card.Positions[0].IsValid, Is.False);
            Assert.That(card.Positions[0].VehicleId, Is.Null);
            Assert.That(card.Positions[0].VehicleKind, Is.Null);
            Assert.That(card.Positions[0].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.InvalidReference));
            Assert.That(card.Positions[0].Diagnostics[0].Location.FieldPath, Is.EqualTo("vehicles[0]"));

            // Slot 1: empty GUID.
            Assert.That(card.Positions[1].IsValid, Is.False);
            Assert.That(card.Positions[1].VehicleId, Is.EqualTo(Guid.Empty));
            Assert.That(card.Positions[1].DccAddressText, Is.Null);
            Assert.That(card.Positions[1].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.InvalidReference));
            Assert.That(card.Positions[1].Diagnostics[0].Location.FieldPath, Is.EqualTo("vehicles[1].vehicleId"));
            Assert.That(card.Positions[1].Diagnostics[0].AssociatedRuleCode, Is.Null);

            // Slot 2: undefined VehicleKind.
            Assert.That(card.Positions[2].IsValid, Is.False);
            Assert.That(card.Positions[2].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.InvalidReference));
            Assert.That(card.Positions[2].Diagnostics[0].Location.FieldPath, Is.EqualTo("vehicles[2].vehicleKind"));

            // Slot 3: duplicate target IDs in Locomotives -> AmbiguousReference, never picks Dup A or Dup B.
            Assert.That(card.Positions[3].IsValid, Is.False);
            Assert.That(card.Positions[3].ConfiguredDccAddress, Is.Null);
            Assert.That(card.Positions[3].DccAddressText, Is.Null);
            Assert.That(card.Positions[3].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.AmbiguousReference));
            Assert.That(card.Positions[3].Diagnostics[0].Location.FieldPath, Is.EqualTo("vehicles[3].vehicleId"));

            // Slot 4: subsequent valid coach stays at Position 5.
            Assert.That(card.Positions[4].IsValid, Is.True);
            Assert.That(card.Positions[4].Position, Is.EqualTo(5));
            Assert.That(card.Positions[4].Name, Is.EqualTo("Tail coach"));
        }
    }

    [Test]
    public static void Build_BlankNamesAndAmbiguousSourceIds_DiscloseAmbiguityWithoutWritingBackOrClaimingLtu002()
    {
        var sharedProjectId = Guid.Parse("90000000-0000-0000-0000-000000000001");
        var missingLocoId = Guid.Parse("90000000-0000-0000-0000-000000000099");
        var unnamedLoco = new Locomotive { Name = "   ", DigitalAddress = 5 };
        var train = new Train
        {
            Id = Guid.Empty,
            Name = "",
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = unnamedLoco.Id },
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = missingLocoId }
            ]
        };
        var duplicateEmptyTrain = new Train { Id = Guid.Empty, Name = "Other" };
        var project = new Project
        {
            Id = sharedProjectId,
            Name = " ",
            Locomotives = [unnamedLoco],
            Trains = [train, duplicateEmptyTrain]
        };
        var duplicateProjectInSolution = new Project { Id = sharedProjectId, Name = "Duplicate Project ID" };
        var solution = new Solution { Projects = [project, duplicateProjectInSolution] };

        var card = Builder.Build(solution, project, train, FixedCreatedAt);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(card.SourceState, Is.EqualTo(TrainCardSourceState.Available));
            Assert.That(card.ProjectName, Is.EqualTo(TrainCardBuilder.UnnamedProjectLabel));
            Assert.That(card.TrainName, Is.EqualTo(TrainCardBuilder.UnnamedTrainLabel));
            Assert.That(card.Positions[0].Name, Is.EqualTo(TrainCardBuilder.UnnamedVehicleLabel));

            // Original blank names were not overwritten.
            Assert.That(project.Name, Is.EqualTo(" "));
            Assert.That(train.Name, Is.Empty);
            Assert.That(unnamedLoco.Name, Is.EqualTo("   "));

            // Source diagnostics disclose duplicate project ID and empty/duplicate train ID.
            Assert.That(card.SourceDiagnostics.Select(d => d.Kind),
                Does.Contain(TrainCardDiagnosticKind.AmbiguousSourceIdentity)
                .And.Contain(TrainCardDiagnosticKind.InvalidSourceIdentity));

            // Missing locomotive does not claim global LTU002 association under ambiguous source identities.
            Assert.That(card.Positions[1].Diagnostics[0].Kind, Is.EqualTo(TrainCardDiagnosticKind.MissingReference));
            Assert.That(card.Positions[1].Diagnostics[0].AssociatedRuleCode, Is.Null);
            Assert.That(card.Positions[1].Diagnostics[0].AssociatedFindingId, Is.Null);
        }
    }
}
