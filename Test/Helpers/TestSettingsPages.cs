// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Helpers;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.Speech.Base;
using Moq;

internal static class TestSettingsPages
{
    public static SettingsPageViewModel Create(UiSettings settings, IUiDispatcher dispatcher)
    {
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(settings)).Returns(Task.CompletedTask);
        return new SettingsPageViewModel(settings, persistence.Object, TestLayouts.Create(persistence.Object), dispatcher,
            NullLogger<SettingsPageViewModel>.Instance, NoFeatureToggles(), new NullSpeechOutput(), new NullDialogService());
    }

    /// <summary>A host without toggleable pages.</summary>
    public static IFeatureTogglePageProvider NoFeatureToggles()
    {
        var provider = new Mock<IFeatureTogglePageProvider>();
        provider.Setup(pages => pages.GetToggleablePages()).Returns([]);
        return provider.Object;
    }
}
