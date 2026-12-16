// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Manager;

using Common.Events;
using Common.Extension;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;

using Service;

public sealed class PlatformManager : IPlatformManager
{
    private readonly SemaphoreSlim _processingLock = new(1, 1);
    private readonly IEventBus _eventBus;
    private readonly Station _station;
    private readonly Project _project;
    private readonly IWorkflowService _workflowService;
    private readonly ActionExecutionContextFactory _executionContextFactory;
    private readonly ILogger<PlatformManager> _logger;
    private readonly Dictionary<Guid, PlatformSessionState> _states = [];
    private readonly Guid _subscriptionId;
    private bool _disposed;

    public PlatformManager(
        IEventBus eventBus,
        Project project,
        Station station,
        IWorkflowService workflowService,
        ActionExecutionContext executionContext,
        ILogger<PlatformManager> logger)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(workflowService);
        ArgumentNullException.ThrowIfNull(executionContext);
        ArgumentNullException.ThrowIfNull(logger);

        _eventBus = eventBus;
        _project = project;
        _station = station;
        _workflowService = workflowService;
        _executionContextFactory = new ActionExecutionContextFactory(executionContext);
        _logger = logger;

        foreach (var platform in station.Platforms)
        {
            _states[platform.Id] = new PlatformSessionState
            {
                StationId = station.Id,
                PlatformId = platform.Id
            };
        }

        _subscriptionId = _eventBus.Subscribe<FeedbackReceivedEvent>(OnFeedbackReceived);
    }

    public event EventHandler<PlatformChangedEventArgs>? PlatformChanged;

    public IReadOnlyDictionary<Guid, PlatformSessionState> States => _states;

    public PlatformSessionState? GetState(Guid platformId) => _states.GetValueOrDefault(platformId);

    public void ResetAll()
    {
        foreach (var state in _states.Values)
        {
            state.Counter = 0;
            state.IsOccupied = false;
            state.LastFeedbackTime = null;
        }
    }

    private void OnFeedbackReceived(FeedbackReceivedEvent feedback)
    {
        ProcessFeedbackAsync(feedback)
            .Observe(ex => _logger.LogWarning(ex, "Platform feedback processing failed for InPort {InPort}", feedback.InPort));
    }

    public async Task ProcessFeedbackAsync(FeedbackReceivedEvent feedback)
    {
        ArgumentNullException.ThrowIfNull(feedback);
        if (_disposed)
        {
            return;
        }

        await _processingLock.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var platform in _station.Platforms)
            {
                if (platform.InPort == 0 || platform.InPort != feedback.InPort)
                {
                    continue;
                }

                await HandlePlatformFeedbackAsync(platform, feedback).ConfigureAwait(false);
            }
        }
        finally
        {
            _processingLock.Release();
        }
    }

    private async Task HandlePlatformFeedbackAsync(Platform platform, FeedbackReceivedEvent feedback)
    {
        if (!_states.TryGetValue(platform.Id, out var state))
        {
            state = new PlatformSessionState
            {
                StationId = _station.Id,
                PlatformId = platform.Id
            };
            _states[platform.Id] = state;
        }

        state.Counter++;
        state.IsOccupied = !state.IsOccupied;
        state.LastFeedbackTime = DateTime.Now;

        PlatformChanged?.Invoke(this, new PlatformChangedEventArgs
        {
            Station = _station,
            Platform = platform,
            SessionState = state
        });

        await ExecuteWorkflowAsync(platform, feedback).ConfigureAwait(false);
    }

    private async Task ExecuteWorkflowAsync(Platform platform, FeedbackReceivedEvent feedback)
    {
        if (!platform.WorkflowId.HasValue)
        {
            return;
        }

        var workflow = _project.Workflows.FirstOrDefault(workflow => workflow.Id == platform.WorkflowId.Value);
        if (workflow == null)
        {
            _logger.LogWarning("Workflow with ID {WorkflowId} not found", platform.WorkflowId.Value);
            return;
        }

        var executionContext = _executionContextFactory.Create(new ActionExecutionContextState
        {
            CurrentProject = _project,
            CurrentStation = _station,
            CurrentPlatform = platform,
            FeedbackInPort = (uint)feedback.InPort,
            SourceEvent = feedback
        });

        await _workflowService.ExecuteAsync(workflow, executionContext).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _eventBus.Unsubscribe(_subscriptionId);
        _processingLock.Dispose();
        _disposed = true;
    }
}
