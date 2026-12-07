// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Events;

using Domain;

using Interface;

/// <summary>
/// Isolated <see cref="IWorkflowEffectAdapter"/> that captures validated workflow action intents
/// with zero filesystem probes, processes, audio synthesis, display calls, or network I/O.
/// </summary>
internal sealed class RecordingWorkflowEffectAdapter(
    AutomationTraceRecorder recorder,
    Func<Guid, Guid?>? inputIdResolver = null) : IWorkflowEffectAdapter
{
    private const string RedactedArgumentsMarker = "ArgumentsRedacted";
    private readonly AutomationTraceRecorder _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
    private readonly Func<Guid, Guid?>? _inputIdResolver = inputIdResolver;

    public Task ExecuteAsync(WorkflowEffectRequest request, ActionExecutionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var (workflowId, action) = ResolveWorkflowAndAction(request.ActionId, context.CurrentProject);
        var journeyId = context.CurrentJourney?.Id;
        var inPort = context.FeedbackInPort;
        var correlationId = context.SourceEvent is FeedbackReceivedEvent fb ? fb.CorrelationId : Guid.Empty;
        var inputId = correlationId != Guid.Empty ? _inputIdResolver?.Invoke(correlationId) : null;

        var effect = ProjectSafeEffect(request, workflowId, action, journeyId, inPort);
        _recorder.TryRecord(
            correlationId,
            (seq, ticks, ts, corr) => new AutomationTraceEntry
            {
                Sequence = seq,
                VirtualTicks = ticks,
                TimestampUtc = ts,
                CorrelationId = corr,
                Kind = AutomationTraceEntryKind.EffectRecorded,
                InputId = inputId,
                JourneyId = journeyId,
                WorkflowId = workflowId,
                ActionId = request.ActionId,
                InPort = inPort,
                Effect = effect
            });

        return Task.CompletedTask;
    }

    private static AutomationRecordedEffect ProjectSafeEffect(
        WorkflowEffectRequest request,
        Guid? workflowId,
        WorkflowAction? action,
        Guid? journeyId,
        uint? inPort) => request switch
        {
            WorkflowCommandEffectRequest cmd => new AutomationRecordedEffect
            {
                Kind = AutomationEffectKind.Command,
                WorkflowId = workflowId,
                ActionId = cmd.ActionId,
                ActionName = cmd.ActionName,
                JourneyId = journeyId,
                InPort = inPort,
                Address = action?.Command?.Address,
                Speed = action?.Command?.Speed,
                Direction = action?.Command?.Direction,
                CommandByteCount = cmd.Bytes.Length
            },
            WorkflowAudioEffectRequest audio => new AutomationRecordedEffect
            {
                Kind = AutomationEffectKind.Audio,
                WorkflowId = workflowId,
                ActionId = audio.ActionId,
                ActionName = audio.ActionName,
                JourneyId = journeyId,
                InPort = inPort,
                SanitizedPath = SanitizePath(audio.FilePath)
            },
            WorkflowAnnouncementEffectRequest announcement => new AutomationRecordedEffect
            {
                Kind = AutomationEffectKind.Announcement,
                WorkflowId = workflowId,
                ActionId = announcement.ActionId,
                ActionName = announcement.ActionName,
                JourneyId = journeyId,
                InPort = inPort,
                RenderedText = announcement.RenderedText,
                StationIndex = announcement.StationIndex
            },
            WorkflowScriptEffectRequest script => new AutomationRecordedEffect
            {
                Kind = AutomationEffectKind.Script,
                WorkflowId = workflowId,
                ActionId = script.ActionId,
                ActionName = script.ActionName,
                JourneyId = journeyId,
                InPort = inPort,
                SanitizedPath = SanitizePath(script.ScriptPath),
                ArgumentsRedacted = true,
                RedactionMarker = RedactedArgumentsMarker
            },
            WorkflowSignalEffectRequest signal => new AutomationRecordedEffect
            {
                Kind = AutomationEffectKind.SignalAspect,
                WorkflowId = workflowId,
                ActionId = signal.ActionId,
                ActionName = signal.ActionName,
                JourneyId = journeyId,
                InPort = inPort,
                SignalAspect = signal.Aspect,
                Address = signal.Command.DccAddress,
                DccOutput = signal.Command.Output,
                SignalActivate = signal.Command.Activate
            },
            WorkflowDisplayEffectRequest display => new AutomationRecordedEffect
            {
                Kind = AutomationEffectKind.Display,
                WorkflowId = workflowId,
                ActionId = display.ActionId,
                ActionName = display.ActionName,
                JourneyId = journeyId,
                InPort = inPort,
                DisplayDeviceId = display.DisplayDeviceId,
                ClearBeforeRender = display.ClearBeforeRender
            },
            _ => throw new NotSupportedException($"Unsupported workflow effect request type '{request.GetType().Name}'.")
        };

    private static (Guid? WorkflowId, WorkflowAction? Action) ResolveWorkflowAndAction(Guid actionId, Project? project)
    {
        if (project is null)
        {
            return (null, null);
        }

        foreach (var workflow in project.Workflows)
        {
            var action = workflow.Actions.FirstOrDefault(a => a.Id == actionId);
            if (action is not null)
            {
                return (workflow.Id, action);
            }
        }

        return (null, null);
    }

    internal static string SanitizePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim();
        var normalized = trimmed.Replace('\\', '/');
        if (normalized.Contains(':', StringComparison.Ordinal)
            || normalized.StartsWith('/')
            || normalized.Contains("..", StringComparison.Ordinal)
            || Path.IsPathRooted(trimmed))
        {
            var lastSlash = normalized.LastIndexOf('/');
            if (lastSlash >= 0)
            {
                return normalized[(lastSlash + 1)..];
            }

            var lastColon = normalized.LastIndexOf(':');
            return lastColon >= 0 ? normalized[(lastColon + 1)..] : normalized;
        }

        return normalized;
    }
}
