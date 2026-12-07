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

        var workflowId = ResolveWorkflowId(request.ActionId, context.CurrentProject);
        var journeyId = context.CurrentJourney?.Id;
        var inPort = context.FeedbackInPort;
        var correlationId = context.SourceEvent is FeedbackReceivedEvent fb ? fb.CorrelationId : Guid.Empty;
        var inputId = correlationId != Guid.Empty ? _inputIdResolver?.Invoke(correlationId) : null;

        var effect = ProjectSafeEffect(request, workflowId, context.CurrentProject, journeyId, inPort);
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
        Project? project,
        Guid? journeyId,
        uint? inPort) => request switch
        {
            WorkflowCommandEffectRequest cmd => BuildCommandEffect(cmd, workflowId, project, journeyId, inPort),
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

    private static AutomationRecordedEffect BuildCommandEffect(
        WorkflowCommandEffectRequest cmd,
        Guid? workflowId,
        Project? project,
        Guid? journeyId,
        uint? inPort)
    {
        int? decodedAddress = null;
        int? decodedSpeed = null;
        string? decodedDirection = null;
        Guid? locomotiveId = null;
        Guid[] matchingLocos = [];

        if (TryDecodeZ21LocoDrive(cmd.Bytes.Span, out var address, out var speed, out var direction))
        {
            decodedAddress = address;
            decodedSpeed = speed;
            decodedDirection = direction;
            if (project is not null && address > 0)
            {
                matchingLocos = project.Locomotives
                    .Where(l => l.DigitalAddress == (uint)address)
                    .Select(l => l.Id)
                    .Distinct()
                    .ToArray();
                locomotiveId = matchingLocos.Length == 1 ? matchingLocos[0] : null;
            }
        }

        return new AutomationRecordedEffect
        {
            Kind = AutomationEffectKind.Command,
            WorkflowId = workflowId,
            ActionId = cmd.ActionId,
            ActionName = cmd.ActionName,
            JourneyId = journeyId,
            InPort = inPort,
            LocomotiveId = locomotiveId,
            Address = decodedAddress,
            Speed = decodedSpeed,
            Direction = decodedDirection,
            CommandByteCount = cmd.Bytes.Length,
            ContributingLocomotiveIds = locomotiveId is { } id ? [id] : []
        };
    }

    private static bool TryDecodeZ21LocoDrive(
        ReadOnlySpan<byte> bytes,
        out int address,
        out int speed,
        out string direction)
    {
        // Z21 LAN_X_SET_LOCO_DRIVE (10 bytes): [0..1]=0x0A,0x00; [2..3]=0x40,0x00; [4]=0xE4; [5]=0x10..0x13; [6..7]=addr; [8]=RVVVVVVV; [9]=XOR(4..8).
        if (bytes.Length == 10
            && bytes[0] == 0x0A
            && bytes[1] == 0x00
            && bytes[2] == 0x40
            && bytes[3] == 0x00
            && bytes[4] == 0xE4
            && bytes[5] is >= 0x10 and <= 0x13
            && bytes[9] == (byte)(bytes[4] ^ bytes[5] ^ bytes[6] ^ bytes[7] ^ bytes[8]))
        {
            address = (bytes[6] & 0xC0) == 0xC0
                ? ((bytes[6] & 0x3F) << 8) | bytes[7]
                : (bytes[6] << 8) | bytes[7];
            speed = bytes[8] & 0x7F;
            direction = (bytes[8] & 0x80) != 0 ? "Forward" : "Backward";
            return true;
        }

        address = 0;
        speed = 0;
        direction = string.Empty;
        return false;
    }

    private static Guid? ResolveWorkflowId(Guid actionId, Project? project)
    {
        if (project is null)
        {
            return null;
        }

        foreach (var workflow in project.Workflows)
        {
            if (workflow.Actions.Any(a => a.Id == actionId))
            {
                return workflow.Id;
            }
        }

        return null;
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
