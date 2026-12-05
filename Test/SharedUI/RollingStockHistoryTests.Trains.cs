// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Backend.Interface;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.ViewModel;
using Moba.Test.Helpers;

using Moq;

/// <summary>Wagons, trains and consist rows as shared history steps (<c>FR-006</c>, <c>FR-012</c>, slice 3A1b).</summary>
internal static partial class SolutionSessionHistoryTests
{
    private static Mock<IConnectionRuntime> CreateConnection()
    {
        var connection = new Mock<IConnectionRuntime>();
        connection.Setup(x => x.UpdateProjectAsync(It.IsAny<Project>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return connection;
    }

    [Test]
    public static void WagonAddAndDelete_AreOneStepEachAndUndoable()
    {
        WagonAddAndDelete(passenger: true);
        WagonAddAndDelete(passenger: false);
    }

    private static void WagonAddAndDelete(bool passenger)
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetWagonsPage(session);
        var vm = session.SelectedProject!;
        IList<WagonViewModel> Views() => passenger ? [.. vm.PassengerWagons] : [.. vm.GoodsWagons];
        int ModelCount() => passenger ? project.PassengerWagons.Count : project.GoodsWagons.Count;

        if (passenger) page.AddPassengerWagonCommand.Execute(null); else page.AddGoodsWagonCommand.Execute(null);
        var name = Views()[0].Name;
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, $"Add {(passenger ? "passenger" : "goods")} wagon {name}")));
        if (passenger) page.DeletePassengerWagonCommand.Execute(null); else page.DeleteGoodsWagonCommand.Execute(null);
        Assert.That((session.History.UndoCount, session.History.UndoDescription, ModelCount()), Is.EqualTo((2, $"Delete {(passenger ? "passenger" : "goods")} wagon {name}", 0)));

        session.History.Undo();
        Assert.That((ModelCount(), Views().Count), Is.EqualTo((1, 1)));
        session.History.Undo();
        Assert.That((ModelCount(), Views().Count), Is.EqualTo((0, 0)));
    }

    [Test]
    public static void TrainAddAndDelete_AreOneStepEachAndConsistRowsAreOneStepEach()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var coach = new PassengerWagon { Name = "Coach" };
        var project = new Project { Name = "P", Locomotives = [locomotive], PassengerWagons = [coach] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetTrainsPage(session, CreateConnection().Object);
        var vm = session.SelectedProject!;

        page.AddTrainCommand.Execute(null);
        var train = project.Trains.Single();
        Assert.That(session.History.UndoDescription, Is.EqualTo($"Add train {train.Name}"));
        page.AddLocomotiveToSelectedTrain(vm.Locomotives[0]);
        page.AddPassengerWagonToSelectedTrain(vm.PassengerWagons[0]);
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((3, $"Add vehicle to train {train.Name}")));
        page.SelectedVehicles.Move(1, 0);
        page.SynchronizeSelectedVehicles();
        using (Assert.EnterMultipleScope())
        {
            Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((4, $"Reorder consist of train {train.Name}")));
            Assert.That(train.Vehicles.Select(v => v.VehicleId), Is.EqualTo(new[] { coach.Id, locomotive.Id }));
        }
        page.RemoveSelectedVehicle(page.SelectedVehicles[0]);
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((5, $"Remove vehicle from train {train.Name}")));

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(train.Vehicles.Select(v => v.VehicleId), Is.EqualTo(new[] { coach.Id, locomotive.Id }));
            Assert.That(page.SelectedVehicles.Select(v => v.VehicleId), Is.EqualTo(new[] { coach.Id, locomotive.Id }));
        }
        session.History.Undo();
        Assert.That(train.Vehicles.Select(v => v.VehicleId), Is.EqualTo(new[] { locomotive.Id, coach.Id }));
        session.History.Redo();
        session.History.Redo();
        Assert.That(train.Vehicles.Select(v => v.VehicleId), Is.EqualTo(new[] { locomotive.Id }));
        session.History.Undo();
        session.History.Undo();
        session.History.Undo();
        session.History.Undo();
        Assert.That(train.Vehicles, Is.Empty);

        // Train delete: one step, undo restores the same train at its index.
        session.History.Undo();
        Assert.That(project.Trains, Is.Empty);
        session.History.Redo();
        page.SelectedTrain = vm.Trains[0];
        page.DeleteTrainCommand.Execute(null);
        Assert.That((project.Trains, session.History.UndoDescription), Is.EqualTo((new List<Train>(), $"Delete train {train.Name}")));
        session.History.Undo();
        Assert.That((project.Trains.Single(), vm.Trains.Single().Model), Is.EqualTo((train, train)));
    }

    [Test]
    public static void ConsistDirectionToggle_IsOneUndoableStep()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var train = new Train { Name = "Express", Vehicles = [new Vehicle { VehicleId = locomotive.Id, VehicleKind = TrainVehicleKind.Locomotive }] };
        var project = new Project { Name = "P", Locomotives = [locomotive], Trains = [train] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetTrainsPage(session, CreateConnection().Object);

        page.SelectedVehicles[0].ToggleDirectionCommand!.Execute(null);
        var reversed = (train.Vehicles[0].IsReversed, session.History.UndoCount, session.History.UndoDescription);
        session.History.Undo();
        var restored = (train.Vehicles[0].IsReversed, page.SelectedVehicles[0].IsReversed);
        session.History.Redo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reversed, Is.EqualTo((true, 1, "Reverse vehicle in train Express")));
            Assert.That(restored, Is.EqualTo((false, false)));
            Assert.That(train.Vehicles[0].IsReversed, Is.True);
        }
    }

    [Test]
    public static void ReorderThroughTheSelectedTrain_IsExactlyOneStep()
    {
        var project = new Project { Name = "P", Locomotives = [new Locomotive()], PassengerWagons = [new PassengerWagon()] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetTrainsPage(session, CreateConnection().Object);
        page.AddTrainCommand.Execute(null);
        page.AddLocomotiveToSelectedTrain(session.SelectedProject!.Locomotives[0]);
        page.AddPassengerWagonToSelectedTrain(session.SelectedProject.PassengerWagons[0]);
        var before = session.History.UndoCount;

        page.SelectedVehicles.Move(1, 0);
        page.SynchronizeSelectedVehicles();

        Assert.That(session.History.UndoCount - before, Is.EqualTo(1));
    }

    [Test]
    public static void SelectedJourneyOfAProjectOutsideTheTree_StaysTrackedWhileItsProjectIsSelected()
    {
        var journey1 = new Journey { Name = "J1" };
        var journey2 = new Journey { Name = "J2" };
        var outside = new ProjectViewModel(new Project { Name = "Outside", Journeys = [journey1, journey2] }, TestViewModelServices.Default);
        var session = CreateSession(new Solution { Projects = [new Project { Name = "A" }] }, out _, out _);
        session.SelectedProject = outside;
        session.SelectedJourney = outside.Journeys[0];

        session.SelectedJourney = outside.Journeys[1];
        outside.Journeys[0].Name = "J1 edited";

        Assert.That(session.History.UndoCount, Is.EqualTo(1));
    }
}
