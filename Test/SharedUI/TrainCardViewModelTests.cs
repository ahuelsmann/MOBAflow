// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using System.ComponentModel;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.ViewModel;
using Moba.Test.Helpers;
using Moq;

[TestFixture]
internal static class TrainCardViewModelTests
{
    private static readonly TimeZoneInfo CentralEuropeZone =
        TimeZoneInfo.CreateCustomTimeZone("CET-Fixed", TimeSpan.FromHours(2), "CET-Fixed", "CET-Fixed");

    private sealed class ControllableTimeProvider(DateTimeOffset initialLocalTime) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialLocalTime.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone => CentralEuropeZone;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private static (Mock<ISolutionSession> Session, Solution Solution, ProjectViewModel ProjectVm, TrainViewModel TrainVm) CreateStrictSession()
    {
        var loco = new Locomotive { Name = "BR 218", DigitalAddress = 21 };
        var coach = new PassengerWagon { Name = "Silberling" };
        var train = new Train
        {
            Name = "RB 42",
            Vehicles =
            [
                new Vehicle { VehicleKind = TrainVehicleKind.Locomotive, VehicleId = loco.Id },
                new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = coach.Id, IsReversed = true }
            ]
        };
        var project = new Project
        {
            Name = "Black Forest",
            Locomotives = [loco],
            PassengerWagons = [coach],
            Trains = [train]
        };
        var solution = new Solution { Projects = [project] };
        var projectVm = new ProjectViewModel(project, TestViewModelServices.Default);
        var trainVm = projectVm.Trains.Single();

        // Strict mock guarantees zero SaveAsync, TrackChanges, StartRuntimesAsync, or mutation calls.
        var session = new Mock<ISolutionSession>(MockBehavior.Strict);
        session.SetupGet(s => s.Solution).Returns(solution);
        session.SetupGet(s => s.SelectedProject).Returns(projectVm);

