// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.Speech.Base;
using Moba.Test.Helpers;
using Moq;
using System.Diagnostics.CodeAnalysis;

[TestFixture]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "NUnit creates this fixture through reflection.")]
internal sealed class SettingsPageViewModelTests
{
    private static readonly string[] ExpectedLanguages = ["de_DE", "en_US"];
    private static readonly string[] ExpectedVoices = ["en_US-test-low"];
    private static readonly string[] ExpectedAllProviderIds = ["system-speech", "piper", "azure"];
    private static readonly string[] ExpectedFallbackProviderIds = [string.Empty, "system-speech", "piper"];
    private static readonly string[] ExpectedAzureProviderVoices = ["de-DE-KatjaNeural"];

    [Test]
    public void SettingChangesPreserveNormalizationAndDoNotSaveUnchangedValues()
    {
        var (viewModel, settings, persistence, _) = Create();
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        viewModel.DisplayIpAddress = "  192.0.2.10  ";
        viewModel.DisplayIpAddress = "192.0.2.10";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.Display.Esp32IpAddress, Is.EqualTo("192.0.2.10"));
            Assert.That(notifications, Has.Count.EqualTo(1));
            Assert.That(notifications.Single(), Is.EqualTo(nameof(SettingsPageViewModel.DisplayIpAddress)));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public void SentenceSilencePreservesToleranceAndClamping()
    {
        var (viewModel, settings, persistence, _) = Create();
        viewModel.PiperSentenceSilenceSeconds = 1.5;
        viewModel.PiperSentenceSilenceSeconds = 1.50001;
        viewModel.PiperSentenceSilenceSeconds = 5;
        viewModel.PiperSentenceSilenceSeconds = 3;

        Assert.That(settings.Speech.Piper.SentenceSilenceSeconds, Is.EqualTo(2));
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Exactly(2));
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void SignalPolarityChangesOnlyTheChosenOffsetAndNotifiesAndSavesOnce(int offset)
    {
        var (viewModel, settings, persistence, _) = Create();
        var before = GetPolarities(settings);
        var expected = (bool[])before.Clone();
        expected[offset] = !before[offset];
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        Action<bool> update = offset switch
        {
            0 => value => viewModel.InvertPolarityOffset0Setting = value,
            1 => value => viewModel.InvertPolarityOffset1Setting = value,
            2 => value => viewModel.InvertPolarityOffset2Setting = value,
            _ => value => viewModel.InvertPolarityOffset3Setting = value
        };

        update(expected[offset]);
        update(expected[offset]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(GetPolarities(settings), Is.EqualTo(expected));
            Assert.That(notifications, Has.Count.EqualTo(1));
            Assert.That(notifications.Single(), Is.EqualTo($"InvertPolarityOffset{offset}Setting"));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    private static bool[] GetPolarities(UiSettings settings) =>
    [
        settings.SignalBox.InvertPolarityOffset0,
        settings.SignalBox.InvertPolarityOffset1,
        settings.SignalBox.InvertPolarityOffset2,
        settings.SignalBox.InvertPolarityOffset3
    ];

    [Test]
    public void FeedbackCountNotifiesOnlyForActualValidChanges()
    {
        var (viewModel, settings, persistence, _) = Create();
        settings.Counter.CountOfFeedbackPoints = 7;
        var changes = 0;
        viewModel.FeedbackPointCountChanged += (_, _) => changes++;
        viewModel.CountOfFeedbackPoints = double.NaN;
        viewModel.CountOfFeedbackPoints = -1;
        viewModel.CountOfFeedbackPoints = SettingsPageViewModel.MaxFeedbackPoints + 1;
        viewModel.CountOfFeedbackPoints = 7;
        viewModel.CountOfFeedbackPoints = 3;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(3));
            Assert.That(changes, Is.EqualTo(1));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public async Task TryUpdateFeedbackPointCountAsync_UsesConfirmationDialogForReductionsAcrossEditors()
    {
        var dialogService = new Mock<IDialogService>();
        dialogService
            .Setup(service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .ReturnsAsync(false);

        var (viewModel, settings, persistence, _) = Create(dialogService: dialogService.Object);
        settings.Counter.CountOfFeedbackPoints = 5;

        var declined = await viewModel.TryUpdateFeedbackPointCountAsync(2).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(declined, Is.False);
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(5));
        }

        var increased = await viewModel.TryUpdateFeedbackPointCountAsync(8).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(increased, Is.True);
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(8));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public async Task TryUpdateFeedbackPointCountAsync_AbortsPreResetConfirmationWhenResetRuns()
    {
        var dialogTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogService = new Mock<IDialogService>();
        dialogService
            .Setup(service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .Returns(dialogTcs.Task);

        var (viewModel, settings, persistence, _) = Create(dialogService: dialogService.Object);
        settings.Counter.CountOfFeedbackPoints = 5;
        persistence.Setup(service => service.ResetToDefaultsAsync())
            .Callback(() => settings.Counter.CountOfFeedbackPoints = new UiSettings().Counter.CountOfFeedbackPoints)
            .Returns(Task.CompletedTask);
        var resettingCount = 0;
        viewModel.SettingsResetting += (_, _) => resettingCount++;

        var pendingEdit = viewModel.TryUpdateFeedbackPointCountAsync(2);
        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null).ConfigureAwait(false);
        dialogTcs.SetResult(true);
        var applied = await pendingEdit.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resettingCount, Is.EqualTo(1));
            Assert.That(applied, Is.False);
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(new UiSettings().Counter.CountOfFeedbackPoints));
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);
    }

    [Test]
    public async Task TryUpdateFeedbackPointCountAsync_AbortsStaleConfirmationWhenCountChangesWhilePending()
    {
        var dialogTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogService = new Mock<IDialogService>();
        dialogService
            .Setup(service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .Returns(dialogTcs.Task);

        var (viewModel, settings, persistence, _) = Create(dialogService: dialogService.Object);
        settings.Counter.CountOfFeedbackPoints = 7;

        var pendingEdit = viewModel.TryUpdateFeedbackPointCountAsync(5);
        viewModel.CountOfFeedbackPoints = 9;
        dialogTcs.SetResult(true);
        var applied = await pendingEdit.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(applied, Is.False);
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(9));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public void SpeechAndThemeChangesNotifySharedConsumersAndPersistOnce()
    {
        var (viewModel, settings, persistence, _) = Create();
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        viewModel.SelectedSpeechProviderId = "piper";
        viewModel.SelectedSpeechProviderId = "piper";
        viewModel.IsDarkMode = false;
        viewModel.IsDarkMode = false;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsPiperSpeechProviderSelected, Is.True);
            Assert.That(settings.Application.IsDarkMode, Is.False);
            Assert.That(notifications, Does.Contain(nameof(SettingsPageViewModel.IsPiperSpeechProviderSelected)));
            Assert.That(notifications.Count(name => name == nameof(SettingsPageViewModel.IsDarkMode)), Is.EqualTo(1));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Exactly(2));
    }

    [Test]
    public void FeatureToggleUsesRegisteredMetadataAndUpdatesAvailabilityWithoutExtraSaves()
    {
        var provider = new Mock<IFeatureTogglePageProvider>();
        provider.Setup(candidate => candidate.GetToggleablePages())
            .Returns((FeatureTogglePageInfo[])[new FeatureTogglePageInfo("Monitor", FeatureTogglePages.Monitor, "Preview")]);
        var (viewModel, settings, persistence, _) = Create(provider: provider.Object);
        var toggle = viewModel.FeatureToggleItems.Single();
        toggle.IsChecked = false;
        toggle.IsChecked = false;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(toggle.CheckBoxContent, Is.EqualTo("Monitor (Preview)"));
            Assert.That(FeatureToggleRegistry.GetPageAvailabilityOrDefault(settings.FeatureToggles, FeatureTogglePages.Monitor), Is.False);
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public void OverviewIsExcludedFromFeatureToggleItemsAndCannotBeDisabled()
    {
        var settings = new UiSettings();
        settings.FeatureToggles.Pages[FeatureTogglePages.Overview] = new FeatureTogglePageSettings { IsAvailable = false };
        var provider = new Mock<IFeatureTogglePageProvider>();
        provider.Setup(candidate => candidate.GetToggleablePages())
            .Returns((FeatureTogglePageInfo[])[
                new FeatureTogglePageInfo("Overview", FeatureTogglePages.Overview, null),
                new FeatureTogglePageInfo("Monitor", FeatureTogglePages.Monitor, "Preview")
            ]);
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(settings)).Returns(Task.CompletedTask);
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(candidate => candidate.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        var viewModel = new SettingsPageViewModel(
            settings,
            persistence.Object,
            TestLayouts.Create(persistence.Object),
            dispatcher.Object,
            NullLogger<SettingsPageViewModel>.Instance,
            provider.Object,
            new NullSpeechOutput(),
            new NullDialogService());
        var toggleEvents = 0;
        viewModel.FeatureTogglesChanged += (_, _) => toggleEvents++;

        viewModel.SetFeatureToggleValue(FeatureTogglePages.Overview, false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.FeatureToggleItems.Select(item => item.FeatureToggleKey), Is.EqualTo((string[])[FeatureTogglePages.Monitor]));
            Assert.That(settings.FeatureToggles.Pages[FeatureTogglePages.Overview].IsAvailable, Is.True);
            Assert.That(FeatureToggleRegistry.GetPageAvailabilityOrDefault(settings.FeatureToggles, FeatureTogglePages.Overview), Is.True);
            Assert.That(toggleEvents, Is.Zero);
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);
    }

    [Test]
    public void FeatureToggleChangeRaisesFeatureTogglesChangedOnlyWhenAvailabilityChanges()
    {
        var provider = new Mock<IFeatureTogglePageProvider>();
        provider.Setup(candidate => candidate.GetToggleablePages())
            .Returns((FeatureTogglePageInfo[])[new FeatureTogglePageInfo("Monitor", FeatureTogglePages.Monitor, "Preview")]);
        var (viewModel, _, _, _) = Create(provider: provider.Object);
        var toggleEvents = 0;
        viewModel.FeatureTogglesChanged += (_, _) => toggleEvents++;
        var toggle = viewModel.FeatureToggleItems.Single();

        toggle.IsChecked = false;
        toggle.IsChecked = false;
        toggle.IsChecked = true;

        Assert.That(toggleEvents, Is.EqualTo(2));
    }

    [Test]
    public async Task SpeechTestSpeaksUserTextThroughSpeechOutput()
    {
        string? spokenText = null;
        var speech = new Mock<ISpeechOutput>();
        speech.Setup(output => output.SpeakAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((message, _) => spokenText = message)
            .ReturnsAsync(SpeechResult.Success([]));
        var (viewModel, _, _, _) = Create(speech: speech.Object);
        viewModel.SpeechTestMessage = "Gleis zwei";
        await viewModel.TestSpeechCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(spokenText, Is.EqualTo("Gleis zwei"));
            Assert.That(viewModel.ShowSuccessMessage, Is.True);
            Assert.That(viewModel.ShowErrorMessage, Is.False);
        }
    }

    [Test]
    public async Task SpeechTestFailureReportsErrorThroughUiDispatcher()
    {
        var speech = new Mock<ISpeechOutput>();
        speech.Setup(output => output.SpeakAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SpeechResult.Failure(SpeechFailureKind.Unavailable, "speech unavailable"));
        var (viewModel, _, _, dispatcher) = Create(speech: speech.Object);
        await viewModel.TestSpeechCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.ErrorMessage, Is.EqualTo("speech unavailable"));
            Assert.That(viewModel.ShowErrorMessage, Is.True);
        }
        dispatcher.Verify(candidate => candidate.InvokeOnUi(It.IsAny<Action>()), Times.Exactly(2));
    }

    [Test]
    public async Task SpeechTestExceptionReportsErrorThroughUiDispatcher()
    {
        var speech = new Mock<ISpeechOutput>();
        speech.Setup(output => output.SpeakAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("audio device lost"));
        var (viewModel, _, _, dispatcher) = Create(speech: speech.Object);
        await viewModel.TestSpeechCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.ErrorMessage, Is.EqualTo("audio device lost"));
            Assert.That(viewModel.ShowErrorMessage, Is.True);
            Assert.That(viewModel.ShowSuccessMessage, Is.False);
        }
        dispatcher.Verify(candidate => candidate.InvokeOnUi(It.IsAny<Action>()), Times.Exactly(2));
    }

    [Test]
    public async Task ResetDefaultsFailureKeepsErrorVisible()
    {
        var (viewModel, _, persistence, _) = Create();
        persistence.Setup(service => service.ResetToDefaultsAsync())
            .Returns(Task.FromException(new InvalidOperationException("write failed")));
        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.ShowErrorMessage, Is.True);
            Assert.That(viewModel.ErrorMessage, Is.EqualTo("write failed"));
            Assert.That(viewModel.ShowSuccessMessage, Is.False);
        }
    }

    [Test]
    public async Task ResetLayoutsPreservesTabVisibilityAndResetsOnlyLayoutData()
    {
        var (viewModel, settings, persistence, _) = Create();
        var visibility = settings.Layout.TabVisibility;
        settings.Layout.ColumnWidths["JourneysMainColumnStarValue"] = 4;
        viewModel.DisplayIpAddress = "192.0.2.10";
        await viewModel.ResetLayoutsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.Layout.TabVisibility, Is.SameAs(visibility));
            Assert.That(settings.Layout.ColumnWidths, Is.Empty);
            Assert.That(settings.Display.Esp32IpAddress, Is.EqualTo("192.0.2.10"));
            Assert.That(viewModel.IsLayoutResetSuccessful, Is.True);
            Assert.That(viewModel.LayoutResetTitle, Is.EqualTo("Layouts reset"));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Exactly(2));
    }

    [Test]
    public async Task ResetLayoutsReloadsObservableColumnWidthsToDefaultsImmediately()
    {
        var (viewModel, settings, persistence, _, layout) = CreateWithLayout();
        settings.Layout.ColumnWidths["JourneysPage:0"] = 390;
        settings.Layout.ColumnWidths["LocomotivesPage:2"] = 430;
        settings.Layout.LocomotivesPage.ListColumnWidth = 360;
        layout.ColumnWidths.LoadFrom(settings.Layout);
        layout.ColumnWidths.SetColumnWidth("GoodsWagonPage", 0, 410);
        layout.ColumnWidths.SetColumnWidth("SignalBoxPage", 1, 175);

        await viewModel.ResetLayoutsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsLayoutResetSuccessful, Is.True);
            Assert.That(settings.Layout.ColumnWidths, Is.Empty);
            Assert.That(settings.Layout.LocomotivesPage.ListColumnWidth, Is.EqualTo(250));
            Assert.That(layout.ColumnWidths.GetColumnWidth("JourneysPage", 0), Is.EqualTo(250));
            Assert.That(layout.ColumnWidths.GetColumnWidth("LocomotivesPage", 0), Is.EqualTo(250));
            Assert.That(layout.ColumnWidths.GetColumnWidth("LocomotivesPage", 2), Is.Zero);
            Assert.That(layout.ColumnWidths.GetColumnWidth("GoodsWagonPage", 0), Is.EqualTo(250));
            Assert.That(layout.ColumnWidths.GetColumnWidth("SignalBoxPage", 1), Is.Zero);
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public async Task ResetLayoutsFailurePreservesExistingErrorMessage()
    {
        var (viewModel, settings, persistence, _) = Create();
        persistence.Setup(service => service.SaveSettingsAsync(settings))
            .Returns(Task.FromException(new InvalidOperationException("layout write failed")));
        await viewModel.ResetLayoutsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsLayoutResetSuccessful, Is.False);
            Assert.That(viewModel.LayoutResetTitle, Is.EqualTo("Layout reset failed"));
            Assert.That(viewModel.LayoutResetMessage, Is.EqualTo("layout write failed"));
        }
    }

    [Test]
    public async Task ResetDefaultsRefreshesBindingsAndFeatureItemsAfterPersistence()
    {
        var provider = new Mock<IFeatureTogglePageProvider>();
        provider.Setup(candidate => candidate.GetToggleablePages())
            .Returns((FeatureTogglePageInfo[])[new FeatureTogglePageInfo("Monitor", FeatureTogglePages.Monitor, "Preview")]);
        var (viewModel, settings, persistence, _) = Create(provider: provider.Object);
        viewModel.DisplayPort = 12345;
        viewModel.FeatureToggleItems.Single().IsChecked = false;
        var toggleEvents = 0;
        viewModel.FeatureTogglesChanged += (_, _) => toggleEvents++;
        var notifications = new List<string?>();
        viewModel.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        persistence.Invocations.Clear();
        persistence.Setup(service => service.ResetToDefaultsAsync()).Returns(async () =>
        {
            await Task.Yield();
            settings.Display.Port = new UiSettings().Display.Port;
            settings.FeatureToggles.Pages.Clear();
        });

        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.DisplayPort, Is.EqualTo(new UiSettings().Display.Port));
            Assert.That(viewModel.FeatureToggleItems.Single().IsChecked, Is.True);
            Assert.That(toggleEvents, Is.EqualTo(1));
            Assert.That(viewModel.ShowSuccessMessage, Is.False);
            Assert.That(viewModel.ShowErrorMessage, Is.False);
            Assert.That(notifications, Does.Contain(nameof(SettingsPageViewModel.DisplayPort)));
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);
    }

    [Test]
    public async Task ResetDefaults_RaisesFeedbackPointCountChangedWithoutExtraSaveWhenCountChanges()
    {
        var (viewModel, settings, persistence, _) = Create();
        viewModel.CountOfFeedbackPoints = 4;
        persistence.Invocations.Clear();
        var countChangedEvents = 0;
        viewModel.FeedbackPointCountChanged += (_, _) => countChangedEvents++;
        persistence.Setup(service => service.ResetToDefaultsAsync())
            .Callback(() => settings.Counter.CountOfFeedbackPoints = new UiSettings().Counter.CountOfFeedbackPoints)
            .Returns(Task.CompletedTask);

        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.CountOfFeedbackPoints, Is.EqualTo(new UiSettings().Counter.CountOfFeedbackPoints));
            Assert.That(countChangedEvents, Is.EqualTo(1));
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);
    }

    [Test]
    public async Task ResetDefaultsDoesNotRaiseFeatureTogglesChangedWhenAlreadyAtDefaults()
    {
        var provider = new Mock<IFeatureTogglePageProvider>();
        provider.Setup(candidate => candidate.GetToggleablePages())
            .Returns((FeatureTogglePageInfo[])[new FeatureTogglePageInfo("Monitor", FeatureTogglePages.Monitor, "Preview")]);
        var (viewModel, _, persistence, _) = Create(provider: provider.Object);
        var toggleEvents = 0;
        viewModel.FeatureTogglesChanged += (_, _) => toggleEvents++;
        var resetEvents = 0;
        viewModel.SettingsResetToDefaults += (_, _) => resetEvents++;
        persistence.Setup(service => service.ResetToDefaultsAsync()).Returns(Task.CompletedTask);

        await viewModel.ResetToDefaultsCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(toggleEvents, Is.Zero);
            Assert.That(resetEvents, Is.EqualTo(1));
        }
    }

    [Test]
    public void PiperVoiceSelectionPreservesLanguageFilteringModelAndOptionalConfig()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"rf24-voices-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            var germanModel = System.IO.Path.Combine(directory, "de_DE-test-medium.onnx");
            var englishModel = System.IO.Path.Combine(directory, "en_US-test-low.onnx");
            System.IO.File.WriteAllText(germanModel, string.Empty);
            System.IO.File.WriteAllText(germanModel + ".json", "{}");
            System.IO.File.WriteAllText(englishModel, string.Empty);
            var (viewModel, settings, _, _) = Create();
            viewModel.PiperModelPath = germanModel;
            viewModel.SelectedPiperLanguage = "en_US";
            viewModel.SelectedPiperVoiceName = "en_US-test-low";

            using (Assert.EnterMultipleScope())
            {
                Assert.That(viewModel.AvailablePiperLanguages, Is.EquivalentTo(ExpectedLanguages));
                Assert.That(viewModel.AvailablePiperVoices, Is.EqualTo(ExpectedVoices));
                Assert.That(settings.Speech.Piper.ModelPath, Is.EqualTo(englishModel));
                Assert.That(settings.Speech.Piper.ConfigPath, Is.Empty);
                Assert.That(viewModel.VoiceName, Is.EqualTo("en_US-test-low"));
            }
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void SpeechProviders_AreListedFromRegisteredProvidersAndFallbacksAreLocalOnly()
    {
        var (viewModel, _, _, _) = Create(speechProviders: Providers());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.AvailableSpeechProviders.Select(option => option.Id),
                Is.EqualTo(ExpectedAllProviderIds));
            Assert.That(viewModel.AvailableFallbackProviders.Select(option => option.Id),
                Is.EqualTo(ExpectedFallbackProviderIds));
            Assert.That(viewModel.AvailableFallbackProviders[0].DisplayName, Is.EqualTo("None"));
        }
    }

    [Test]
    public void SpeechProviders_FallBackToBuiltInEntriesWithoutRegisteredProviders()
    {
        var (viewModel, _, _, _) = Create();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.AvailableSpeechProviders.Select(option => option.Id),
                Is.EqualTo(ExpectedAllProviderIds));
            Assert.That(viewModel.AvailableFallbackProviders.Select(option => option.Id),
                Is.EqualTo(ExpectedFallbackProviderIds));
            Assert.That(viewModel.SupportsSpeechRate, Is.True);
            Assert.That(viewModel.SupportsSpeechVolume, Is.True);
            Assert.That(viewModel.IsSelectedProviderAvailable, Is.True);
        }
    }

    [Test]
    public void ProviderSelectionFlags_FollowTheSelectedProvider()
    {
        var (viewModel, _, _, _) = Create();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSystemSpeechProviderSelected, Is.True);
            viewModel.SelectedSpeechProviderId = "azure";
            Assert.That(viewModel.IsAzureSpeechProviderSelected, Is.True);
            Assert.That(viewModel.IsSystemSpeechProviderSelected, Is.False);
            Assert.That(viewModel.IsPiperSpeechProviderSelected, Is.False);
            viewModel.SelectedSpeechProviderId = "piper";
            Assert.That(viewModel.IsPiperSpeechProviderSelected, Is.True);
            Assert.That(viewModel.IsSystemSpeechProviderSelected, Is.False);
            Assert.That(viewModel.IsAzureSpeechProviderSelected, Is.False);
        }
    }

    [Test]
    public void Capabilities_DisableUnsupportedOptionsAndListVoices()
    {
        var azure = new FakeSpeechProvider("azure")
        {
            IsLocal = false,
            Capabilities = new SpeechCapabilities((SpeechVoice[])[new SpeechVoice("de-DE-KatjaNeural", "de-DE")], false, false)
        };
        var system = new FakeSpeechProvider("system-speech");
        var (viewModel, _, _, _) = Create(speechProviders: (ISpeechProvider[])[system, azure], configure: settings => settings.Speech.ProviderId = "azure");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.SupportsSpeechRate, Is.False);
            Assert.That(viewModel.SupportsSpeechVolume, Is.False);
            Assert.That(viewModel.SpeechRateDescription, Is.EqualTo("Not supported by the selected provider."));
            Assert.That(viewModel.SpeechVolumeDescription, Is.EqualTo("Not supported by the selected provider."));
            Assert.That(viewModel.AvailableProviderVoices, Is.EqualTo(ExpectedAzureProviderVoices));
            Assert.That(viewModel.HasAvailableProviderVoices, Is.True);
            viewModel.SelectedAzureVoiceOption = "de-DE-KatjaNeural";
            Assert.That(viewModel.AzureDefaultVoiceName, Is.EqualTo("de-DE-KatjaNeural"));
        }

        viewModel.SelectedSpeechProviderId = "system-speech";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.SupportsSpeechRate, Is.True);
            Assert.That(viewModel.SupportsSpeechVolume, Is.True);
            Assert.That(viewModel.SpeechRateDescription, Does.Contain("Adjust speech speed"));
            Assert.That(viewModel.SpeechVolumeDescription, Does.Contain("Adjust speech volume"));
            Assert.That(viewModel.AvailableProviderVoices, Is.Empty);
            Assert.That(viewModel.HasAvailableProviderVoices, Is.False);
        }
    }

    [Test]
    public void Capabilities_ReportUnavailableProviderWithItsReason()
    {
        var piper = new FakeSpeechProvider("piper")
        {
            Capabilities = new SpeechCapabilities([], true, true, false, "Piper model is missing.")
        };
        var (viewModel, _, _, _) = Create(speechProviders: (ISpeechProvider[])[piper], configure: settings => settings.Speech.ProviderId = "piper");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSelectedProviderAvailable, Is.False);
            Assert.That(viewModel.IsSelectedProviderUnavailable, Is.True);
            Assert.That(viewModel.SelectedProviderStatusMessage, Is.EqualTo("Piper model is missing."));
        }
    }

    [Test]
    public void Capabilities_UnreadableProviderStatusIsReportedAsUnavailable()
    {
        var piper = new FakeSpeechProvider("piper")
        {
            CapabilityCheck = _ => throw new InvalidOperationException("boom")
        };
        var (viewModel, _, _, _) = Create(speechProviders: (ISpeechProvider[])[piper], configure: settings => settings.Speech.ProviderId = "piper");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSelectedProviderAvailable, Is.False);
            Assert.That(viewModel.SelectedProviderStatusMessage, Is.EqualTo("The provider status could not be read."));
        }
    }

    [Test]
    public async Task Capabilities_IgnoreAResultForAProviderThatIsNoLongerSelected()
    {
        var slowResult = new TaskCompletionSource<SpeechCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new FakeSpeechProvider("piper") { CapabilityCheck = _ => slowResult.Task };
        var system = new FakeSpeechProvider("system-speech")
        {
            Capabilities = new SpeechCapabilities([], true, false)
        };
        var (viewModel, _, _, _) = Create(speechProviders: (ISpeechProvider[])[system, slow], configure: settings => settings.Speech.ProviderId = "piper");

        viewModel.SelectedSpeechProviderId = "system-speech";
        slowResult.SetResult(new SpeechCapabilities((SpeechVoice[])[new SpeechVoice("stale", "en-US")], false, true, false, "Stale."));
        await viewModel.RefreshProviderCapabilitiesAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.SupportsSpeechRate, Is.True);
            Assert.That(viewModel.SupportsSpeechVolume, Is.False);
            Assert.That(viewModel.IsSelectedProviderAvailable, Is.True);
            Assert.That(viewModel.AvailableProviderVoices, Is.Empty);
        }
    }

    [Test]
    public void AzureRegionAndVoice_ArePersistedAsNonSecretSettings()
    {
        var (viewModel, settings, persistence, _) = Create(speechProviders: Providers());

        viewModel.AzureRegion = "  germanywestcentral ";
        viewModel.AzureDefaultVoiceName = "de-DE-KatjaNeural";
        viewModel.AzureRegion = "germanywestcentral";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(settings.Speech.Azure.Region, Is.EqualTo("germanywestcentral"));
            Assert.That(settings.Speech.Azure.DefaultVoiceName, Is.EqualTo("de-DE-KatjaNeural"));
            Assert.That(viewModel.AzureRegion, Is.EqualTo("germanywestcentral"));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Exactly(2));
    }

    [Test]
    public void AzureApiKey_IsStoredInTheCredentialStoreAndNeverInSettings()
    {
        const string secret = "secret-key-123";
        var store = new InMemoryCredentialStore();
        var (viewModel, settings, persistence, _) = Create(speechProviders: Providers(), credentialStore: store);
        Assert.That(viewModel.HasAzureApiKey, Is.False);

        var saved = viewModel.SaveAzureApiKey($"  {secret}  ");
        var settingsJson = System.Text.Json.JsonSerializer.Serialize(settings);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved, Is.True);
            Assert.That(store.GetSecret("azure"), Is.EqualTo(secret));
            Assert.That(viewModel.HasAzureApiKey, Is.True);
            Assert.That(viewModel.AzureApiKeyStatus, Does.Not.Contain(secret));
            Assert.That(settingsJson, Does.Not.Contain(secret));
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);

        viewModel.ClearAzureApiKeyCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(store.GetSecret("azure"), Is.Empty);
            Assert.That(viewModel.HasAzureApiKey, Is.False);
        }
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void AzureApiKey_EmptyInputIsRejectedWithoutTouchingTheStore(string? key)
    {
        var store = new InMemoryCredentialStore();
        store.SetSecret("azure", "existing");
        var (viewModel, _, _, _) = Create(speechProviders: Providers(), credentialStore: store);

        var saved = viewModel.SaveAzureApiKey(key);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved, Is.False);
            Assert.That(store.GetSecret("azure"), Is.EqualTo("existing"));
            Assert.That(viewModel.AzureApiKeyStatus, Is.EqualTo("Enter an API key to save."));
        }
    }

    [Test]
    public void AzureApiKey_OversizedKeyIsRejectedWithAStatusMessageInsteadOfThrowing()
    {
        var secret = new string('k', 1500);
        var store = new InMemoryCredentialStore { RejectOnWrite = true };
        var (viewModel, _, _, _) = Create(speechProviders: Providers(), credentialStore: store);

        var saved = false;
        Assert.DoesNotThrow(() => saved = viewModel.SaveAzureApiKey(secret));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved, Is.False);
            Assert.That(viewModel.HasAzureApiKey, Is.False);
            Assert.That(viewModel.AzureApiKeyStatus, Does.Contain("too long"));
            Assert.That(viewModel.AzureApiKeyStatus, Does.Not.Contain(secret));
        }
    }

    [Test]
    public void AzureApiKey_StoreFailureReportsAGenericMessageWithoutTheKey()
    {
        const string secret = "secret-key-456";
        var store = new InMemoryCredentialStore { FailOnWrite = true };
        var (viewModel, _, _, _) = Create(speechProviders: Providers(), credentialStore: store);

        var saved = viewModel.SaveAzureApiKey(secret);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved, Is.False);
            Assert.That(viewModel.HasAzureApiKey, Is.False);
            Assert.That(viewModel.AzureApiKeyStatus, Does.Not.Contain(secret));
            Assert.That(viewModel.AzureApiKeyStatus, Does.Contain("could not be saved"));
        }
    }

    [Test]
    public void AzureApiKey_ExistingKeyIsDetectedAtStartup()
    {
        var store = new InMemoryCredentialStore();
        store.SetSecret("azure", "existing");
        var (viewModel, _, _, _) = Create(speechProviders: Providers(), credentialStore: store);

        Assert.That(viewModel.HasAzureApiKey, Is.True);
    }

    [Test]
    public void FallbackProvider_IsPersistedAndNoneClearsIt()
    {
        var (viewModel, settings, persistence, _) = Create(speechProviders: Providers());

        viewModel.SelectedFallbackProviderId = "system-speech";
        viewModel.SelectedFallbackProviderId = "system-speech";
        Assert.That(settings.Speech.FallbackProviderId, Is.EqualTo("system-speech"));

        viewModel.SelectedFallbackProviderId = string.Empty;

        Assert.That(settings.Speech.FallbackProviderId, Is.Empty);
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Exactly(2));
    }

    [Test]
    public void CacheSizeLimit_IsPersistedAndIgnoresInvalidNumberBoxValues()
    {
        var (viewModel, settings, persistence, _) = Create();

        viewModel.SpeechCacheSizeLimitMegabytes = 250;
        viewModel.SpeechCacheSizeLimitMegabytes = double.NaN;
        viewModel.SpeechCacheSizeLimitMegabytes = -5;

        Assert.That(settings.Speech.CacheSizeLimitMegabytes, Is.EqualTo(250));
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [Test]
    public async Task CacheCommands_ShowTheSizeAndClearThroughSpeechOutput()
    {
        var size = 3L * 1024 * 1024;
        var cache = new Mock<IAudioCache>();
        cache.Setup(value => value.GetSizeAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => size);
        cache.Setup(value => value.ClearAsync(It.IsAny<CancellationToken>()))
            .Callback(() => size = 0).Returns(Task.CompletedTask);
        var output = new SpeechOutput(new UiSettings(), [], new FakeWavePlayer(),
            NullLogger<SpeechOutput>.Instance, cache.Object);
        await using var outputLifetime = output.ConfigureAwait(false);
        var (viewModel, _, _, _) = Create(speech: output);

        await viewModel.RefreshSpeechCacheSizeCommand.ExecuteAsync(null).ConfigureAwait(false);
        Assert.That(viewModel.SpeechCacheSizeDisplay, Is.EqualTo("3.0 MB"));

        await viewModel.ClearSpeechCacheCommand.ExecuteAsync(null).ConfigureAwait(false);

        Assert.That(viewModel.SpeechCacheSizeDisplay, Is.EqualTo("0 B"));
        cache.Verify(value => value.ClearAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task CacheCommands_ReportWhenNoCacheIsAvailable()
    {
        var (viewModel, _, _, _) = Create();

        await viewModel.RefreshSpeechCacheSizeCommand.ExecuteAsync(null).ConfigureAwait(false);
        await viewModel.ClearSpeechCacheCommand.ExecuteAsync(null).ConfigureAwait(false);

        Assert.That(viewModel.SpeechCacheSizeDisplay, Is.EqualTo("Cache not available"));
    }

    [Test]
    public async Task Diagnostics_ShowTheLastFallbackAndPendingCount()
    {
        var settings = new UiSettings();
        settings.Speech.ProviderId = "azure";
        settings.Speech.FallbackProviderId = "piper";
        var azure = new FakeSpeechProvider("azure")
        {
            IsLocal = false,
            Synthesize = (_, _) => Task.FromResult(SpeechResult.Failure(SpeechFailureKind.Unavailable, "Azure is unreachable."))
        };
        var piper = new FakeSpeechProvider("piper");
        var output = new SpeechOutput(settings, (ISpeechProvider[])[azure, piper], new FakeWavePlayer(),
            NullLogger<SpeechOutput>.Instance, CreateEmptyAudioCache());
        await using var outputLifetime = output.ConfigureAwait(false);
        var (listening, _, _, _) = Create(speech: output);
        Assert.That(listening.HasSpeechDiagnostic, Is.False);

        await output.SpeakAsync("Next stop Central.").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(listening.HasSpeechDiagnostic, Is.True);
            Assert.That(listening.LastSpeechDiagnosticMessage, Does.Contain("Fallback used"));
            Assert.That(listening.PendingSpeechSynthesisCount, Is.GreaterThanOrEqualTo(0));
        }
    }

    [Test]
    public async Task Diagnostics_ShowASkippedAnnouncement()
    {
        var settings = new UiSettings();
        var output = new SpeechOutput(settings, [], new FakeWavePlayer(),
            NullLogger<SpeechOutput>.Instance, CreateEmptyAudioCache());
        await using var outputLifetime = output.ConfigureAwait(false);
        var (viewModel, _, _, _) = Create(speech: output);

        await output.SpeakAsync("Next stop Central.").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasSpeechDiagnostic, Is.True);
            Assert.That(viewModel.LastSpeechDiagnosticMessage, Does.Contain("Announcement skipped"));
        }
    }

    private static ISpeechProvider[] Providers() =>
    [
        new FakeSpeechProvider("system-speech"),
        new FakeSpeechProvider("piper"),
        new FakeSpeechProvider("azure") { IsLocal = false }
    ];

    private static IAudioCache CreateEmptyAudioCache()
    {
        var cache = new Mock<IAudioCache>();
        cache.Setup(value => value.TryGetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AudioCacheLookup((ReadOnlyMemory<byte>?)null, 0));
        return cache.Object;
    }

    private static byte[] CreateMinimalWaveAudio()
    {
        var audio = new byte[46];
        "RIFF"u8.CopyTo(audio);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(audio.AsSpan(4, 4), audio.Length - 8);
        "WAVEfmt "u8.CopyTo(audio.AsSpan(8));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(audio.AsSpan(16, 4), 16);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(20, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(22, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(audio.AsSpan(24, 4), 1000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(audio.AsSpan(28, 4), 2000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(32, 2), 2);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(34, 2), 16);
        "data"u8.CopyTo(audio.AsSpan(36));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(audio.AsSpan(40, 4), 2);
        audio[44] = 1;
        return audio;
    }

    private sealed class FakeSpeechProvider(string id) : ISpeechProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public string OptionsFingerprint { get; } = "default";
        PreparedSpeechSynthesis ISpeechProvider.PrepareSynthesis(SpeechRequest request) =>
            new(OptionsFingerprint, token => SynthesizeAsync(request, token));
        public bool IsLocal { get; init; } = true;
        public SpeechCapabilities Capabilities { get; init; } = new([], true, true);
        public Func<CancellationToken, Task<SpeechCapabilities>>? CapabilityCheck { get; init; }
        public SpeechResult Result { get; } = SpeechResult.Success(CreateMinimalWaveAudio());
        public Func<SpeechRequest, CancellationToken, Task<SpeechResult>>? Synthesize { get; init; }
        public Task<SpeechCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
            CapabilityCheck?.Invoke(cancellationToken) ?? Task.FromResult(Capabilities);
        public Task<SpeechResult> SynthesizeAsync(SpeechRequest request, CancellationToken cancellationToken = default) =>
            Synthesize?.Invoke(request, cancellationToken) ?? Task.FromResult(Result);
    }

    private sealed class FakeWavePlayer : IWavePlayer
    {
        public Task PlayAsync(ReadOnlyMemory<byte> waveAudio, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryCredentialStore : ISpeechCredentialStore
    {
        private readonly Dictionary<string, string> _secrets = [];
        public bool FailOnWrite { get; init; }
        public bool RejectOnWrite { get; init; }
        public string GetSecret(string providerId) => _secrets.GetValueOrDefault(providerId, string.Empty);

        public void SetSecret(string providerId, string secret)
        {
            if (FailOnWrite) throw new InvalidOperationException("Credential store unavailable.");
            if (RejectOnWrite) throw new ArgumentException("Speech credential exceeds the supported size.", nameof(secret));
            _secrets[providerId] = secret;
        }

        public void DeleteSecret(string providerId) => _secrets.Remove(providerId);
    }

    private static (SettingsPageViewModel ViewModel, UiSettings Settings, Mock<ISettingsService> Persistence, Mock<IUiDispatcher> Dispatcher)
        Create(ISpeechOutput? speech = null, IFeatureTogglePageProvider? provider = null,
            IEnumerable<ISpeechProvider>? speechProviders = null, ISpeechCredentialStore? credentialStore = null,
            Action<UiSettings>? configure = null, IDialogService? dialogService = null)
    {
        var (viewModel, settings, persistence, dispatcher, _) =
            CreateWithLayout(speech, provider, speechProviders, credentialStore, configure, dialogService);
        return (viewModel, settings, persistence, dispatcher);
    }

    private static (
        SettingsPageViewModel ViewModel,
        UiSettings Settings,
        Mock<ISettingsService> Persistence,
        Mock<IUiDispatcher> Dispatcher,
        LayoutPersistenceService Layout)
        CreateWithLayout(ISpeechOutput? speech = null, IFeatureTogglePageProvider? provider = null,
            IEnumerable<ISpeechProvider>? speechProviders = null, ISpeechCredentialStore? credentialStore = null,
            Action<UiSettings>? configure = null, IDialogService? dialogService = null)
    {
        var settings = new UiSettings();
        configure?.Invoke(settings);
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(settings)).Returns(Task.CompletedTask);
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(candidate => candidate.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        var layout = TestLayouts.Create(persistence.Object);
        var viewModel = new SettingsPageViewModel(settings, persistence.Object, layout, dispatcher.Object,
            NullLogger<SettingsPageViewModel>.Instance, provider ?? TestSettingsPages.NoFeatureToggles(),
            speech ?? new NullSpeechOutput(), dialogService ?? new NullDialogService(), speechProviders, credentialStore);
        return (viewModel, settings, persistence, dispatcher, layout);
    }
}
