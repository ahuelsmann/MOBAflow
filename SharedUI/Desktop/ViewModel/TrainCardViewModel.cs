// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.ViewModel;

/// <summary>
/// Owns ephemeral, read-only train consist card state and open/print/close commands for the desktop Trains view.
/// Never mutates edited models, saves the Solution, or invokes runtime/operator commands.
/// </summary>
public sealed partial class TrainCardViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly ITrainCardBuilder _builder;
    private readonly ITrainCardPrintService _printService;
    private readonly TimeProvider _timeProvider;
    private Action? _cancelActivePrint;
    private bool _disposed;

    public TrainCardViewModel(
        ISolutionSession session,
        ITrainCardBuilder builder,
        ITrainCardPrintService printService,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(printService);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _session = session;
        _builder = builder;
        _printService = printService;
        _timeProvider = timeProvider;
        _session.PropertyChanged += OnSessionPropertyChanged;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    [NotifyPropertyChangedFor(nameof(IsSourceAvailable))]
    [NotifyPropertyChangedFor(nameof(IsSourceUnavailable))]
    [NotifyPropertyChangedFor(nameof(IsEmptyConsist))]
    [NotifyPropertyChangedFor(nameof(HasPositions))]
    [NotifyPropertyChangedFor(nameof(HasSourceDiagnostics))]
    [NotifyPropertyChangedFor(nameof(FormattedCreatedAt))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial TrainCardSnapshot? CurrentCard { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrintCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloseCommand))]
    public partial bool IsPrinting { get; private set; }

    [ObservableProperty]
    public partial TrainCardPrintStatus? LastPrintStatus { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrintStatus))]
    public partial string? PrintStatusMessage { get; private set; }

    /// <summary>Gets whether a card snapshot is currently open for reading.</summary>
    public bool IsOpen => CurrentCard is not null;

    /// <summary>Gets whether the open card resolved an active edited train definition.</summary>
    public bool IsSourceAvailable => CurrentCard?.SourceState == TrainCardSourceState.Available;

    /// <summary>Gets whether the open card represents an absent, stale, or unreadable source.</summary>
    public bool IsSourceUnavailable => CurrentCard?.SourceState == TrainCardSourceState.Unavailable;

    /// <summary>Gets whether the open card was read from an active train with zero vehicle entries.</summary>
    public bool IsEmptyConsist => CurrentCard is { SourceState: TrainCardSourceState.Available, Positions.Count: 0 };

    /// <summary>Gets whether the open card has at least one ordered consist position to display.</summary>
    public bool HasPositions => CurrentCard is { SourceState: TrainCardSourceState.Available, Positions.Count: > 0 };

    /// <summary>Gets whether the open card has header-level source or identity diagnostics.</summary>
    public bool HasSourceDiagnostics => CurrentCard is { SourceDiagnostics.Count: > 0 };

    /// <summary>Gets whether a print status banner message is present.</summary>
    public bool HasPrintStatus => !string.IsNullOrWhiteSpace(PrintStatusMessage);

    /// <summary>Gets the frozen formatted timestamp of the open card.</summary>
    public string FormattedCreatedAt => CurrentCard?.FormattedCreatedAt ?? string.Empty;

    /// <summary>
    /// Synchronously captures a fresh read-only card snapshot from the currently selected project and train.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpen))]
    public void Open(TrainViewModel? selectedTrain)
    {
        if (_disposed || IsPrinting || selectedTrain is null)
        {
            return;
        }

        var selectedProject = _session.SelectedProject;
        if (selectedProject is null)
        {
            return;
        }

        var createdAt = _timeProvider.GetLocalNow();
        var snapshot = _builder.Build(
            _session.Solution,
            selectedProject.Model,
            selectedTrain.Model,
            createdAt);

        LastPrintStatus = null;
        PrintStatusMessage = null;
        CurrentCard = snapshot;
    }

    private bool CanOpen(TrainViewModel? selectedTrain) =>
        !_disposed && !IsPrinting && selectedTrain is not null && _session.SelectedProject is not null;

    /// <summary>
    /// Sends the existing open card snapshot to native print preparation without recapturing edited data or time.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPrint), AllowConcurrentExecutions = false)]
    public async Task PrintAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || IsPrinting || CurrentCard is not { SourceState: TrainCardSourceState.Available } card)
        {
            return;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancelActivePrint = linkedCts.Cancel;
        IsPrinting = true;
        LastPrintStatus = null;
        PrintStatusMessage = null;

        try
        {
            var result = await _printService.PrintAsync(card, linkedCts.Token).ConfigureAwait(true);
            if (_disposed)
            {
                return;
            }

            LastPrintStatus = result.Status;
            PrintStatusMessage = result.Message;
        }
        catch (OperationCanceledException)
        {
            if (_disposed)
            {
                return;
            }

            LastPrintStatus = TrainCardPrintStatus.Cancelled;
            PrintStatusMessage = "Print preparation was cancelled. The planned consist card remains open.";
        }
        catch (NotSupportedException ex)
        {
            if (_disposed)
            {
                return;
            }

            LastPrintStatus = TrainCardPrintStatus.Unsupported;
            PrintStatusMessage = ex.Message;
        }
        catch (Exception ex) when (ex is InvalidOperationException
            or ExternalException
            or UnauthorizedAccessException
            or IOException
            or ArgumentException
            or TimeoutException)
        {
            if (_disposed)
            {
                return;
            }

            LastPrintStatus = TrainCardPrintStatus.Failed;
            PrintStatusMessage = $"Print preparation failed: {ex.Message}";
        }
        finally
        {
            _cancelActivePrint = null;
            if (!_disposed)
            {
                IsPrinting = false;
            }
        }
    }

    private bool CanPrint() =>
        !_disposed && !IsPrinting && CurrentCard is { SourceState: TrainCardSourceState.Available };

    /// <summary>
    /// Closes the open card and releases its transient state without retaining card history.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClose))]
    public void Close()
    {
        if (IsPrinting)
        {
            return;
        }

        LastPrintStatus = null;
        PrintStatusMessage = null;
        CurrentCard = null;
    }

    private bool CanClose() => !_disposed && !IsPrinting && CurrentCard is not null;

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            OpenCommand.NotifyCanExecuteChanged();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        try
        {
            _cancelActivePrint?.Invoke();
        }
        catch (ObjectDisposedException)
        {
            // Print CancellationTokenSource already completed and disposed concurrently.
        }
        catch (AggregateException)
        {
            // Best-effort cancellation on shutdown; disposal proceeds cleanly.
        }

        _cancelActivePrint = null;
        IsPrinting = false;
        LastPrintStatus = null;
        PrintStatusMessage = null;
        CurrentCard = null;
    }
}
