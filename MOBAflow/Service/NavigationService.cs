// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Service;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;

using SharedUI.Configuration;
using SharedUI.Desktop.Shell;
using SharedUI.Interface;

/// <summary>
/// Navigation service for MOBAflow WinUI application.
/// Handles page navigation via DI-resolved pages.
/// 
/// For plugins: Uses ContentProvider pattern to avoid XamlTypeInfo resolution issues.
/// Plugins provide a class with CreateContent() method that returns UIElement.
/// </summary>
internal sealed partial class NavigationService : INavigationService
{
    #region Fields
    private readonly IServiceProvider _serviceProvider;
    private readonly List<PageMetadata> _pages;
    private readonly UiSettings _settings;
    private readonly ILogger<NavigationService> _logger;
    private readonly IAutomationTestbenchRunGuard? _runGuard;
    private readonly Stack<string> _navigationHistory = new();
    private INavigationFrameHost? _frameHost;
    #endregion

    public NavigationService(
        IServiceProvider serviceProvider,
        List<PageMetadata> pages,
        UiSettings settings,
        ILogger<NavigationService> logger,
        IAutomationTestbenchRunGuard? runGuard = null)
    {
        _serviceProvider = serviceProvider;
        _pages = pages;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger;
        _runGuard = runGuard;
    }

    /// <inheritdoc />
    public string? CurrentPageTag { get; private set; }

    /// <inheritdoc />
    public bool CanGoBack => HasAvailableHistoryEntry(_navigationHistory, _pages, _settings.FeatureToggles);

    /// <inheritdoc />
    public event EventHandler<NavigationEventArgs>? Navigated;

    /// <summary>
    /// Initialize the navigation service with the content frame.
    /// Must be called before any navigation operations.
    /// </summary>
    public Task InitializeAsync(Frame contentFrame)
    {
        ArgumentNullException.ThrowIfNull(contentFrame);
        _frameHost = new WinUiNavigationFrameHost(contentFrame);
        return Task.CompletedTask;
    }

    internal void InitializeHost(INavigationFrameHost frameHost)
    {
        _frameHost = frameHost ?? throw new ArgumentNullException(nameof(frameHost));
    }

