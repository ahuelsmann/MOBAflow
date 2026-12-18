// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.Test.Helpers;
using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.SharedUI.Configuration;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Mobile;
using Moba.SharedUI.Service;

using Moq;

/// <summary>
/// Verifies deferred MAUI view-model startup behavior.
/// </summary>
[TestFixture]
internal sealed partial class MauiViewModelInitializationTests
{
    private readonly List<MauiViewModel> _createdViewModels = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var viewModel in _createdViewModels)
        {
            viewModel.NotifyApplicationStopping();
        }

        _createdViewModels.Clear();
    }

    [Test]
    public void Constructor_DoesNotStartDeferredStartupWork()
    {
        var dependencies = CreateDependencies();

        _ = CreateViewModel(dependencies);

        dependencies.NetworkNotifierMock.Verify(notifier => notifier.StartListening(), Times.Never);
        dependencies.MobaRuntimeMock.Verify(client => client.StartAsync(It.IsAny<CancellationToken>()), Times.Never);
        dependencies.MobaRuntimeMock.Verify(client => client.SetSystemStatePollingInterval(It.IsAny<int>()), Times.Never);
        dependencies.RestDiscoveryMock.Verify(service => service.DiscoverServerAsync(It.IsAny<string?>()), Times.Never);
        dependencies.RestDiscoveryMock.Verify(service => service.DiscoverServerFastAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task InitializeAsync_StartsDeferredStartupWorkOnce_AndClampsFeedbackPointCount()
    {
        var settings = new UiSettings();
        settings.Counter.CountOfFeedbackPoints = 0;

        var dependencies = CreateDependencies(settings);
        dependencies.RestDiscoveryMock
            .Setup(service => service.DiscoverServerFastAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("192.168.0.79", 5001));
        dependencies.RestDiscoveryMock
            .Setup(service => service.DiscoverServerAsync(It.IsAny<string?>()))
            .ReturnsAsync(("192.168.0.79", 5001));
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(false);

        var viewModel = CreateViewModel(dependencies);

        await viewModel.InitializeAsync();
        await viewModel.InitializeAsync();
        await Task.Delay(2200);

        Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(1));
        Assert.That(viewModel.Statistics, Has.Count.EqualTo(1));
        Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(1));
        dependencies.NetworkNotifierMock.Verify(notifier => notifier.StartListening(), Times.Once);
        dependencies.MobaRuntimeMock.Verify(client => client.StartAsync(It.IsAny<CancellationToken>()), Times.Once);
        dependencies.MobaRuntimeMock.Verify(client => client.SetSystemStatePollingInterval(5), Times.Once);
        dependencies.RestDiscoveryMock.Verify(service => service.DiscoverServerFastAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        dependencies.RestDiscoveryMock.Verify(service => service.DiscoverServerAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        // The phone never searches for a Z21; without a selected project it has none to connect to.
        dependencies.MobaRuntimeMock.Verify(client => client.ConnectAsync(It.IsAny<CancellationToken>()), Times.Never);
        dependencies.SettingsServiceMock.Verify(service => service.SaveSettingsAsync(settings), Times.AtLeastOnce);
    }

    [Test]
    public async Task IncrementFeedbackPoints_ReplacesStatisticsCollectionAndKeepsListInSync()
    {
        var settings = new UiSettings();
        settings.Counter.CountOfFeedbackPoints = 1;

        var dependencies = CreateDependencies(settings);
        var viewModel = CreateViewModel(dependencies);

        await viewModel.InitializeAsync();

        var previousStatisticsReference = viewModel.Statistics;
        viewModel.IncrementFeedbackPointsCommand.Execute(null);

        Assert.Multiple(() =>
        {
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(2));
            Assert.That(viewModel.Statistics, Has.Count.EqualTo(2));
            Assert.That(ReferenceEquals(previousStatisticsReference, viewModel.Statistics), Is.False);
        });
    }

    [Test]
    public void NotifyApplicationStopping_UnsubscribesFromEventBusSnapshots()
    {
        var dependencies = CreateDependencies();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(dependencies, eventBus);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot { IsConnected = true, StatusText = "Connected" }));
        Assert.That(viewModel.IsConnected, Is.True);

        viewModel.NotifyApplicationStopping();

        Assert.That(eventBus.GetSubscriberCount<RuntimeSnapshotChangedEvent>(), Is.EqualTo(0));
        Assert.That(eventBus.GetSubscriberCount<FeedbackReceivedEvent>(), Is.EqualTo(0));

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot { IsConnected = false, StatusText = "Disconnected" }));
        Assert.That(viewModel.IsConnected, Is.True);
        dependencies.NetworkNotifierMock.Verify(notifier => notifier.StopListening(), Times.Once);
    }

    [Test]
    public void CounterSnapshotsUseOnlyLocalRuntimeAndSurviveCollectionRecreation()
    {
        var dependencies = CreateDependencies();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(dependencies, eventBus, runtimeHubRemoteClient: Mock.Of<IRuntimeHubRemoteClient>());
        viewModel.CountOfFeedbackPoints = 1;
        var locoId = Guid.NewGuid();
        var lastFeedback = DateTimeOffset.UtcNow;
        var local = new MobaRuntimeSnapshot
        {
            InPortCounters = (InPortCounterSnapshot[])[new InPortCounterSnapshot(1, 5, lastFeedback, TimeSpan.FromSeconds(20), Moba.Domain.FeedbackSourceType.Rfid, locoId)],
            FeedbackSources = (FeedbackSourceStatusSnapshot[])[new FeedbackSourceStatusSnapshot("__default-z21-rbus__", "Z21 R-BUS", Moba.Domain.FeedbackSourceType.Occupancy, Moba.Domain.FeedbackSourceConnectionState.Connected)]
        };
        eventBus.Publish(new RuntimeSnapshotChangedEvent(local));
        eventBus.Publish(new RuntimeSnapshotChangedEvent(local));
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            InPortCounters = (InPortCounterSnapshot[])[new InPortCounterSnapshot(1, 99, lastFeedback, null)]
        }));
        viewModel.IncrementFeedbackPointsCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Statistics[0].Count, Is.EqualTo(5));
            Assert.That(viewModel.Statistics[0].LastFeedbackTime, Is.EqualTo(lastFeedback.UtcDateTime));
            Assert.That(viewModel.Statistics[0].LastLapTime, Is.EqualTo(TimeSpan.FromSeconds(20)));
            Assert.That(viewModel.Statistics[0].LastSourceType, Is.EqualTo(Moba.Domain.FeedbackSourceType.Rfid));
            Assert.That(viewModel.Statistics[0].LastLocomotiveId, Is.EqualTo(locoId));
            Assert.That(viewModel.FeedbackSources, Has.Count.EqualTo(1));
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Z21 R-BUS (Connected)"));
            Assert.That(viewModel.FeedbackSourcesStatusText, Does.Not.Contain("__default-z21-rbus__"));
            Assert.That(viewModel.Statistics[1].Count, Is.Zero);
            Assert.That(eventBus.GetSubscriberCount<FeedbackReceivedEvent>(), Is.Zero);
        }
        eventBus.Publish(new RuntimeSnapshotChangedEvent(MobaRuntimeSnapshot.Empty));
        Assert.That(viewModel.Statistics.All(stat => stat.Count == 0 && !stat.HasReceivedFirstLap), Is.True);
    }

    [Test]
    public async Task CounterResetWaitsForTheGatewayAndProjectsTheConfirmedLocalCount()
    {
        var dependencies = CreateDependencies();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var gateway = new Mock<IRuntimeCommandGateway>();
        var resetCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gateway.Setup(value => value.ResetInPortCountersAsync(It.IsAny<CancellationToken>())).Returns(resetCompleted.Task);
        var viewModel = CreateViewModel(dependencies, eventBus, runtimeCommandGateway: gateway.Object);
        viewModel.CountOfFeedbackPoints = 1;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            InPortCounters = (InPortCounterSnapshot[])[new InPortCounterSnapshot(1, 7, null, null)]
        }));

        var reset = viewModel.ResetCountersCommand.ExecuteAsync(null);
        try
        {
            Assert.That(viewModel.Statistics.Single().Count, Is.EqualTo(7));
        }
        finally
        {
            resetCompleted.TrySetResult();
            await reset.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
        }

        Assert.That(viewModel.Statistics.Single().Count, Is.Zero);
        gateway.Verify(value => value.ResetInPortCountersAsync(It.IsAny<CancellationToken>()), Times.Once);
        dependencies.MobaRuntimeMock.Verify(value => value.ResetInPortCountersAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailedCounterResetPreservesCountsAndReportsTheError(bool unexpected)
    {
        var dependencies = CreateDependencies();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        dependencies.MobaRuntimeMock.Setup(value => value.ResetInPortCountersAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(unexpected ? new IOException("Reset unavailable") : new InvalidOperationException("Reset unavailable"));
        var viewModel = CreateViewModel(dependencies, eventBus);
        viewModel.CountOfFeedbackPoints = 1;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            InPortCounters = (InPortCounterSnapshot[])[new InPortCounterSnapshot(1, 7, null, null)]
        }));

        await viewModel.ResetCountersCommand.ExecuteAsync(null).ConfigureAwait(true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Statistics.Single().Count, Is.EqualTo(7));
            Assert.That(viewModel.CounterResetError, Is.EqualTo("Reset unavailable"));
        }
    }

    [Test]
    public void EndingMobaflowSession_RefreshesLocalFeedbackSources_WithoutLocalProject()
    {
        var settings = new UiSettings();
        settings.RestApi.IsConnectionEnabled = true;
        settings.RestApi.CurrentIpAddress = "192.168.0.50";
        settings.RestApi.Port = 5001;

        var dependencies = CreateDependencies(settings);
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(true);
        var hubConnected = true;
        var remoteZ21Connected = true;
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        hubClientMock.SetupGet(client => client.IsConnected).Returns(() => hubConnected);
        hubClientMock.SetupGet(client => client.HasActiveHost).Returns(() => remoteZ21Connected);
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var viewModel = CreateViewModel(dependencies, eventBus, runtimeHubRemoteClient: hubClientMock.Object, coordinator: coordinator);
        viewModel.SetMobaflowConnectionEnabledForTest(true);
        viewModel.IsRestApiReachable = true;
        viewModel.SetRuntimeHubConnected(true);
        viewModel.SetRemoteZ21Connected(true);

        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            FeedbackSources = (FeedbackSourceStatusSnapshot[])[new FeedbackSourceStatusSnapshot("remote-cam", "Host Camera", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)]
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Has.Count.EqualTo(1));
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Host Camera (Connected)"));
        }

        // Remote Z21 disconnect ends command routing, while reachable MOBAflow module health stays visible.
        remoteZ21Connected = false;
        viewModel.SetRemoteZ21Connected(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(coordinator.PreferRemoteRuntime, Is.False);
            Assert.That(viewModel.FeedbackSources, Has.Count.EqualTo(1));
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Host Camera (Connected)"));
        }

        // Subsequent remote updates still show non-Z21 module health even while remote Z21 stays offline.
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("remote-z21", "Z21 R-BUS", Moba.Domain.FeedbackSourceType.Occupancy, Moba.Domain.FeedbackSourceConnectionState.Disconnected),
                new FeedbackSourceStatusSnapshot("remote-cam", "Host Camera", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        }));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Z21 R-BUS (Disconnected); Host Camera (Connected)"));

        // Ending the reachable MOBAflow hub stream refreshes FeedbackSources back to the local snapshot.
        hubConnected = false;
        viewModel.SetRuntimeHubConnected(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Is.Empty);
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("No feedback modules active"));
        }
    }

    [Test]
    public void RemoteFeedbackSources_AreScopedToSelectedProject_AndClearedOnProjectSwitch()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var projectB = new Moba.Domain.Project { Name = "Layout B" };
        var solution = new Moba.Domain.Solution { Projects = [projectA, projectB] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var settings = new UiSettings();
        settings.RestApi.IsConnectionEnabled = true;
        settings.RestApi.CurrentIpAddress = "192.168.0.50";
        settings.RestApi.Port = 5001;

        var dependencies = CreateDependencies(settings);
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(true);
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        hubClientMock.SetupGet(client => client.IsConnected).Returns(true);
        hubClientMock.SetupGet(client => client.HasActiveHost).Returns(true);
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var viewModel = CreateViewModel(
            dependencies,
            eventBus,
            runtimeHubRemoteClient: hubClientMock.Object,
            coordinator: coordinator,
            projectContext: projectContext);
        viewModel.SetMobaflowConnectionEnabledForTest(true);
        viewModel.IsRestApiReachable = true;
        viewModel.SetRuntimeHubConnected(true);
        viewModel.SetRemoteZ21Connected(true);

        // Stale snapshot for Project B while Project A is selected must be ignored.
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectB.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])[new FeedbackSourceStatusSnapshot("cam-b", "Cam B", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)]
        }));
        Assert.That(viewModel.FeedbackSources, Is.Empty);

        // Snapshot matching selected Project A updates the mobile health projection.
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])[new FeedbackSourceStatusSnapshot("cam-a", "Cam A", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)]
        }));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam A (Connected)"));

        // Switching the selected project clears Project A's modules immediately.
        var projectVmB = projectContext.SolutionViewModel!.Projects.Single(p => p.Model.Id == projectB.Id);
        projectContext.SelectedProject = projectVmB;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Is.Empty);
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("No feedback modules active"));
        }
    }

    [Test]
    public void DeselectingLastProject_KeepsLocalFeedbackSourcesCleared_EvenIfLocalSnapshotFollows()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var solution = new Moba.Domain.Solution { Projects = [projectA] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var settings = new UiSettings();
        var dependencies = CreateDependencies(settings);
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var viewModel = CreateViewModel(
            dependencies,
            eventBus,
            runtimeHubRemoteClient: hubClientMock.Object,
            coordinator: coordinator,
            projectContext: projectContext);

        var staleProjectSnapshot = new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("cam-a", "Cam A", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        };
        eventBus.Publish(new RuntimeSnapshotChangedEvent(staleProjectSnapshot));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam A (Connected)"));

        // Deselect the last project and then emit another local snapshot still carrying the previous ProjectId.
        projectContext.SelectedProject = null;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(staleProjectSnapshot));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Is.Empty);
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("No feedback modules active"));
        }
    }

    [Test]
    public void SelectingFirstProject_ClearsUnscopedRemoteFeedbackSourcesFromOtherProject()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var projectB = new Moba.Domain.Project { Name = "Layout B" };
        var solution = new Moba.Domain.Solution { Projects = [projectA, projectB] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution);
        projectContext.SelectedProject = null;

        var settings = new UiSettings();
        settings.RestApi.IsConnectionEnabled = true;
        settings.RestApi.CurrentIpAddress = "192.168.0.50";
        settings.RestApi.Port = 5001;

        var dependencies = CreateDependencies(settings);
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(true);
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        hubClientMock.SetupGet(client => client.IsConnected).Returns(true);
        hubClientMock.SetupGet(client => client.HasActiveHost).Returns(true);
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var viewModel = CreateViewModel(
            dependencies,
            eventBus,
            runtimeHubRemoteClient: hubClientMock.Object,
            coordinator: coordinator,
            projectContext: projectContext);
        viewModel.SetMobaflowConnectionEnabledForTest(true);
        viewModel.IsRestApiReachable = true;
        viewModel.SetRuntimeHubConnected(true);
        viewModel.SetRemoteZ21Connected(true);
        Assert.That(projectContext.SelectedProject, Is.Null);

        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("cam-a", "Cam A", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        }));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam A (Connected)"));

        projectContext.SelectedProject = projectContext.SolutionViewModel!.Projects.Single(p => p.Model.Id == projectB.Id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Is.Empty);
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("No feedback modules active"));
        }
    }

    [Test]
    public void DeselectingLastProject_RejectsSubsequentRemoteFeedbackForPreviousProject()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var solution = new Moba.Domain.Solution { Projects = [projectA] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var settings = new UiSettings();
        settings.RestApi.IsConnectionEnabled = true;
        settings.RestApi.CurrentIpAddress = "192.168.0.50";
        settings.RestApi.Port = 5001;

        var dependencies = CreateDependencies(settings);
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(true);
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        hubClientMock.SetupGet(client => client.IsConnected).Returns(true);
        hubClientMock.SetupGet(client => client.HasActiveHost).Returns(true);
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var viewModel = CreateViewModel(
            dependencies,
            eventBus,
            runtimeHubRemoteClient: hubClientMock.Object,
            coordinator: coordinator,
            projectContext: projectContext);
        viewModel.SetMobaflowConnectionEnabledForTest(true);
        viewModel.IsRestApiReachable = true;
        viewModel.SetRuntimeHubConnected(true);
        viewModel.SetRemoteZ21Connected(true);

        var remoteSnapshotForA = new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("cam-a", "Cam A", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        };
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(remoteSnapshotForA));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam A (Connected)"));

        projectContext.SelectedProject = null;
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(remoteSnapshotForA));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Is.Empty);
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("No feedback modules active"));
        }
    }

    [Test]
    public void SelectingProjectWithReachableRemoteStreamButNoMatchingRemoteSnapshot_KeepsLocalFeedbackStatusUntilRemoteResponds()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var projectB = new Moba.Domain.Project { Name = "Layout B" };
        var solution = new Moba.Domain.Solution { Projects = [projectA, projectB] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var settings = new UiSettings();
        settings.RestApi.IsConnectionEnabled = true;
        settings.RestApi.CurrentIpAddress = "192.168.0.50";
        settings.RestApi.Port = 5001;

        var dependencies = CreateDependencies(settings);
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(true);
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        hubClientMock.SetupGet(client => client.IsConnected).Returns(true);
        hubClientMock.SetupGet(client => client.HasActiveHost).Returns(false);
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var localSnapshotForA = new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("cam-local", "Cam Local", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        };
        dependencies.MobaRuntimeMock.SetupGet(runtime => runtime.Current).Returns(localSnapshotForA);

        var viewModel = CreateViewModel(
            dependencies,
            eventBus,
            runtimeHubRemoteClient: hubClientMock.Object,
            coordinator: coordinator,
            projectContext: projectContext);
        viewModel.SetMobaflowConnectionEnabledForTest(true);
        viewModel.IsRestApiReachable = true;
        viewModel.SetRuntimeHubConnected(true);
        viewModel.SetRemoteZ21Connected(false);

        // Local snapshot arrives while REST + SignalR are reachable, before any remote snapshot for Project A exists.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(localSnapshotForA));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam Local (Connected)"));

        // Remote snapshot for another project must not suppress local status for Project A.
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectB.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("cam-b", "Cam B", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        }));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam Local (Connected)"));

        // Once a remote snapshot arrives for selected Project A, the panel switches to remote feedback status.
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("cam-remote", "Cam Remote", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        }));
        Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Cam Remote (Connected)"));
    }

    [Test]
    public async Task DeselectingLastProject_CallsDeactivateProjectAsyncOnLocalRuntime()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A", Z21 = { IpAddress = "192.168.0.10" } };
        var solution = new Moba.Domain.Solution { Projects = [projectA] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var dependencies = CreateDependencies(new UiSettings());
        dependencies.MobaRuntimeMock
            .SetupGet(runtime => runtime.Current)
            .Returns(new MobaRuntimeSnapshot { ProjectId = projectA.Id });
        dependencies.MobaRuntimeMock
            .Setup(runtime => runtime.ActivateProjectAsync(It.IsAny<Moba.Domain.Project>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var deactivated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dependencies.MobaRuntimeMock
            .Setup(runtime => runtime.DeactivateProjectAsync(It.IsAny<CancellationToken>()))
            .Callback(() => deactivated.TrySetResult())
            .Returns(Task.CompletedTask);

        var viewModel = CreateViewModel(dependencies, projectContext: projectContext);
        _ = viewModel;

        projectContext.SelectedProject = null;
        await deactivated.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        dependencies.MobaRuntimeMock.Verify(runtime => runtime.DeactivateProjectAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task DeselectingLastProject_WhenDeactivateThrows_ClearsSelectionAndReactivatesOnReselect()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A", Z21 = { IpAddress = "192.168.0.10" } };
        var solution = new Moba.Domain.Solution { Projects = [projectA] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);
        var projectVmA = projectContext.SolutionViewModel!.Projects.Single();

        var dependencies = CreateDependencies(new UiSettings());
        dependencies.MobaRuntimeMock
            .SetupGet(runtime => runtime.Current)
            .Returns(new MobaRuntimeSnapshot { ProjectId = projectA.Id });

        var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dependencies.MobaRuntimeMock
            .Setup(runtime => runtime.ActivateProjectAsync(It.IsAny<Moba.Domain.Project>(), It.IsAny<CancellationToken>()))
            .Callback(() => activated.TrySetResult())
            .Returns(Task.CompletedTask);
        dependencies.MobaRuntimeMock
            .Setup(runtime => runtime.DeactivateProjectAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Simulated counter flush failure."));

        var viewModel = CreateViewModel(dependencies, projectContext: projectContext);

        projectContext.SelectedProject = null;
        var failureReportedAt = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!(viewModel.Z21ConnectionStatus ?? string.Empty).StartsWith("Project selection failed:", StringComparison.Ordinal))
        {
            if (DateTime.UtcNow > failureReportedAt)
            {
                Assert.Fail($"Expected failure status within timeout; last status: '{viewModel.Z21ConnectionStatus}'.");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        projectContext.SelectedProject = projectVmA;
        await activated.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            dependencies.MobaRuntimeMock.Verify(
                runtime => runtime.ActivateProjectAsync(It.IsAny<Moba.Domain.Project>(), It.IsAny<CancellationToken>()),
                Times.Once);
            dependencies.MobaRuntimeMock.Verify(
                runtime => runtime.UpdateProjectAsync(It.IsAny<Moba.Domain.Project>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }

    [Test]
    public void InitialRemoteFeedbackSnapshot_ArrivingBeforeHubConnectedFlipsTrue_IsAppliedWhenHubConnects()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var solution = new Moba.Domain.Solution { Projects = [projectA] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var settings = new UiSettings();
        settings.RestApi.IsConnectionEnabled = true;
        settings.RestApi.CurrentIpAddress = "192.168.0.50";
        settings.RestApi.Port = 5001;

        var dependencies = CreateDependencies(settings);
        dependencies.PhotoUploadMock
            .Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(true);
        var hubClientMock = new Mock<IRuntimeHubRemoteClient>();
        var coordinator = new MobileRuntimeCoordinator(dependencies.MobaRuntimeMock.Object, hubClientMock.Object);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);

        var viewModel = CreateViewModel(
            dependencies,
            eventBus,
            runtimeHubRemoteClient: hubClientMock.Object,
            coordinator: coordinator,
            projectContext: projectContext);
        viewModel.SetMobaflowConnectionEnabledForTest(true);
        viewModel.IsRestApiReachable = true;
        viewModel.SetRemoteZ21Connected(false);

        // RuntimeHubRemoteClient.ConnectAsync publishes the initial snapshot before SetRuntimeHubConnected(true) runs.
        eventBus.Publish(new RemoteRuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            FeedbackSources = (FeedbackSourceStatusSnapshot[])
            [
                new FeedbackSourceStatusSnapshot("host-cam", "Host Camera", Moba.Domain.FeedbackSourceType.Camera, Moba.Domain.FeedbackSourceConnectionState.Connected)
            ]
        }));
        Assert.That(viewModel.FeedbackSources, Is.Empty);

        // Once the hub flag turns true (even with remote Z21 disconnected), the buffered initial status appears.
        hubClientMock.SetupGet(client => client.IsConnected).Returns(true);
        viewModel.SetRuntimeHubConnected(true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeedbackSources, Has.Count.EqualTo(1));
            Assert.That(viewModel.FeedbackSourcesStatusText, Is.EqualTo("Host Camera (Connected)"));
        }
    }

    [Test]
    public async Task DeselectingLastProject_WhenProjectActivatedDirectlyOutsideViewModel_StillCallsDeactivateProjectAsync()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A", Z21 = { IpAddress = "192.168.0.10" } };
        var solution = new Moba.Domain.Solution { Projects = [projectA] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);

        var dependencies = CreateDependencies(new UiSettings());
        dependencies.MobaRuntimeMock
            .SetupGet(runtime => runtime.Current)
            .Returns(MobaRuntimeSnapshot.Empty);
        var deactivated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dependencies.MobaRuntimeMock
            .Setup(runtime => runtime.DeactivateProjectAsync(It.IsAny<CancellationToken>()))
            .Callback(() => deactivated.TrySetResult())
            .Returns(Task.CompletedTask);

        var viewModel = CreateViewModel(dependencies, projectContext: projectContext);
        _ = viewModel;

        projectContext.SelectedProject = null;
        await deactivated.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        dependencies.MobaRuntimeMock.Verify(runtime => runtime.DeactivateProjectAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public void LocalCounterMetadata_IsClearedOnProjectSwitch_AndIgnoresStaleOtherProjectSnapshot()
    {
        var projectA = new Moba.Domain.Project { Name = "Layout A" };
        var projectB = new Moba.Domain.Project { Name = "Layout B" };
        var solution = new Moba.Domain.Solution { Projects = [projectA, projectB] };
        var projectContext = new MobileSolutionContext(TestViewModelServices.Default);
        projectContext.ApplySolution(solution, projectA.Name);
        var projectVmB = projectContext.SolutionViewModel!.Projects.Single(p => p.Model.Id == projectB.Id);

        var dependencies = CreateDependencies(new UiSettings());
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(dependencies, eventBus, projectContext: projectContext);
        viewModel.CountOfFeedbackPoints = 1;

        var locoA = Guid.NewGuid();
        var feedbackTimeA = DateTimeOffset.UtcNow;
        var staleSnapshotA = new MobaRuntimeSnapshot
        {
            ProjectId = projectA.Id,
            InPortCounterPersistenceError = "Project A disk warning",
            InPortCounters = (InPortCounterSnapshot[])
            [
                new InPortCounterSnapshot(1, 5, feedbackTimeA, TimeSpan.FromSeconds(12), Moba.Domain.FeedbackSourceType.Rfid, locoA)
            ]
        };

        eventBus.Publish(new RuntimeSnapshotChangedEvent(staleSnapshotA));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Statistics[0].Count, Is.EqualTo(5));
            Assert.That(viewModel.Statistics[0].LastSourceType, Is.EqualTo(Moba.Domain.FeedbackSourceType.Rfid));
            Assert.That(viewModel.Statistics[0].LastLocomotiveId, Is.EqualTo(locoA));
            Assert.That(viewModel.CounterPersistenceError, Is.EqualTo("Project A disk warning"));
        }

        // Switching to Project B immediately clears Project A's counter projection.
        projectContext.SelectedProject = projectVmB;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Statistics[0].Count, Is.Zero);
            Assert.That(viewModel.Statistics[0].LastFeedbackTime, Is.Null);
            Assert.That(viewModel.Statistics[0].LastLapTime, Is.Null);
            Assert.That(viewModel.Statistics[0].LastSourceType, Is.Null);
            Assert.That(viewModel.Statistics[0].LastLocomotiveId, Is.Null);
            Assert.That(viewModel.CounterPersistenceError, Is.Empty);
        }

        // A late local snapshot from Project A must not overwrite Project B's Statistics.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(staleSnapshotA));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Statistics[0].Count, Is.Zero);
            Assert.That(viewModel.Statistics[0].LastSourceType, Is.Null);
            Assert.That(viewModel.Statistics[0].LastLocomotiveId, Is.Null);
        }

        // Snapshot matching Project B updates Statistics cleanly.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectB.Id,
            InPortCounters = (InPortCounterSnapshot[])
            [
                new InPortCounterSnapshot(1, 2, null, null, Moba.Domain.FeedbackSourceType.Camera, null)
            ]
        }));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Statistics[0].Count, Is.EqualTo(2));
            Assert.That(viewModel.Statistics[0].LastSourceType, Is.EqualTo(Moba.Domain.FeedbackSourceType.Camera));
            Assert.That(viewModel.Statistics[0].LastLocomotiveId, Is.Null);
        }
    }

    private MauiViewModel CreateViewModel(
        TestDependencies dependencies,
        IEventBus? eventBus = null,
        IRuntimeCommandGateway? runtimeCommandGateway = null,
        IRuntimeHubRemoteClient? runtimeHubRemoteClient = null,
        IMobileRuntimeCoordinator? coordinator = null,
        MobileSolutionContext? projectContext = null)
    {
        var endpointLocator = TestEndpointLocators.Create(
            dependencies.Settings,
            dependencies.SettingsServiceMock.Object,
            dependencies.RestDiscoveryMock.Object);
        var hubClient = runtimeHubRemoteClient ?? Mock.Of<IRuntimeHubRemoteClient>();
        coordinator ??= Mock.Of<IMobileRuntimeCoordinator>();
        var context = projectContext ?? new MobileSolutionContext(TestViewModelServices.Default);
        var viewModel = new MauiViewModel(
            dependencies.MobaRuntimeMock.Object,
            dependencies.MobaRuntimeMock.Object,
            dependencies.MobaRuntimeMock.Object,
            runtimeCommandGateway ?? new LocalRuntimeCommandGateway(dependencies.MobaRuntimeMock.Object),
            dependencies.UiDispatcherMock.Object,
            dependencies.Settings,
            dependencies.SettingsServiceMock.Object,
            endpointLocator,
            TestHubSessions.Create(
                dependencies.Settings,
                endpointLocator,
                dependencies.PhotoUploadMock.Object,
                hubClient,
                dependencies.RestApiClientRegistrationMock.Object),
            new MobileRuntimeProjection(dependencies.MobaRuntimeMock.Object, context, coordinator, Mock.Of<IMobileSolutionStore>()),
            TestSolutionSynchronizers.Create(Mock.Of<ISolutionRemoteLoader>()),
            new MobilePhotoUploader(dependencies.PhotoCaptureMock.Object, dependencies.PhotoUploadMock.Object, endpointLocator),
            dependencies.NetworkNotifierMock.Object,
            NullLogger<MauiViewModel>.Instance,
            eventBus ?? new EventBus(NullLogger<EventBus>.Instance),
            hubClient,
            coordinator,
            context,
            Mock.Of<IBackgroundService>());

        _createdViewModels.Add(viewModel);
        return viewModel;
    }

    private static TestDependencies CreateDependencies(UiSettings? settings = null)
    {
        var currentSettings = settings ?? new UiSettings();
        var mobaRuntimeMock = new Mock<IMobaRuntime>();
        var uiDispatcherMock = new Mock<IUiDispatcher>();
        var settingsServiceMock = new Mock<ISettingsService>();
        var restDiscoveryMock = new Mock<IRestDiscoveryService>();
        var photoUploadMock = new Mock<IPhotoUploadService>();
        var photoCaptureMock = new Mock<IPhotoCaptureService>();
        var networkNotifierMock = new Mock<INetworkProfileChangeNotifier>();
        var restApiClientRegistrationMock = new Mock<IRestApiClientRegistration>();

        mobaRuntimeMock.SetupGet(client => client.Current).Returns(MobaRuntimeSnapshot.Empty);
        mobaRuntimeMock.Setup(client => client.StartAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        mobaRuntimeMock.Setup(client => client.SetSystemStatePollingInterval(It.IsAny<int>()));
        mobaRuntimeMock.Setup(client => client.ConnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        mobaRuntimeMock.Setup(client => client.DisconnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        mobaRuntimeMock.Setup(client => client.SetTrackPowerAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        uiDispatcherMock
            .Setup(dispatcher => dispatcher.InvokeOnUi(It.IsAny<Action>()))
            .Callback<Action>(action => action());
        uiDispatcherMock
            .Setup(dispatcher => dispatcher.InvokeOnUiLowPriority(It.IsAny<Action>()))
            .Callback<Action>(action => action());
        uiDispatcherMock
            .Setup(dispatcher => dispatcher.InvokeOnUiAsync(It.IsAny<Func<Task>>()))
            .Returns<Func<Task>>(asyncAction => asyncAction());

        settingsServiceMock.Setup(service => service.GetSettings()).Returns(currentSettings);
        settingsServiceMock.Setup(service => service.LoadSettingsAsync()).Returns(Task.CompletedTask);
        settingsServiceMock.Setup(service => service.SaveSettingsAsync(It.IsAny<UiSettings>())).Returns(Task.CompletedTask);
        settingsServiceMock.Setup(service => service.ResetToDefaultsAsync()).Returns(Task.CompletedTask);

        restDiscoveryMock
            .Setup(service => service.DiscoverServerFastAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateNoDiscoveredEndpoint());
        restDiscoveryMock
            .Setup(service => service.DiscoverServerAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateNoDiscoveredEndpoint());
        photoUploadMock.Setup(service => service.HealthCheckAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<TimeSpan?>())).ReturnsAsync(false);
        photoUploadMock
            .Setup(service => service.UploadPhotoAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>()))
            .ReturnsAsync((false, null, "not configured"));
        photoCaptureMock.Setup(service => service.CapturePhotoAsync()).ReturnsAsync((string?)null);
        restApiClientRegistrationMock.SetupGet(service => service.ClientId).Returns("test-client");
        restApiClientRegistrationMock.Setup(service => service.RegisterAsync(It.IsAny<string>(), It.IsAny<int>())).ReturnsAsync(false);

        return new TestDependencies(
            currentSettings,
            mobaRuntimeMock,
            uiDispatcherMock,
            settingsServiceMock,
            restDiscoveryMock,
            photoUploadMock,
            photoCaptureMock,
            networkNotifierMock,
            restApiClientRegistrationMock);
    }

    private static (string?, int?) CreateNoDiscoveredEndpoint() => (null, null);

    private sealed record TestDependencies(
        UiSettings Settings,
        Mock<IMobaRuntime> MobaRuntimeMock,
        Mock<IUiDispatcher> UiDispatcherMock,
        Mock<ISettingsService> SettingsServiceMock,
        Mock<IRestDiscoveryService> RestDiscoveryMock,
        Mock<IPhotoUploadService> PhotoUploadMock,
        Mock<IPhotoCaptureService> PhotoCaptureMock,
        Mock<INetworkProfileChangeNotifier> NetworkNotifierMock,
        Mock<IRestApiClientRegistration> RestApiClientRegistrationMock);
}