        return (session, solution, projectVm, trainVm);
    }

    [Test]
    public static void OpenCloseAndReopen_FreezeCopiedCardAcrossEditsAndSelectionChanges_WithoutSavingOrMutatingSource()
    {
        var (session, _, projectVm, trainVm) = CreateStrictSession();
        var printService = new Mock<ITrainCardPrintService>(MockBehavior.Strict);
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 10, 17, 21, 0, 0, TimeSpan.FromHours(2)));
        using var vm = new TrainCardViewModel(session.Object, new TrainCardBuilder(), printService.Object, clock);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsOpen, Is.False);
            Assert.That(vm.CurrentCard, Is.Null);
            Assert.That(vm.OpenCommand.CanExecute(null), Is.False);
            Assert.That(vm.OpenCommand.CanExecute(trainVm), Is.True);
            Assert.That(vm.PrintCommand.CanExecute(null), Is.False);
            Assert.That(vm.CloseCommand.CanExecute(null), Is.False);
        }

        // Absent selection does nothing.
        vm.OpenCommand.Execute(null);
        Assert.That(vm.CurrentCard, Is.Null);

        // Open card for selected train.
        vm.OpenCommand.Execute(trainVm);
        var firstCard = vm.CurrentCard;
        Assert.That(firstCard, Is.Not.Null);

        // Mutate edited source and advance clock while card is open.
        trainVm.Model.Name = "Edited While Open";
        projectVm.Model.Name = "Edited Project";
        trainVm.Model.Vehicles.Clear();
        clock.Advance(TimeSpan.FromMinutes(15));
        session.Raise(s => s.PropertyChanged += null, new PropertyChangedEventArgs(nameof(ISolutionSession.SelectedProject)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsOpen, Is.True);
            Assert.That(vm.CurrentCard, Is.SameAs(firstCard));
            Assert.That(vm.CurrentCard!.TrainName, Is.EqualTo("RB 42"));
            Assert.That(vm.CurrentCard.ProjectName, Is.EqualTo("Black Forest"));
            Assert.That(vm.CurrentCard.Positions, Has.Count.EqualTo(2));
            Assert.That(vm.FormattedCreatedAt, Is.EqualTo("2026-10-17 21:00:00 +02:00"));
        }

        // Close releases the card and retains no history.
        vm.CloseCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsOpen, Is.False);
            Assert.That(vm.CurrentCard, Is.Null);
            Assert.That(vm.PrintStatusMessage, Is.Null);
            Assert.That(vm.LastPrintStatus, Is.Null);
        }

        // Explicit reopen captures the edited empty consist and new clock time.
        vm.OpenCommand.Execute(trainVm);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.CurrentCard, Is.Not.Null.And.Not.SameAs(firstCard));
            Assert.That(vm.CurrentCard!.TrainName, Is.EqualTo("Edited While Open"));
            Assert.That(vm.IsEmptyConsist, Is.True);
            Assert.That(vm.FormattedCreatedAt, Is.EqualTo("2026-10-17 21:15:00 +02:00"));
        }
    }

    [Test]
    public static void Open_NoSelectedProjectOrStaleTrainSelection_NeverSubstitutesAnotherTrain()
    {
        var (session, solution, _, _) = CreateStrictSession();
        var otherProject = new Project { Name = "Other", Trains = [new Train { Name = "Foreign Train" }] };
        solution.Projects.Add(otherProject);
        var foreignProjectVm = new ProjectViewModel(otherProject, TestViewModelServices.Default);
        var staleTrainVm = foreignProjectVm.Trains.Single();

        var printService = new Mock<ITrainCardPrintService>(MockBehavior.Strict);
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 10, 17, 21, 0, 0, TimeSpan.FromHours(2)));
        using var vm = new TrainCardViewModel(session.Object, new TrainCardBuilder(), printService.Object, clock);

        // Stale train from another project produces an honest Unavailable card instead of substituting RB 42.
        vm.OpenCommand.Execute(staleTrainVm);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsOpen, Is.True);
            Assert.That(vm.IsSourceUnavailable, Is.True);
            Assert.That(vm.IsSourceAvailable, Is.False);
            Assert.That(vm.IsEmptyConsist, Is.False);
            Assert.That(vm.PrintCommand.CanExecute(null), Is.False);
            Assert.That(vm.CurrentCard!.Positions, Is.Empty);
        }

        vm.CloseCommand.Execute(null);

        // When no project is selected, OpenCommand is disabled.
        session.SetupGet(s => s.SelectedProject).Returns((ProjectViewModel?)null);
        session.Raise(s => s.PropertyChanged += null, new PropertyChangedEventArgs(nameof(ISolutionSession.SelectedProject)));
        Assert.That(vm.OpenCommand.CanExecute(staleTrainVm), Is.False);
    }

    [Test]
    public static async Task PrintAsync_PreventsOverlappingJobs_PassesExactSnapshotAndTime_AndSupportsExplicitRetryAfterAllStatuses()
    {
        var (session, _, _, trainVm) = CreateStrictSession();
        var tcs = new TaskCompletionSource<TrainCardPrintResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedSnapshots = new List<TrainCardSnapshot>();
        var printService = new Mock<ITrainCardPrintService>(MockBehavior.Strict);
        printService
            .Setup(p => p.PrintAsync(It.IsAny<TrainCardSnapshot>(), It.IsAny<CancellationToken>()))
            .Callback<TrainCardSnapshot, CancellationToken>((snapshot, _) => receivedSnapshots.Add(snapshot))
            .Returns(() => tcs.Task);

        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 10, 17, 21, 0, 0, TimeSpan.FromHours(2)));
        using var vm = new TrainCardViewModel(session.Object, new TrainCardBuilder(), printService.Object, clock);

        vm.OpenCommand.Execute(trainVm);
        var openedCard = vm.CurrentCard!;

        // Mutate edited model and advance clock before printing to prove Print never recaptures edited data or time.
        trainVm.Model.Name = "Changed Before Print";
        clock.Advance(TimeSpan.FromMinutes(30));

        var firstPrintTask = vm.PrintCommand.ExecuteAsync(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsPrinting, Is.True);
            Assert.That(vm.PrintCommand.CanExecute(null), Is.False);
            Assert.That(vm.OpenCommand.CanExecute(trainVm), Is.False);
            Assert.That(vm.CloseCommand.CanExecute(null), Is.False);
        }

        // Overlapping invocation while busy is ignored.
        await vm.PrintAsync().ConfigureAwait(false);
        Assert.That(receivedSnapshots, Has.Count.EqualTo(1));

        // 1. Cancelled outcome keeps same card open and re-enables Print for explicit retry.
        tcs.SetResult(new TrainCardPrintResult(TrainCardPrintStatus.Cancelled, "Print preparation was cancelled."));
        await firstPrintTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsPrinting, Is.False);
            Assert.That(vm.IsOpen, Is.True);
            Assert.That(vm.CurrentCard, Is.SameAs(openedCard));
            Assert.That(vm.LastPrintStatus, Is.EqualTo(TrainCardPrintStatus.Cancelled));
            Assert.That(vm.HasPrintStatus, Is.True);
            Assert.That(vm.PrintCommand.CanExecute(null), Is.True);
        }

        // 2. Unsupported outcome.
        printService
            .Setup(p => p.PrintAsync(openedCard, It.IsAny<CancellationToken>()))
            .Callback<TrainCardSnapshot, CancellationToken>((snapshot, _) => receivedSnapshots.Add(snapshot))
            .ReturnsAsync(new TrainCardPrintResult(TrainCardPrintStatus.Unsupported, "Printing is unsupported."));
        await vm.PrintCommand.ExecuteAsync(null).ConfigureAwait(false);
        Assert.That(vm.LastPrintStatus, Is.EqualTo(TrainCardPrintStatus.Unsupported));

        // 3. Failed outcome and thrown exception handling.
        printService
            .Setup(p => p.PrintAsync(openedCard, It.IsAny<CancellationToken>()))
            .Callback<TrainCardSnapshot, CancellationToken>((snapshot, _) => receivedSnapshots.Add(snapshot))
            .ThrowsAsync(new InvalidOperationException("Driver error"));
        await vm.PrintCommand.ExecuteAsync(null).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.LastPrintStatus, Is.EqualTo(TrainCardPrintStatus.Failed));
            Assert.That(vm.PrintStatusMessage, Does.Contain("Driver error"));
            Assert.That(vm.CurrentCard, Is.SameAs(openedCard));
        }

        // 4. Explicit retry succeeds with identical snapshot and timestamp.
        printService
            .Setup(p => p.PrintAsync(openedCard, It.IsAny<CancellationToken>()))
            .Callback<TrainCardSnapshot, CancellationToken>((snapshot, _) => receivedSnapshots.Add(snapshot))
            .ReturnsAsync(new TrainCardPrintResult(TrainCardPrintStatus.Completed, "Submitted to spooler.", UsedRequestedA5Portrait: true));
        await vm.PrintCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.LastPrintStatus, Is.EqualTo(TrainCardPrintStatus.Completed));
            Assert.That(receivedSnapshots, Has.Count.EqualTo(4));
            Assert.That(receivedSnapshots.All(s => ReferenceEquals(s, openedCard)), Is.True);
            Assert.That(receivedSnapshots.All(s => s.CreatedAt == openedCard.CreatedAt), Is.True);
        }

        // 5. Unexpected host exception (e.g. UnauthorizedAccessException) is caught and reported honestly.
        printService
            .Setup(p => p.PrintAsync(openedCard, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new UnauthorizedAccessException("Spooler denied"));
        await vm.PrintCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.LastPrintStatus, Is.EqualTo(TrainCardPrintStatus.Failed));
            Assert.That(vm.PrintStatusMessage, Does.Contain("Spooler denied"));
            Assert.That(vm.CurrentCard, Is.SameAs(openedCard));
        }
    }

    [Test]
    public static async Task Dispose_CancelsInFlightPrint_AvoidsPostDisposeStatusUpdates_AndBlocksCommands()
    {
        var (session, _, _, trainVm) = CreateStrictSession();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var printService = new Mock<ITrainCardPrintService>(MockBehavior.Strict);
        printService
            .Setup(p => p.PrintAsync(It.IsAny<TrainCardSnapshot>(), It.IsAny<CancellationToken>()))
            .Returns<TrainCardSnapshot, CancellationToken>(async (_, token) =>
            {
                started.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    cancelledObserved.SetResult();
                    throw;
                }

                return new TrainCardPrintResult(TrainCardPrintStatus.Cancelled, "Cancelled");
            });

        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 10, 17, 21, 0, 0, TimeSpan.FromHours(2)));
        var vm = new TrainCardViewModel(session.Object, new TrainCardBuilder(), printService.Object, clock);
        vm.OpenCommand.Execute(trainVm);

        var printTask = vm.PrintCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var postDisposeChanges = new List<string?>();
        vm.Dispose();
        vm.PropertyChanged += (_, args) => postDisposeChanges.Add(args.PropertyName);

        await cancelledObserved.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await printTask.ConfigureAwait(false);

        // Session events after Dispose do not trigger notifications or re-enable commands.
        session.Raise(s => s.PropertyChanged += null, new PropertyChangedEventArgs(nameof(ISolutionSession.SelectedProject)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(postDisposeChanges, Is.Empty);
            Assert.That(vm.IsOpen, Is.False);
            Assert.That(vm.IsPrinting, Is.False);
            Assert.That(vm.LastPrintStatus, Is.Null);
            Assert.That(vm.PrintStatusMessage, Is.Null);
            Assert.That(vm.OpenCommand.CanExecute(trainVm), Is.False);
            Assert.That(vm.PrintCommand.CanExecute(null), Is.False);
            Assert.That(vm.CloseCommand.CanExecute(null), Is.False);
        }
    }
}