    /// <summary>
    /// Navigate to a page by tag identifier.
    /// For core pages: Direct Page instantiation
    /// For plugins: Uses ContentProvider pattern (CreateContent returns UIElement)
    /// </summary>
    public async Task NavigateToPageAsync(string tag, object? parameter = null)
    {
        if (_frameHost is null)
            throw new InvalidOperationException("NavigationService not initialized. Call InitializeAsync(Frame) first.");

        try
        {
            var page = ResolveAvailablePage(_pages, _settings.FeatureToggles, tag);

            using var transition = _runGuard is not null
                ? await _runGuard.BeginTransitionAsync().ConfigureAwait(true)
                : null;
            if (transition is { ControlResult.Accepted: false })
            {
                throw new InvalidOperationException(
                    transition.ControlResult.ControlErrorMessage ?? "Navigation blocked because isolated testbench drain failed.");
            }

            // Resolve Page from DI before mutating history or frame content.
            var pageInstance = _serviceProvider.GetRequiredService(page.PageType);
            if (parameter != null && pageInstance is INavigationParameterReceiver parameterReceiver)
            {
                parameterReceiver.ReceiveNavigationParameter(parameter);
            }

            var previousTag = CurrentPageTag;
            if (previousTag is not null
                && !string.Equals(previousTag, tag, StringComparison.Ordinal)
                && _pages.FirstOrDefault(p => p.Tag == previousTag) is { } previousPage
                && MainWindowNavigationBootstrapper.IsPageVisible(previousPage, _settings.FeatureToggles))
            {
                _navigationHistory.Push(previousTag);
            }

            _frameHost.Content = pageInstance;

            CurrentPageTag = tag;
            Navigated?.Invoke(this, new NavigationEventArgs
            {
                PageTag = tag,
                Parameter = parameter,
                PreviousPageTag = previousTag
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Navigation to page tag '{Tag}' failed", tag);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<bool> NavigateToAsync(string pageTag, object? parameter = null)
    {
        try
        {
            await NavigateToPageAsync(pageTag, parameter);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Navigation to '{PageTag}' failed", pageTag);
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> GoBackAsync()
    {
        if (_frameHost is null || !HasAvailableHistoryEntry(_navigationHistory, _pages, _settings.FeatureToggles))
        {
            return false;
        }

        using var transition = _runGuard is not null
            ? await _runGuard.BeginTransitionAsync().ConfigureAwait(true)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            LogGoBackBlockedByDrainFailure(_logger, transition.ControlResult.ControlErrorCode ?? "testbench.drain_failed");
            return false;
        }

        var page = PopNextAvailableHistoryPage(_navigationHistory, _pages, _settings.FeatureToggles);
        if (page is null)
        {
            return false;
        }

        try
        {
            var pageInstance = _serviceProvider.GetRequiredService(page.PageType);
            _frameHost.Content = pageInstance;

            var oldTag = CurrentPageTag;
            CurrentPageTag = page.Tag;

            // Raise navigation event
            Navigated?.Invoke(this, new NavigationEventArgs
            {
                PageTag = page.Tag,
                PreviousPageTag = oldTag
            });

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GoBack navigation to '{PreviousTag}' failed", page.Tag);
            _navigationHistory.Push(page.Tag);
        }

        return false;
    }

    internal static PageMetadata ResolveAvailablePage(
        IReadOnlyList<PageMetadata> pages,
        FeatureToggleSettings toggles,
        string tag)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(toggles);

        var page = pages.FirstOrDefault(p => p.Tag == tag);
        if (page is null)
        {
            throw new ArgumentException($"Unknown navigation tag: {tag}", nameof(tag));
        }

        if (!MainWindowNavigationBootstrapper.IsPageVisible(page, toggles))
        {
            throw new InvalidOperationException($"Navigation page '{tag}' is disabled by feature toggles.");
        }

        return page;
    }

    internal static PageMetadata? PopNextAvailableHistoryPage(
        Stack<string> history,
        IReadOnlyList<PageMetadata> pages,
        FeatureToggleSettings toggles)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(toggles);

        while (history.Count > 0)
        {
            var previousTag = history.Pop();
            var page = pages.FirstOrDefault(p => p.Tag == previousTag);
            if (page is not null && MainWindowNavigationBootstrapper.IsPageVisible(page, toggles))
            {
                return page;
            }
        }

        return null;
    }

    internal static bool HasAvailableHistoryEntry(
        IEnumerable<string> history,
        IReadOnlyList<PageMetadata> pages,
        FeatureToggleSettings toggles)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(toggles);

        return history.Any(tag =>
            pages.FirstOrDefault(p => p.Tag == tag) is { } page
            && MainWindowNavigationBootstrapper.IsPageVisible(page, toggles));
    }

    /// <summary>
    /// Navigate to Overview page (default startup page).
    /// </summary>
    public Task NavigateToOverviewAsync()
    {
        return NavigateToPageAsync("overview");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "GoBack navigation blocked because isolated testbench drain failed: {ErrorCode}")]
    private static partial void LogGoBackBlockedByDrainFailure(ILogger logger, string errorCode);
}

internal interface INavigationParameterReceiver
{
    void ReceiveNavigationParameter(object parameter);
}

internal interface INavigationFrameHost
{
    object? Content { get; set; }
}

internal sealed class WinUiNavigationFrameHost(Frame frame) : INavigationFrameHost
{
    private readonly Frame _frame = frame ?? throw new ArgumentNullException(nameof(frame));

    public object? Content
    {
        get => _frame.Content;
        set => _frame.Content = value;
    }
}
