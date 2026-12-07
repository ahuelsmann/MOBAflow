#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.MOBAflow;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Service.AutomationTestbench;
using Moba.MOBAflow.Service;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Interface;

[TestFixture]
internal static class AutomationTestbenchNavigationTests
{
    [Test]
    public static async Task NavigateToPageAsync_And_GoBackAsync_AwaitGuardBeforeMutatingHistoryOrContent()
    {
        var guard = new ControllableNavigationGuard { RequiresDrainBeforeTransition = true };
        var service = CreateNavigationService(guard, out var frameHost);
        var navigatedCount = 0;
        service.Navigated += (_, _) => navigatedCount++;

        // Unknown or disabled tags fail before invoking the guard.
        await Assert.ThrowsAsync<ArgumentException>(() => service.NavigateToPageAsync("missing-page")).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.NavigateToPageAsync("disabled-page")).ConfigureAwait(false);
        Assert.That(guard.InvocationCount, Is.Zero);

        // Initial navigation to Page A succeeds cleanly once gate opens.
        var initialGate = guard.PrepareDelayedDrain();
        var initialTask = service.NavigateToPageAsync("page-a");
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialTask.IsCompleted, Is.False);
            Assert.That(service.CurrentPageTag, Is.Null);
            Assert.That(frameHost.Content, Is.Null);
            Assert.That(service.CanGoBack, Is.False);
            Assert.That(navigatedCount, Is.Zero);
        }

        initialGate.SetResult(true);
        await initialTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-a"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageA>());
            Assert.That(service.CanGoBack, Is.False);
            Assert.That(navigatedCount, Is.EqualTo(1));
        }

        // Navigate to Page B with delayed drain: history and content stay untouched until drain completes.
        var navGate = guard.PrepareDelayedDrain();
        var navTask = service.NavigateToPageAsync("page-b");
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(navTask.IsCompleted, Is.False);
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-a"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageA>());
            Assert.That(service.CanGoBack, Is.False);
            Assert.That(navigatedCount, Is.EqualTo(1));
        }

        navGate.SetResult(true);
        await navTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-b"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageB>());
            Assert.That(service.CanGoBack, Is.True);
            Assert.That(navigatedCount, Is.EqualTo(2));
        }

        // Failed drain during NavigateToPageAsync keeps CurrentPageTag, Frame.Content, and history intact.
        guard.NextAccepted = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.NavigateToPageAsync("page-c")).ConfigureAwait(false);
        var boolNavResult = await service.NavigateToAsync("page-c").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(boolNavResult, Is.False);
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-b"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageB>());
            Assert.That(service.CanGoBack, Is.True);
            Assert.That(navigatedCount, Is.EqualTo(2));
        }

        // Failed drain during GoBackAsync must NOT pop history or replace Frame.Content.
        var backFailed = await service.GoBackAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(backFailed, Is.False);
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-b"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageB>());
            Assert.That(service.CanGoBack, Is.True);
        }

        // Delayed GoBackAsync keeps history unpopped and content unchanged until drain completes.
        guard.NextAccepted = true;
        var backGate = guard.PrepareDelayedDrain();
        var backTask = service.GoBackAsync();
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(backTask.IsCompleted, Is.False);
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-b"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageB>());
            Assert.That(service.CanGoBack, Is.True);
        }

        backGate.SetResult(true);
        var backSucceeded = await backTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(backSucceeded, Is.True);
            Assert.That(service.CurrentPageTag, Is.EqualTo("page-a"));
            Assert.That(frameHost.Content, Is.TypeOf<StubPageA>());
            Assert.That(service.CanGoBack, Is.False);
            Assert.That(navigatedCount, Is.EqualTo(3));
        }
    }

    private static NavigationService CreateNavigationService(
        IAutomationTestbenchRunGuard guard,
        out FakeFrameHost frameHost)
    {
        var services = new ServiceCollection();
        services.AddTransient(_ => new StubPageA());
        services.AddTransient(_ => new StubPageB());
        services.AddTransient(_ => new StubPageC());
        var provider = services.BuildServiceProvider();

        var settings = new UiSettings();
        settings.FeatureToggles.Pages[FeatureTogglePages.Monitor] = new FeatureTogglePageSettings { IsAvailable = false };

        var pages = new List<PageMetadata>
        {
            new("page-a", "Page A", "\uE80F", typeof(StubPageA), NavigationCategory.Core, 10, null, null, false),
            new("page-b", "Page B", "\uE9D9", typeof(StubPageB), NavigationCategory.Monitoring, 20, null, null, false),
            new("page-c", "Page C", "\uE8B7", typeof(StubPageC), NavigationCategory.Solution, 30, null, null, false),
            new("disabled-page", "Disabled", "\uE7F4", typeof(StubPageC), NavigationCategory.Monitoring, 40, FeatureTogglePages.Monitor, null, false)
        };

        var navigation = new NavigationService(
            provider,
            pages,
            settings,
            NullLogger<NavigationService>.Instance,
            guard);
        frameHost = new FakeFrameHost();
        navigation.InitializeHost(frameHost);
        return navigation;
    }

    private sealed class StubPageA;

    private sealed class StubPageB;

    private sealed class StubPageC;

    private sealed class FakeFrameHost : INavigationFrameHost
    {
        public object? Content { get; set; }
    }

    private sealed class ControllableNavigationGuard : IAutomationTestbenchRunGuard
    {
        private TaskCompletionSource<bool>? _gate;
        private TaskCompletionSource<bool>? _invoked;

        public bool RequiresDrainBeforeTransition { get; set; }

        public bool NextAccepted { get; set; } = true;

        public AutomationControlResult? LastDrainFailure { get; private set; }

        public int InvocationCount { get; private set; }

        public event EventHandler<AutomationTestbenchDrainFailedEventArgs>? DrainFailed;

        public TaskCompletionSource<bool> PrepareDelayedDrain()
        {
            _invoked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _gate;
        }

        public Task WaitUntilInvokedAsync() =>
            _invoked?.Task ?? Task.CompletedTask;

        public async Task<AutomationControlResult> EnsureDrainedAsync(CancellationToken cancellationToken = default)
        {
            using var transition = await BeginTransitionAsync(cancellationToken).ConfigureAwait(false);
            return transition.ControlResult;
        }

        public async Task<AutomationTransitionDrainResult> BeginTransitionAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InvocationCount++;
            _invoked?.TrySetResult(true);

            var accepted = _gate is { } gate
                ? await gate.Task.ConfigureAwait(false)
                : NextAccepted;
            _gate = null;

            if (!accepted)
            {
                var failed = new AutomationControlResult
                {
                    Accepted = false,
                    State = AutomationRunnerState.TestbenchError,
                    ControlErrorCode = "testbench.drain_failed",
                    ControlErrorMessage = "Navigation drain failed."
                };
                LastDrainFailure = failed;
                DrainFailed?.Invoke(this, new AutomationTestbenchDrainFailedEventArgs(failed));
                return new AutomationTransitionDrainResult(failed);
            }

            RequiresDrainBeforeTransition = false;
            LastDrainFailure = null;
            return new AutomationTransitionDrainResult(
                new AutomationControlResult
                {
                    Accepted = true,
                    State = AutomationRunnerState.Cancelled
                });
        }
    }
}
#endif
