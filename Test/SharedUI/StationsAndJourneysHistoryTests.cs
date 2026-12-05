// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Backend.Interface;
using Moba.Domain;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Test.Helpers;

using Moq;

/// <summary>Stations, platforms, journeys and stops as shared history steps (<c>FR-006</c>, <c>FR-012</c>, slice 3A2a).</summary>
internal static partial class SolutionSessionHistoryTests
{
    private static readonly string[] AfterDeleteNames = ["B", "New Station"];
    private static readonly string[] ReorderedNames = ["C", "A", "B"];
    private static readonly int[] Positions12 = [1, 2];
    private static readonly int[] Positions123 = [1, 2, 3];

    private static StationsPageViewModel StationsPage(TestRollingStockPages pages, ISolutionSession session) =>
        pages.GetStationsPage(session, Mock.Of<IConnectionRuntime>(), Mock.Of<Moba.Common.Events.IEventBus>());

    private static JourneysPageViewModel JourneysPage(TestRollingStockPages pages, ISolutionSession session) =>
        pages.GetJourneysPage(session, Mock.Of<IRuntimeCommandGateway>(), Mock.Of<IUiDispatcher>());

    [Test]
    public static void ProjectStationAndPlatform_AddAndDelete_AreOneStepEachAndRestoreTheSameInstances()
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = StationsPage(pages, session);
        var vm = session.SelectedProject!;

        page.AddProjectStationCommand.Execute(null);
        var station = project.Stations.Single();
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Add station New Station")));

