// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Simulation;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Speech.Base;
using Moba.Test.Helpers;
using Moq;

/// <summary>
/// The Developer section switches the simulated Z21 for the next start and says when a restart is needed (#476).
/// </summary>
[TestFixture]
internal static class SettingsPageViewModelDeveloperTests
{
    [Test]
    public static void TurningTheSimulatorOn_SavesTheSetting_AndAsksForARestart_UntilItIsTurnedBack()
    {
        var (viewModel, settings, persistence) = Create(Z21TransportMode.Off);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        viewModel.Z21SimulatorEnabled = true;
        var pendingAfterOn = viewModel.IsZ21SimulatorRestartPending;
        viewModel.Z21SimulatorEnabled = true;
        viewModel.Z21SimulatorEnabled = false;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pendingAfterOn, Is.True);
            Assert.That(viewModel.IsZ21SimulatorRestartPending, Is.False);
            Assert.That(settings.Z21.Simulator.Enabled, Is.False);
            Assert.That(changes.Count(name => name == nameof(SettingsPageViewModel.Z21SimulatorEnabled)), Is.EqualTo(2));
            Assert.That(changes, Does.Contain(nameof(SettingsPageViewModel.IsZ21SimulatorRestartPending)));
            Assert.That(SettingsPageViewModel.Z21SimulatorRestartText, Is.EqualTo("Restart MOBAflow to apply this change."));
        }

        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Exactly(2));
    }

    [TestCase(Z21TransportMode.Off, "This run: simulator off. MOBAflow uses only real Z21 command stations.")]
    [TestCase(Z21TransportMode.SimulatorEnabled,
        "This run: the simulated Z21 (192.0.2.21) is available next to real Z21 command stations.")]
    [TestCase(Z21TransportMode.SimulatorOnly,
        "This run: simulator-only mode (--z21-simulator-only). Real Z21 command stations are blocked, and this setting has no effect while MOBAflow starts with that switch.")]
    public static void TheSectionSaysWhichZ21TransportThisRunUses(Z21TransportMode mode, string expected)
    {
        var (viewModel, _, _) = Create(mode);

        Assert.That(viewModel.Z21SimulatorRunningText, Is.EqualTo(expected));
    }

    [Test]
    public static void InSimulatorOnlyMode_ChangingTheSettingAsksForNoRestart()
    {
        var (viewModel, _, _) = Create(Z21TransportMode.SimulatorOnly);

        viewModel.Z21SimulatorEnabled = true;
        var pendingWhenOn = viewModel.IsZ21SimulatorRestartPending;
        viewModel.Z21SimulatorEnabled = false;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pendingWhenOn, Is.False);
            Assert.That(viewModel.IsZ21SimulatorRestartPending, Is.False);
        }
    }

    [Test]
    public static void WithoutAKnownTransportPolicy_TheSectionClaimsNothing()
    {
        var (viewModel, _, _) = Create(mode: null);

        viewModel.Z21SimulatorEnabled = true;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsZ21SimulatorRestartPending, Is.True, "Without a known run, every change needs a restart.");
            Assert.That(viewModel.Z21SimulatorRunningText, Is.Empty);
        }
    }

    [Test]
    public static async Task ResetToDefaults_RefreshesTheSimulatorSetting()
    {
        var (viewModel, settings, persistence) = Create(Z21TransportMode.Off);
        viewModel.Z21SimulatorEnabled = true;
        persistence.Setup(service => service.ResetToDefaultsAsync())
            .Callback(() => settings.Z21.Simulator.Enabled = false)
            .Returns(Task.CompletedTask);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Z21SimulatorEnabled, Is.False);
            Assert.That(changes, Does.Contain(nameof(SettingsPageViewModel.Z21SimulatorEnabled)));
            Assert.That(changes, Does.Contain(nameof(SettingsPageViewModel.IsZ21SimulatorRestartPending)));
        }
    }

    private static (SettingsPageViewModel ViewModel, UiSettings Settings, Mock<ISettingsService> Persistence) Create(
        Z21TransportMode? mode)
    {
        var settings = new UiSettings();
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(settings)).Returns(Task.CompletedTask);
        var viewModel = new SettingsPageViewModel(settings, persistence.Object, TestLayouts.Create(persistence.Object),
            ImmediateUiDispatcher.Instance, NullLogger<SettingsPageViewModel>.Instance, TestSettingsPages.NoFeatureToggles(),
            new NullSpeechOutput())
        {
            ActiveZ21TransportPolicy = mode is { } known ? new Z21TransportPolicy(known) : null
        };
        return (viewModel, settings, persistence);
    }
}
