// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Domain;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.ViewModel;
using Moba.SharedUI.Desktop.ViewModel;

using Moq;
using Moba.Backend.Discovery;
using Moba.Backend.Simulation;
using Moba.Test.Helpers;

/// <summary>
/// Covers the Z21 finder: every found Z21 is listed until a project uses it, and each Z21 belongs to one project.
/// </summary>
[TestFixture]
internal sealed class Z21AssignmentViewModelTests
{
    private static readonly string[] BothAddresses = ["192.168.0.111", "192.168.0.112"];
    private static readonly string[] SecondAddress = ["192.168.0.112"];
    private static readonly string[] FirstAddress = ["192.168.0.111"];
    private static readonly string[] SimulatorAddress = ["192.0.2.21"];

    [Test]
    public async Task Search_ListsOnlyZ21sThatNoProjectUses()
    {
        var solution = TwoProjects(firstProjectZ21: "192.168.0.111");
        var viewModel = Create(solution, out _);

        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.UnassignedZ21s.Select(z21 => z21.IpAddress), Is.EqualTo(SecondAddress));
            Assert.That(viewModel.UnassignedZ21s[0].Detail, Is.EqualTo("Serial number 2002, port 21105"));
            Assert.That(viewModel.StatusText, Is.EqualTo("2 Z21 found; 1 not assigned yet."));
        }
    }

    [Test]
    public async Task AssignToProject_SelectsTheProjectStoresTheZ21AndReportsTheChange()
    {
        var solution = TwoProjects(firstProjectZ21: string.Empty);
        var viewModel = Create(solution, out var session);
        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var target = session.SolutionViewModel!.Projects[1];
        var changes = new List<string?>();
        session.ModelChanged += (_, e) => changes.Add(e.PropertyName);

        var assigned = viewModel.AssignToProject(viewModel.UnassignedZ21s[0], target);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(assigned, Is.True);
            Assert.That(session.SelectedProject, Is.SameAs(target));
            Assert.That(target.Model.Z21.IpAddress, Is.EqualTo("192.168.0.111"));
            Assert.That(target.Model.Z21.Port, Is.EqualTo(21105));
            Assert.That(target.Model.Z21.SerialNumber, Is.EqualTo(1001u));
            Assert.That(changes, Does.Contain(nameof(ProjectViewModel.Z21IpAddress)), "The session saves the assignment.");
            Assert.That(viewModel.UnassignedZ21s.Select(z21 => z21.IpAddress), Is.EqualTo(SecondAddress));
        }
    }

    [Test]
    public async Task AssignToProject_RefusesAZ21ThatAnotherProjectUses()
    {
        var solution = TwoProjects(firstProjectZ21: string.Empty);
        var viewModel = Create(solution, out var session);
        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var candidate = viewModel.UnassignedZ21s[0];
        var first = session.SolutionViewModel!.Projects[0];
        var second = session.SolutionViewModel.Projects[1];
        viewModel.AssignToProject(candidate, first);

        var assigned = viewModel.AssignToProject(candidate, second);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(assigned, Is.False);
            Assert.That(second.Z21IpAddress, Is.Empty);
            Assert.That(first.Z21IpAddress, Is.EqualTo("192.168.0.111"));
        }
    }

    [Test]
    public async Task AssignToSelectedProject_UsesTheSameAssignmentRulesAndRefreshesTheFinder()
    {
        var viewModel = Create(TwoProjects(firstProjectZ21: string.Empty), out var session);
        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var candidate = viewModel.UnassignedZ21s[0];
        var first = session.SolutionViewModel!.Projects[0];
        var second = session.SolutionViewModel.Projects[1];
        session.SelectedProject = first;

        viewModel.AssignToSelectedProjectCommand.Execute(candidate);
        session.SelectedProject = second;
        viewModel.AssignToSelectedProjectCommand.Execute(candidate);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.Model.Z21.IpAddress, Is.EqualTo(candidate.IpAddress));
            Assert.That(first.Model.Z21.Port, Is.EqualTo(candidate.Port));
            Assert.That(first.Model.Z21.SerialNumber, Is.EqualTo(candidate.SerialNumber));
            Assert.That(second.Z21IpAddress, Is.Empty, "Double-click must not take a Z21 owned by another project.");
            Assert.That(session.SelectedProject, Is.SameAs(second));
            Assert.That(viewModel.UnassignedZ21s.Select(z21 => z21.IpAddress), Is.EqualTo(SecondAddress));
        }
    }

    [Test]
    public async Task RemoveZ21_MakesTheZ21AvailableAgain()
    {
        var solution = TwoProjects(firstProjectZ21: "192.168.0.111");
        var viewModel = Create(solution, out var session);
        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var first = session.SolutionViewModel!.Projects[0];
        session.SelectedProject = first;

        first.RemoveZ21Command.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(first.Model.Z21.IpAddress, Is.Empty);
            Assert.That(first.RemoveZ21Command.CanExecute(null), Is.False);
            Assert.That(viewModel.UnassignedZ21s.Select(z21 => z21.IpAddress), Is.EqualTo(BothAddresses));
        }
    }

    [Test]
    public async Task Search_LabelsTheSimulatedZ21_SortsItLast_AndLetsItBeAssigned()
    {
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveredZ21[])[
                SimulatedZ21DiscoveryService.SimulatedZ21,
                new DiscoveredZ21("192.168.0.111", 21105, 1001)
            ]);
        var session = CreateSession(TwoProjects(firstProjectZ21: string.Empty));
        var viewModel = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);
        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var real = viewModel.UnassignedZ21s[0];
        var simulated = viewModel.UnassignedZ21s[1];
        var target = session.SolutionViewModel!.Projects[1];

        var assigned = viewModel.AssignToProject(simulated, target);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(real.IsSimulated, Is.False);
            Assert.That(real.Title, Is.EqualTo("Z21 192.168.0.111"));
            Assert.That(simulated.IsSimulated, Is.True);
            Assert.That(simulated.Title, Is.EqualTo("Simulated Z21 (no hardware)"));
            Assert.That(simulated.Detail, Is.EqualTo("Simulator, not a real command station (192.0.2.21)"));
            Assert.That(assigned, Is.True);
            Assert.That(target.Model.Z21.IpAddress, Is.EqualTo("192.0.2.21"));
            Assert.That(viewModel.UnassignedZ21s.Select(z21 => z21.IpAddress), Is.EqualTo(FirstAddress));
        }
    }

    [Test]
    public async Task Search_ReportsAFailureWithoutListingStaleResults()
    {
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("network down"));
        var session = CreateSession(TwoProjects(firstProjectZ21: string.Empty));
        var viewModel = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);

        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.UnassignedZ21s, Is.Empty);
            Assert.That(viewModel.StatusText, Is.EqualTo("Z21 search failed: network down"));
            Assert.That(viewModel.IsSearching, Is.False);
        }
    }

    [Test]
    public void ChangingTheIpAddress_ForgetsTheSerialNumber()
    {
        var project = new ProjectViewModel(new Project { Z21 = { IpAddress = "192.168.0.111", SerialNumber = 1001 } }, TestViewModelServices.Default);

        project.Z21IpAddress = " 192.168.0.120 ";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Model.Z21.IpAddress, Is.EqualTo("192.168.0.120"));
            Assert.That(project.Model.Z21.SerialNumber, Is.Null);
            Assert.That(project.Z21Summary, Is.EqualTo("Z21 192.168.0.120:21105"));
        }
    }

    [TestCase("192.0.2.21")]
    [TestCase("192.0.2.5")]
    public async Task Search_LabelsOnlyTheFindersOwnSimulatedEntry_NotAPhysicalResultAtTheSameAddress(string address)
    {
        // With the simulator off the decorator passes physical results through; only its own entry is the simulator.
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveredZ21[])[new DiscoveredZ21(address, 21105, 4242)]);
        var session = CreateSession(TwoProjects(firstProjectZ21: string.Empty));
        var viewModel = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);

        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var candidate = viewModel.UnassignedZ21s.Single();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(candidate.IsSimulated, Is.False);
            Assert.That(candidate.Title, Is.EqualTo($"Z21 {address}"));
            Assert.That(candidate.AccessibleName, Does.Not.StartWith("Simulated"));
        }
    }

    [Test]
    public void TheFinderEntriesNameTheSimulatedZ21FirstForScreenReaders()
    {
        var simulated = new Z21AssignmentCandidate("192.0.2.21", 21105, 21021, IsSimulated: true);
        var real = new Z21AssignmentCandidate("192.168.0.111", 21105, 1001);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(simulated.AccessibleName,
                Is.EqualTo("Simulated Z21, no hardware, address 192.0.2.21. Double-click or press Enter to assign."));
            Assert.That(real.AccessibleName,
                Is.EqualTo("Z21 192.168.0.111, serial number 1001, port 21105. Double-click or press Enter to assign."));
        }
    }

    [Test]
    public async Task Search_StillListsTheSimulatedZ21_WhenTheNetworkSearchFails()
    {
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Z21NetworkSearchFailedException(
                (DiscoveredZ21[])[SimulatedZ21DiscoveryService.SimulatedZ21],
                new System.Net.Sockets.SocketException(10050)));
        var session = CreateSession(TwoProjects(firstProjectZ21: string.Empty));
        var viewModel = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);

        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.UnassignedZ21s.Select(z21 => z21.IpAddress), Is.EqualTo(SimulatorAddress));
            Assert.That(viewModel.UnassignedZ21s[0].IsSimulated, Is.True);
            Assert.That(viewModel.StatusText, Does.StartWith("The network search failed; only the simulated Z21 is listed."));
            Assert.That(viewModel.IsSearching, Is.False);
        }
    }

    [Test]
    public async Task Search_SaysSo_WhenTheNetworkSearchFailsAndTheSimulatedZ21IsAlreadyAssigned()
    {
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Z21NetworkSearchFailedException(
                (DiscoveredZ21[])[SimulatedZ21DiscoveryService.SimulatedZ21],
                new System.Net.Sockets.SocketException(10050)));
        var session = CreateSession(TwoProjects(firstProjectZ21: "192.0.2.21"));
        var viewModel = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);

        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.UnassignedZ21s, Is.Empty);
            Assert.That(viewModel.StatusText,
                Does.StartWith("The network search failed; the simulated Z21 is already assigned to a project."));
        }
    }

    [Test]
    public async Task AfterANetworkSearchFailure_TheStatusFollowsTheSimulatedZ21sAssignment()
    {
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Z21NetworkSearchFailedException(
                (DiscoveredZ21[])[SimulatedZ21DiscoveryService.SimulatedZ21],
                new System.Net.Sockets.SocketException(10050)));
        var session = CreateSession(TwoProjects(firstProjectZ21: string.Empty));
        var viewModel = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);
        await viewModel.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        var project = session.SolutionViewModel!.Projects[0];

        viewModel.AssignToProject(viewModel.UnassignedZ21s[0], project);
        var afterAssigning = viewModel.StatusText;
        project.Z21IpAddress = string.Empty;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterAssigning,
                Does.StartWith("The network search failed; the simulated Z21 is already assigned to a project."));
            Assert.That(viewModel.UnassignedZ21s, Has.Count.EqualTo(1));
            Assert.That(viewModel.StatusText, Does.StartWith("The network search failed; only the simulated Z21 is listed."));
        }
    }

    [Test]
    public void OneZ21AddressEdit_SavesAndRecreatesTheRuntimeOnce()
    {
        // The derived Z21 summary and simulated flag change with the address; they are not edits of their own.
        var runtimes = new Mock<IProjectRuntimeHost>();
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        var session = new SolutionSession(
            TwoProjects(firstProjectZ21: string.Empty),
            TestFileServices.CreateMock().Object,
            dispatcher.Object,
            runtimes.Object,
            NullLogger<SolutionSession>.Instance, TestViewModelServices.Default);
        var project = session.SolutionViewModel!.Projects[0];
        session.SelectedProject = project;
        runtimes.Invocations.Clear();
        // Every tracked edit raises ModelChanged once and then saves the solution.
        var saves = new List<string?>();
        session.ModelChanged += (_, e) => saves.Add(e.PropertyName);

        project.Z21IpAddress = "192.0.2.21";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saves, Is.EqualTo(new[] { nameof(ProjectViewModel.Z21IpAddress) }), "One edit is one save.");
            runtimes.Verify(value => value.ReplaceAsync(project.Model, It.IsAny<CancellationToken>()), Times.Once);
            runtimes.Verify(value => value.UpdateAsync(It.IsAny<Project>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }

    [TestCase("192.0.2.21", true, "Simulated Z21 (no hardware)")]
    [TestCase(" 192.0.2.21 ", true, "Simulated Z21 (no hardware)")]
    [TestCase("192.0.2.5", false, "Z21 192.0.2.5:21105")]
    [TestCase("192.168.0.111", false, "Z21 192.168.0.111:21105")]
    public void AProjectNamesItsZ21Simulated_OnlyForTheSimulatorAddress(string address, bool simulated, string summary)
    {
        var project = new ProjectViewModel(new Project(), TestViewModelServices.Default);
        var changes = new List<string?>();
        project.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        project.Z21IpAddress = address;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.IsZ21Simulated, Is.EqualTo(simulated));
            Assert.That(project.Z21Summary, Is.EqualTo(summary));
            Assert.That(changes, Does.Contain(nameof(ProjectViewModel.IsZ21Simulated)));
        }
    }

    [TestCase("192.0.2.21", "Station, Simulated Z21, no hardware")]
    [TestCase("192.168.0.111", "Station, Z21 192.168.0.111:21105")]
    [TestCase("", "Station, No Z21 assigned")]
    public void AProjectsAccessibleName_NamesItsZ21_AndTheSimulatedOneAsSuch(string address, string expected)
    {
        var project = new ProjectViewModel(new Project { Name = "Station" }, TestViewModelServices.Default);

        project.Z21IpAddress = address;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.AccessibleName, Is.EqualTo(expected));
            Assert.That(project.ToString(), Is.EqualTo(expected), "List items read their text from ToString.");
            Assert.That(ProjectViewModel.FormatAccessibleName(project.Name, project.Z21IpAddress, project.Z21Summary),
                Is.EqualTo(expected), "The project list binds the formatter to the source properties.");
        }
    }

    private static Solution TwoProjects(string firstProjectZ21) => new()
    {
        Projects =
        [
            new Project { Name = "Station", Z21 = { IpAddress = firstProjectZ21 } },
            new Project { Name = "Yard" }
        ]
    };

    private static Z21AssignmentViewModel Create(Solution solution, out SolutionSession session)
    {
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(value => value.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveredZ21[])[
                new DiscoveredZ21("192.168.0.111", 21105, 1001),
                new DiscoveredZ21("192.168.0.112", 21105, 2002)
            ]);
        session = CreateSession(solution);
        return new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);
    }

    private static SolutionSession CreateSession(Solution solution)
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        return new SolutionSession(
            solution,
            TestFileServices.CreateMock().Object,
            dispatcher.Object,
            new Mock<IProjectRuntimeHost>().Object,
            NullLogger<SolutionSession>.Instance, TestViewModelServices.Default);
    }
}