        page.AddPlatformToProjectStationCommand.Execute(null);
        var platform = station.Platforms[1];
        Assert.That(session.History.UndoDescription, Is.EqualTo("Add platform Platform 2 to station New Station"));
        page.DeleteProjectStationPlatformCommand.Execute(null);
        Assert.That((station.Platforms, session.History.UndoCount), Is.EqualTo((new List<Platform> { station.Platforms[0] }, 3)));

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(station.Platforms[1], Is.SameAs(platform));
            Assert.That(vm.Stations[0].Platforms, Has.Count.EqualTo(2));
        }

        session.History.Undo();
        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Stations, Is.Empty);
            Assert.That(vm.Stations, Is.Empty);
            Assert.That(page.SelectedProjectStation, Is.Null);
        }

        session.History.Redo();
        Assert.That(project.Stations.Single(), Is.SameAs(station));
    }

    [Test]
    public static void PlatformDelete_ClearsTheStationReference_AndUndoRestoresBothAsOneStep()
    {
        var (first, second) = (new Platform { Name = "1", Number = 1 }, new Platform { Name = "2", Number = 2 });
        var station = new Station { Name = "Central", Platforms = [first, second], PlatformId = second.Id };
        var project = new Project { Name = "P", Stations = [station] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = StationsPage(pages, session);
        page.SelectedProjectStation = session.SelectedProject!.Stations[0];
        page.SelectedProjectStationPlatform = page.SelectedProjectStation.Platforms[1];

        page.DeleteProjectStationPlatformCommand.Execute(null);
        var afterDelete = (station.PlatformId, station.Platforms.Count, session.History.UndoCount);
        session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterDelete, Is.EqualTo(((Guid?)null, 1, 1)));
            Assert.That((station.PlatformId, station.Platforms[1]), Is.EqualTo((second.Id, second)));
        }

        session.History.Redo();
        Assert.That((station.PlatformId, station.Platforms.Count), Is.EqualTo(((Guid?)null, 1)));
    }

    [Test]
    public static void JourneyAndStopEdits_AreOneStepEach_AndStopsKeepTheirNumbers()
    {
        var (a, b) = (new Station { Name = "A" }, new Station { Name = "B" });
        var journey = new Journey { Name = "Line", Stations = [a, b] };
        var project = new Project { Name = "P", Journeys = [journey] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = JourneysPage(pages, session);
        var journeyVm = session.SelectedProject!.Journeys[0];
        page.SelectedJourney = journeyVm;

        page.AddStationCommand.Execute(null);
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Add stop New Station to journey Line")));
        page.SelectedStation = journeyVm.Stations[0];
        page.DeleteStationCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(journey.Stations.Select(s => s.Name), Is.EqualTo(AfterDeleteNames));
            Assert.That(journeyVm.Stations.Select(s => s.Position), Is.EqualTo(Positions12));
        }

        var wrapperB = journeyVm.Stations[0];
        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(journey.Stations[0], Is.SameAs(a));
            Assert.That(journeyVm.Stations[1], Is.SameAs(wrapperB));
            Assert.That(journeyVm.Stations.Select(s => s.Position), Is.EqualTo(Positions123));
        }

        session.History.Undo();
        Assert.That(journey.Stations, Is.EqualTo(new[] { a, b }));

        page.AddJourneyCommand.Execute(null);
        var added = project.Journeys[1];
        page.DeleteJourneyCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Journeys, Is.EqualTo(new[] { journey }));
            Assert.That(page.SelectedJourney, Is.Null);
        }

        session.History.Undo();
        Assert.That(project.Journeys[1], Is.SameAs(added));
        session.History.Undo();
        Assert.That(project.Journeys, Is.EqualTo(new[] { journey }));
    }

    [Test]
    public static void DeletedJourney_KeepsItsStops_SoUndoRestoresThem()
    {
        var stop = new Station { Name = "A" };
        var journey = new Journey { Name = "Line", Stations = [stop] };
        var project = new Project { Name = "P", Journeys = [journey] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = JourneysPage(pages, session);
        page.SelectedJourney = session.SelectedProject!.Journeys[0];

        page.DeleteJourneyCommand.Execute(null);
        session.History.Undo();

        Assert.That((project.Journeys.Single(), journey.Stations), Is.EqualTo((journey, new List<Station> { stop })));
    }

    [Test]
    public static void StopReorder_IsOneStep_AndUndoKeepsTheWrapperInstances()
    {
        var stops = new[] { new Station { Name = "A" }, new Station { Name = "B" }, new Station { Name = "C" } };
        var journey = new Journey { Name = "Line", Stations = [.. stops] };
        var project = new Project { Name = "P", Journeys = [journey] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = JourneysPage(pages, session);
        var journeyVm = session.SelectedProject!.Journeys[0];
        page.SelectedJourney = journeyVm;
        var wrappers = journeyVm.Stations.ToList();

        journeyVm.MoveStationTo(journeyVm.Stations[2], 0);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Reorder stops of journey Line")));
            Assert.That(journey.Stations.Select(s => s.Name), Is.EqualTo(ReorderedNames));
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(journey.Stations, Is.EqualTo(stops));
            Assert.That(journeyVm.Stations, Is.EqualTo(wrappers));
            Assert.That(journeyVm.Stations.Select(s => s.Position), Is.EqualTo(Positions123));
        }

        session.History.Redo();
        Assert.That(journey.Stations.Select(s => s.Name), Is.EqualTo(ReorderedNames));
    }

    [Test]
    public static void ApplyStationOrder_RejectsAnOrderThatIsNotAPermutation()
    {
        var stop = new Station { Name = "A" };
        var journey = new Journey { Name = "Line", Stations = [stop] };
        var vm = new Moba.SharedUI.ViewModel.JourneyViewModel(journey, new Project());

        List<Station> foreign = [new Station { Name = "X" }];
        List<Station> duplicate = [stop, stop];
        List<Station> empty = [];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.ApplyStationOrder(foreign), Is.False);
            Assert.That(vm.ApplyStationOrder(duplicate), Is.False);
            Assert.That(vm.ApplyStationOrder(empty), Is.False);
            Assert.Throws<ArgumentNullException>(() => vm.ApplyStationOrder(null!));
            Assert.That(journey.Stations, Is.EqualTo(new[] { stop }));
        }
    }
}
