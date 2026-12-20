// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Common.Extension;
using Converter;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Moba.MOBAflow.Service;
using Moba.MOBAflow.ViewModel;
using SharedUI.Interface;
using SharedUI.Desktop.Service;
using SharedUI.Desktop.ViewModel;

/// <summary>
/// Settings page for application-wide configuration.
/// Uses the shared SettingsPageViewModel for data binding.
/// Settings are auto-saved immediately after changes.
/// </summary>
internal sealed partial class SettingsPage
{
    public SettingsPageViewModel ViewModel { get; }
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<SettingsPage> _logger;
    private readonly FeedbackPointsEditorController _feedbackPointsController;

    public SettingsPage(
        SettingsPageViewModel viewModel,
        LayoutPersistenceService layout,
        ILogger<SettingsPage> logger)
    {
        ViewModel = viewModel;
        _layout = layout;
        _logger = logger;
        InitializeComponent();
        _feedbackPointsController = new FeedbackPointsEditorController(
            FeedbackPointsNumberBox,
            FeedbackPointsErrorText,
            ViewModel,
            count => ViewModel.TryUpdateFeedbackPointCountAsync(count),
            logger);
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ViewModel.RefreshSpeechCacheSizeCommand.Execute(null);
        _feedbackPointsController.Attach();
    }

    private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _feedbackPointsController.Detach();
    }

    private void FeedbackPointsNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        _feedbackPointsController.HandleValueChanged();
    }

    private void SaveAzureApiKey_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        // The key stays in the credential store; clear the box at once so it is not kept in the UI tree.
        var key = AzureApiKeyBox.Password;
        AzureApiKeyBox.Password = string.Empty;
        ViewModel.SaveAzureApiKey(key);
    }

    private void BrowsePhotoFolder_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        HandleBrowsePhotoFolderAsync().Observe(ex => _logger.LogWarning(ex, "Browse photo folder failed"));
    }

    private async Task HandleBrowsePhotoFolderAsync()
    {
        try
        {
            var window = App.MainWindow;
            if (window == null) return;
            var picker = new FolderPicker(window.AppWindow.Id)
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;
            var path = folder.Path;
            ViewModel.PhotoStoragePath = path;
            RecordSettingsSectionUsage("REST API");
            PhotoPathToImageConverter.SetPhotoBasePath(path);
        }

        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Browse photo folder failed");
        }
    }

    private void ResetLayoutButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        HandleResetLayoutButtonAsync().Observe(ex => _logger.LogWarning(ex, "Reset layout failed"));
    }

    private async Task HandleResetLayoutButtonAsync()
    {
        await ViewModel.ResetLayoutsCommand.ExecuteAsync(null);
        if (ViewModel.IsLayoutResetSuccessful)
        {
            ResetSectionLayoutToDefaults();
        }
        ShowLayoutResetStatus(ViewModel.LayoutResetTitle, ViewModel.LayoutResetMessage,
            ViewModel.IsLayoutResetSuccessful ? InfoBarSeverity.Success : InfoBarSeverity.Error);
    }

    private void BrowsePiperExecutable_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        HandleBrowsePiperFileAsync(".exe", path => ViewModel.PiperExecutablePath = path).Observe(ex => _logger.LogWarning(ex, "Browse Piper executable failed"));
    }

    private void BrowsePiperModel_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        HandleBrowsePiperFileAsync(".onnx", path => ViewModel.PiperModelPath = path).Observe(ex => _logger.LogWarning(ex, "Browse Piper model failed"));
    }

    private void BrowsePiperConfig_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        HandleBrowsePiperFileAsync(".json", path => ViewModel.PiperConfigPath = path).Observe(ex => _logger.LogWarning(ex, "Browse Piper config failed"));
    }

    private static async Task HandleBrowsePiperFileAsync(string fileType, Action<string> applyPath)
    {
        var window = App.MainWindow;
        if (window == null) return;
        var picker = new FileOpenPicker(window.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary
        };
        picker.FileTypeFilter.Add(fileType);
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        applyPath(file.Path);
    }

    private void ShowLayoutResetStatus(string title, string message, InfoBarSeverity severity)
    {
        LayoutResetInfoBar.IsOpen = false;
        LayoutResetInfoBar.Title = title;
        LayoutResetInfoBar.Message = message;
        LayoutResetInfoBar.Severity = severity;
        LayoutResetInfoBar.IsOpen = true;
    }
}
