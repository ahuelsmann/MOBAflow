// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;

using Model;

using System.Text.Json;
using System.Net;

/// <summary>
/// Public <see cref="IMobaRuntime"/> command and query surface for <see cref="MobaRuntimeService"/>.
/// </summary>
public sealed partial class MobaRuntimeService
{
    /// <summary>Lowest DCC locomotive address the Z21 accepts.</summary>
    private const uint MinLocomotiveAddress = 1;

    /// <summary>Highest DCC locomotive address the Z21 accepts.</summary>
    private const uint MaxLocomotiveAddress = 9999;

    private static readonly Action<ILogger, int, Exception?> LogStopLocomotiveFailed =
        LoggerMessage.Define<int>(
            LogLevel.Error,
            new EventId(3, nameof(LogStopLocomotiveFailed)),
            "Setting locomotive {Address} to speed 0 failed");

    private static readonly Action<ILogger, Exception?> LogRollbackAfterActivationFailureFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(4, nameof(LogRollbackAfterActivationFailureFailed)),
            "Deactivating runtime after failed interlocking activation failed");

    internal async Task<LocomotiveTrainRuntimeCapture?> CaptureLocomotiveTrainUsageAsync(
        ILocomotiveTrainReferenceAnalyzer analyzer, Guid projectId, Guid? locomotiveId, CancellationToken cancellationToken)
    {
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var context = _activeProjectContext;
            if (context?.ActiveProject.Id != projectId)
                return null;
            var definition = context.ActiveProject;
            var result = analyzer.Analyze(definition, LocomotiveTrainSource.LoadedRuntimeDefinition, locomotiveId);
            cancellationToken.ThrowIfCancellationRequested();
            // Dispose replaces the context without taking the activation semaphore.
            return ReferenceEquals(_activeProjectContext, context) && ReferenceEquals(context.ActiveProject, definition)
                ? new(context, definition, result) : null;
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    internal async Task<bool> IsLocomotiveTrainUsageCurrentAsync(
        LocomotiveTrainUsageReceipt receipt, CancellationToken cancellationToken)
    {
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return ReferenceEquals(_activeProjectContext, receipt.Context)
                && ReferenceEquals(_activeProjectContext?.ActiveProject, receipt.Definition);
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ActivateProjectAsync(Project editableProject, CancellationToken cancellationToken = default)
    {
        // The copy is taken before waiting: the caller passes the editor project from the UI thread, where nothing
        // changes it concurrently. A copy taken after a contended wait would read it from a background thread.
        ArgumentNullException.ThrowIfNull(editableProject);
        var activeProject = CloneForRuntime(editableProject);
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ActivateProjectCoreAsync(activeProject, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    private async Task ActivateProjectCoreAsync(Project activeProject, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_activeProjectContext?.ActiveProject.Id != activeProject.Id)
        {
            await _inPortCounters.SelectProjectAsync(
                    activeProject.Id,
                    () => ReplaceActiveProjectContext(null),
                    cancellationToken)
                .ConfigureAwait(false);
            _locomotiveStates.Clear();
            _lastLocomotiveDriveCommandAt.Clear();
            _lastLocomotiveFunctionCommandAt.Clear();
        }
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        // Prepare the replacement JourneyManager before committing source or context changes so a
        // construction failure on same-project reactivation keeps the running project and sources active,
        // while deferring handler attachment until feedback sources and bindings match the new project.
        Manager.JourneyManager? journeyManager = _journeyManagerFactory.CreateDeferred(activeProject, _executionContextFactory.Create(), _inPortCounters);
        InPortCounterService.ReconciledSourcesWork? sourceWork = null;
        var interlockingActivated = false;
        try
        {
            journeyManager.StationChanged += OnJourneyStationChanged;
            journeyManager.FeedbackReceived += OnJourneyRuntimeChanged;

            Interlocked.Increment(ref _activeProjectMutationCount);
            try
            {
                // Atomically detach old sources, bind new sources, and switch the counter service's
                // journey handler under one lock so live observations neither cross project boundaries
                // nor drop an accepted count between retiring the old manager and attaching the new one.
                sourceWork = _inPortCounters.BeginProjectSourceUpdate(
                    activeProject,
                    seedRetainedOccupancy: true,
                    advanceActivationRevision: true,
                    nextJourneyFeedbackHandler: journeyManager.FeedbackHandler,
                    holdObservationsUntilComplete: true);

                var nextContext = new ActiveProjectContext(activeProject, journeyManager);
                ReplaceActiveProjectContext(nextContext);
                journeyManager = null;
            }
            finally
            {
                Interlocked.Increment(ref _projectSnapshotVersion);
                Interlocked.Decrement(ref _activeProjectMutationCount);
            }

            // Once the project switch or context replacement is committed, finish interlocking and
            // source activation together so cancellation cannot leave the project without feedback.
            if (_interlockingRuntime is Interlocking.InterlockingRuntimeService concreteInterlocking)
            {
                await concreteInterlocking.ActivateAsync(
                    activeProject.Interlocking,
                    activeProject.Id,
                    sourceWork.ActivationRevision,
                    CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await _interlockingRuntime.ActivateAsync(activeProject.Interlocking, CancellationToken.None).ConfigureAwait(false);
            }

            interlockingActivated = true;
        }
        finally
        {
            if (journeyManager is not null)
            {
                journeyManager.StationChanged -= OnJourneyStationChanged;
                journeyManager.FeedbackReceived -= OnJourneyRuntimeChanged;
            }

            journeyManager?.Dispose();

            // Always dispose retired sources even if interlocking activation fails,
            // while seeding occupancy only once interlocking is active for this project.
            if (sourceWork is not null)
            {
                await _inPortCounters.CompleteProjectSourceUpdateAsync(
                        sourceWork,
                        publishSnapshot: false,
                        applyInterlockingOccupancy: interlockingActivated)
                    .ConfigureAwait(false);
            }

            if (sourceWork is not null && !interlockingActivated)
            {
                // Interlocking activation failed after the project's sources and JourneyManager were installed:
                // retire the newly installed automation state so no workflows run without interlocking.
                try
                {
                    await DeactivateProjectCoreAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    LogRollbackAfterActivationFailureFailed(_logger, ex);
                }
            }
        }

        if (_z21.IsConnected)
            await _interlockingRuntime.SynchronizeAsync(CancellationToken.None).ConfigureAwait(false);

        _logger.LogInformation(
            "Activated project '{ProjectName}' for runtime with {JourneyCount} journeys",
            activeProject.Name,
            activeProject.Journeys.Count);

        PublishSnapshot();
    }

    /// <inheritdoc />
    public async Task DeactivateProjectAsync(CancellationToken cancellationToken = default)
    {
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DeactivateProjectCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    private async Task DeactivateProjectCoreAsync()
    {
        Exception? counterTeardownFailure = null;
        Interlocked.Increment(ref _activeProjectMutationCount);
        try
        {
            ReplaceActiveProjectContext(null);
            _locomotiveStates.Clear();
            _lastLocomotiveDriveCommandAt.Clear();
            _lastLocomotiveFunctionCommandAt.Clear();
            try
            {
                await _inPortCounters.DeactivateProjectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                counterTeardownFailure = ex;
            }
        }
        finally
        {
            Interlocked.Increment(ref _projectSnapshotVersion);
            Interlocked.Decrement(ref _activeProjectMutationCount);
        }

        if (_interlockingRuntime is Interlocking.InterlockingRuntimeService concreteInterlocking)
        {
            await concreteInterlocking.ActivateAsync(
                new InterlockingDefinition(),
                Guid.Empty,
                CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            await _interlockingRuntime.ActivateAsync(new InterlockingDefinition(), CancellationToken.None).ConfigureAwait(false);
        }

        PublishSnapshot();
        if (counterTeardownFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(counterTeardownFailure).Throw();
        }
    }

    /// <inheritdoc />
    public async Task UpdateProjectAsync(Project editableProject, CancellationToken cancellationToken = default)
    {
        // As in ActivateProjectAsync, the copy is taken on the caller's thread before waiting.
        ArgumentNullException.ThrowIfNull(editableProject);
        var definitions = CloneForRuntime(editableProject);
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await UpdateProjectCoreAsync(definitions, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    private async Task UpdateProjectCoreAsync(Project definitions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = _activeProjectContext;
        if (context?.ActiveProject.Id != definitions.Id) return;

        var running = context.ActiveProject.SignalBoxPlan;
        if (definitions.SignalBoxPlan is { } signalBox && running is not null)
        {
            // Aspects are runtime state; configuration changes must not reset them.
            foreach (var signal in signalBox.Elements.OfType<SbSignal>())
            {
                if (running.FindElement(signal.Id) is SbSignal current)
                {
                    signal.SignalAspect = current.SignalAspect;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        InPortCounterService.ReconciledSourcesWork? reconciledWork = null;
        Interlocked.Increment(ref _activeProjectMutationCount);
        try
        {
            // Reconcile source mappings in the same JourneyManager state lock so live observations
            // can never combine pre-edit source mappings with post-edit journey trigger rules.
            context.ReplaceDefinitions(
                definitions,
                () => reconciledWork = _inPortCounters.BeginProjectSourceUpdate(definitions));
        }
        finally
        {
            Interlocked.Increment(ref _projectSnapshotVersion);
            Interlocked.Decrement(ref _activeProjectMutationCount);
        }

        await _inPortCounters.CompleteProjectSourceUpdateAsync(reconciledWork!, publishSnapshot: true).ConfigureAwait(false);
        PublishSnapshot();
    }

    /// <summary>Creates an isolated runtime copy using the canonical JSON serialization with preserved entity Ids.</summary>
    internal static Project CloneForRuntime(Project editableProject)
    {
        if (editableProject.FeedbackSources is null)
        {
            throw new ArgumentException("Project.FeedbackSources must not be null.", nameof(editableProject));
        }

        if (editableProject.FeedbackVehicleBindings is null)
        {
            throw new ArgumentException("Project.FeedbackVehicleBindings must not be null.", nameof(editableProject));
        }

        var json = JsonSerializer.Serialize(editableProject, JsonOptions.Compact);
        var clone = JsonSerializer.Deserialize<Project>(json, JsonOptions.Compact);
        return clone ?? throw new InvalidOperationException("Failed to create an isolated runtime copy of the project.");
    }

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ConnectCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    private async Task ConnectCoreAsync(CancellationToken cancellationToken)
    {
        // An unreadable counter file is reported in the snapshot and must not prevent Z21 control.
        await _inPortCounters.TryInitializeAsync(cancellationToken).ConfigureAwait(false);
        var endpoint = await _endpointSource.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (!EndpointMatchesActiveProject(endpoint)) return;
        var address = endpoint.Address;
        if (address is null)
        {
            _isZ21Connecting = false;
            _statusText = endpoint.Error ?? "No Z21 address";
            PublishSnapshot();
            return;
        }

        var port = endpoint.Port;

        try
        {
            _isZ21Connecting = true;
            _isManualDisconnectRequested = false;
            _statusText = "Connecting...";
            PublishSnapshot();

            _z21.SetSystemStatePollingInterval(_settings.Z21.SystemStatePollingIntervalSeconds);
            await _z21.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);

            if (!_isConnected)
            {
                _statusText = $"Waiting for Z21 at {address}:{port}...";
            }

            PublishSnapshot();
        }
        catch (Exception ex)
        {
            _isZ21Connecting = false;
            _statusText = $"Connection failed: {ex.Message}";
            PublishSnapshot();
        }
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
        => await DisconnectCoreAsync(stopLocomotives: true, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task DisconnectForProjectSwitchAsync(CancellationToken cancellationToken = default)
        => await DisconnectCoreAsync(stopLocomotives: false, cancellationToken).ConfigureAwait(false);

    private async Task DisconnectCoreAsync(bool stopLocomotives, CancellationToken cancellationToken)
    {
        await _projectActivationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DisconnectUnderLockAsync(stopLocomotives, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _projectActivationLock.Release();
        }
    }

    private async Task DisconnectUnderLockAsync(bool stopLocomotives, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _activeProjectContext?.JourneyManager.CancelPendingWork();
            _isManualDisconnectRequested = true;
            _isZ21Connecting = false;
            _isOperatorAckRequired = false;
            _statusText = "Disconnecting...";
            PublishSnapshot();

            // Trains keep their last speed after logging off; a failed stop leaves the connection open for retry.
            if (stopLocomotives)
                await StopAllLocomotivesAsync(cancellationToken).ConfigureAwait(false);
            await _z21.DisconnectAsync().ConfigureAwait(false);

            if (!stopLocomotives)
            {
                _locomotiveStates.Clear();
                _lastLocomotiveDriveCommandAt.Clear();
                _lastLocomotiveFunctionCommandAt.Clear();
            }

            _isConnected = false;
            _isTrackPowerOn = false;
            _statusText = "Disconnected";
            PublishSnapshot();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _statusText = $"Error: {ex.Message}";
            PublishSnapshot();
            if (!stopLocomotives) throw;
        }
    }

    private bool EndpointMatchesActiveProject(Z21EndpointResolution endpoint)
    {
        var activeContext = _activeProjectContext;
        if (endpoint.Address is null || endpoint.ProjectId is null || activeContext is null) return true;
        var project = activeContext.ActiveProject;
        var port = project.Z21.Port > 0 ? project.Z21.Port : Moba.Backend.Protocol.Z21Protocol.DefaultPort;
        if (project.Id == endpoint.ProjectId && port == endpoint.Port
            && IPAddress.TryParse(project.Z21.IpAddress.Trim(), out var address) && address.Equals(endpoint.Address)) return true;
        _isZ21Connecting = false;
        _statusText = "Waiting for the selected project's runtime";
        PublishSnapshot();
        return false;
    }

    /// <inheritdoc />
    public async Task SetTrackPowerAsync(bool isOn, CancellationToken cancellationToken = default)
    {
        try
        {
            if (isOn)
            {
                await _z21.SetTrackPowerOnAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _z21.SetTrackPowerOffAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _statusText = $"Track power error: {ex.Message}";
            PublishSnapshot();
        }
    }

    /// <inheritdoc />
    public void SetSystemStatePollingInterval(int intervalSeconds)
    {
        _settings.Z21.SystemStatePollingIntervalSeconds = Math.Max(intervalSeconds, 0);
        _z21.SetSystemStatePollingInterval(_settings.Z21.SystemStatePollingIntervalSeconds);
    }

    /// <inheritdoc />
    public async Task SetLocomotiveDriveAsync(int address, int speed, bool forward, CancellationToken cancellationToken = default)
    {
        await _z21.SetLocoDriveAsync(address, speed, forward, cancellationToken).ConfigureAwait(false);

        var existingState = _locomotiveStates.TryGetValue(address, out var current) ? current : null;
        _locomotiveStates[address] = new Contracts.Runtime.LocomotiveRuntimeSnapshot
        {
            Address = address,
            Speed = speed,
            IsForward = forward,
            Functions = existingState?.Functions ?? 0
        };

        MarkLocomotiveDriveCommand(address);
        PublishSnapshot();
    }

    /// <summary>
    /// Sets every known locomotive to speed 0 before the runtime is discarded: the locomotives this runtime
    /// commanded or saw on its Z21 and the locomotives of its project. Does nothing while the Z21 is not connected.
    /// </summary>
    public async Task StopAllLocomotivesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_isConnected)
        {
            return;
        }

        var directions = _locomotiveStates.ToArray()
            .Where(pair => pair.Key is > 0 and <= 9999)
            .ToDictionary(pair => pair.Key, pair => pair.Value.IsForward);
        foreach (var locomotive in _activeProjectContext?.ActiveProject.Locomotives ?? [])
        {
            if (locomotive.DigitalAddress is { } address and >= MinLocomotiveAddress and <= MaxLocomotiveAddress)
            {
                directions.TryAdd((int)address, true);
            }
        }

        List<Exception> failures = [];
        foreach (var (address, forward) in directions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await SetLocomotiveDriveAsync(address, 0, forward, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogStopLocomotiveFailed(_logger, address, ex);
                failures.Add(new InvalidOperationException($"Failed to stop locomotive at address {address}.", ex));
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("Some locomotives could not be stopped.", failures);
        }
    }

    /// <inheritdoc />
    public async Task SetLocomotiveFunctionAsync(int address, int functionIndex, bool isOn, CancellationToken cancellationToken = default)
    {
        await _z21.SetLocoFunctionAsync(address, functionIndex, isOn, cancellationToken).ConfigureAwait(false);

        var existingState = _locomotiveStates.TryGetValue(address, out var current) ? current : null;
        var functions = existingState?.Functions ?? 0;
        if (isOn)
        {
            functions |= 1u << functionIndex;
        }
        else
        {
            functions &= ~(1u << functionIndex);
        }

        _locomotiveStates[address] = new Contracts.Runtime.LocomotiveRuntimeSnapshot
        {
            Address = address,
            Speed = existingState?.Speed ?? 0,
            IsForward = existingState?.IsForward ?? true,
            Functions = functions
        };

        MarkLocomotiveFunctionCommand(address);
        PublishSnapshot();
    }

    /// <inheritdoc />
    public async Task SetAllLocomotiveFunctionsOffAsync(int address, CancellationToken cancellationToken = default)
    {
        await _z21.SetAllLocoFunctionsOffAsync(address, cancellationToken).ConfigureAwait(false);

        // Reflect the commanded all-off state in the runtime model so consumers (and the next
        // snapshot) see Functions=0 immediately, instead of stale decoder bits from earlier info.
        var existingState = _locomotiveStates.TryGetValue(address, out var current) ? current : null;
        _locomotiveStates[address] = new Contracts.Runtime.LocomotiveRuntimeSnapshot
        {
            Address = address,
            Speed = existingState?.Speed ?? 0,
            IsForward = existingState?.IsForward ?? true,
            Functions = 0
        };

        MarkLocomotiveFunctionCommand(address);
        PublishSnapshot();
    }

    private void MarkLocomotiveFunctionCommand(int address)
    {
        _lastLocomotiveFunctionCommandAt[address] = DateTimeOffset.UtcNow;
    }

    private void MarkLocomotiveDriveCommand(int address)
    {
        _lastLocomotiveDriveCommandAt[address] = DateTimeOffset.UtcNow;
    }

    /// <inheritdoc />
    public async Task RequestLocomotiveInfoAsync(int address, CancellationToken cancellationToken = default)
    {
        await _z21.GetLocoInfoAsync(address, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task AcknowledgeFailSafeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_isConnected)
        {
            return Task.CompletedTask;
        }

        _isOperatorAckRequired = false;
        _lastFailSafeReason = "Operator released the system for normal operation.";
        PublishSnapshot();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SimulateFeedbackAsync(int inPort, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var activeProjectId = _activeProjectContext?.ActiveProject.Id;
        if (activeProjectId is not { } expectedProjectId)
        {
            _statusText = "Error: No active project. Load or select a project first.";
            PublishRejectedSimulationStatusSnapshot();
            return Task.CompletedTask;
        }

        try
        {
            _inPortCounters.SimulateFeedback(inPort, expectedProjectId);
            _statusText = $"Simulated feedback for InPort {inPort}";
        }
        catch (Exception ex)
        {
            _statusText = $"Error: {ex.Message}";
        }

        PublishSnapshot();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ResetJourneyAsync(Guid journeyId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_activeProjectContext == null)
        {
            return Task.CompletedTask;
        }

        var journey = _activeProjectContext.ActiveProject.Journeys.FirstOrDefault(j => j.Id == journeyId);
        if (journey == null)
        {
            return Task.CompletedTask;
        }

        _activeProjectContext.JourneyManager.Reset(journey);
        _statusText = $"Journey '{journey.Name}' reset";
        PublishSnapshot();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task ResetInPortCountersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A failed load is not fatal here: resetting all counts replaces the unreadable saved state.
        await _inPortCounters.TryInitializeAsync(cancellationToken).ConfigureAwait(false);
        _inPortCounters.ResetAll();
        await _inPortCounters.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SetInPortCounterAsync(uint inPort, ulong value, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _inPortCounters.InitializeAsync(cancellationToken).ConfigureAwait(false);
        _inPortCounters.Set(inPort, value);
        await _inPortCounters.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ResetInPortCounterAsync(uint inPort, CancellationToken cancellationToken = default) =>
        SetInPortCounterAsync(inPort, 0, cancellationToken);

    /// <inheritdoc />
    private async Task SetSignalAspectAsync(SbSignal signal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signal);

        if (!signal.IsMultiplexed)
        {
            _logger.LogWarning(
                "Signal '{SignalName}' (ID: {SignalId}) is not marked as multiplexed. Configure IsMultiplexed=true.",
                signal.Name,
                signal.Id.ToString()[..8]);
            return;
        }

        if (string.IsNullOrEmpty(signal.MultiplexerArticleNumber))
        {
            _logger.LogWarning("Signal '{SignalName}': Multiplexer article number not configured.", signal.Name);
            return;
        }

        ApplySignalAspectToRuntime(signal);

        if (!_z21.IsConnected)
        {
            _logger.LogWarning("Signal '{SignalName}': Z21 not connected; skipping command send.", signal.Name);
            _statusText = $"Signal '{signal.Name}': {signal.SignalAspect} (Z21 offline)";
            PublishSnapshot();
            return;
        }

        try
        {
            var command = MultiplexerCommandResolver.Resolve(
                signal.BaseAddress,
                signal.MultiplexerArticleNumber,
                signal.MainSignalArticleNumber,
                signal.SignalAspect,
                _settings.SignalBox);

            // Warn if any signal aspect resolves to a pure deactivate command before optional polarity inversion.
            if (!command.OriginalActivate)
            {
                _logger.LogWarning(
                    "Signal '{SignalName}': Aspect {Aspect} mapped to Activate=false. " +
                    "This typically does not switch the Viessmann multiplexer; verify hardware behavior.",
                    signal.Name,
                    signal.SignalAspect);
            }

            await _z21.SetTurnoutAsync(
                    command.DccAddress,
                    command.Output,
                    command.Activate,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);

            _statusText = $"Signal '{signal.Name}' set: DCC address {command.DccAddress}, output {command.Output}, activate={command.Activate}";
            PublishSnapshot();
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning(ex, "Signal '{SignalName}': Multiplexer command could not be resolved.", signal.Name);
            PublishSnapshot();
        }
        catch (Exception ex)
        {
            _statusText = $"Signal error: {ex.Message}";
            PublishSnapshot();
            _logger.LogError(ex, "Failed to set signal aspect for '{SignalName}'", signal.Name);
            throw;
        }
    }

    private void ApplySignalAspectToRuntime(SbSignal signal)
    {
        if (_activeProjectContext?.ActiveProject.SignalBoxPlan?.FindElement(signal.Id) is SbSignal runtimeSignal)
        {
            runtimeSignal.SignalAspect = signal.SignalAspect;
        }
    }

    /// <inheritdoc />
    public async Task SetSignalAspectAsync(Guid signalId, SignalAspect signalAspect, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_activeProjectContext?.ActiveProject.SignalBoxPlan?.FindElement(signalId) is not SbSignal signal)
        {
            _logger.LogWarning("Signal aspect command skipped: signal {SignalId} is not active in the runtime project.", signalId);
            return;
        }

        signal.SignalAspect = signalAspect;
        await SetSignalAspectAsync(signal, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SendTurnoutCommandAsync(int decoderAddress, int output, bool activate, bool queue = false, CancellationToken cancellationToken = default)
    {
        if (!_z21.IsConnected)
        {
            _logger.LogWarning("Raw turnout command skipped because Z21 is not connected");
            _statusText = "Z21 not connected";
            PublishSnapshot();
            return;
        }

        await _z21.SetTurnoutAsync(decoderAddress, output, activate, queue, cancellationToken).ConfigureAwait(false);
        _statusText = $"Turnout set: DCC address {decoderAddress}, output {output}, activate={activate}, queue={queue}";
        PublishSnapshot();
    }

    /// <inheritdoc />
    public IReadOnlyList<Z21TrafficPacket> GetTrafficPackets()
    {
        return [.. (_z21.TrafficMonitor?.GetPackets() ?? Enumerable.Empty<Z21TrafficPacket>())];
    }

    /// <inheritdoc />
    public void ClearTrafficMonitor()
    {
        _z21.TrafficMonitor?.Clear();
    }

    /// <inheritdoc />
    public async Task RequestSystemStateAsync(CancellationToken cancellationToken = default)
    {
        if (_z21.IsConnected)
        {
            // Trigger a status request - this will update the snapshot via events
            await _z21.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

internal sealed record LocomotiveTrainRuntimeCapture(
    ActiveProjectContext Context, Project Definition, LocomotiveTrainReferenceResult Result);
