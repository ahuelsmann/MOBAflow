// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service;

using Domain;
using Common.Events;

using Interface;
using Moba.Feedback.Base;

using Sound;
using Speech.Base;

/// <summary>
/// Provides execution context for workflow actions.
/// Contains dependencies and state information needed during action execution.
/// Platform-independent: No UI thread dispatching.
/// </summary>
public class ActionExecutionContext
{
    /// <summary>Gets the event that triggered this invocation.</summary>
    public IEvent? SourceEvent { get; init; }

    /// <summary>Gets the accepted feedback observation that triggered this invocation, if any.</summary>
    public FeedbackCountedObservation? SourceFeedback { get; init; }

    /// <summary>Gets the event definition or assignment identifier.</summary>
    public Guid? SourceEventDefinitionId { get; init; }

    /// <summary>
    /// Z21 command station interface for sending commands.
    /// </summary>
    public required IZ21 Z21 { get; init; }

    /// <summary>
    /// Speaker engine for text-to-speech announcements.
    /// Optional: May be null if audio is not configured.
    /// </summary>
    public ISpeechOutput? SpeechOutput { get; init; }

    /// <summary>
    /// Sound player for audio file playback.
    /// Optional: May be null if audio is not configured.
    /// </summary>
    public ISoundPlayer? SoundPlayer { get; init; }

    /// <summary>
    /// Current project context for workflow actions that need project-level configuration.
    /// </summary>
    public Project? CurrentProject { get; set; }

    /// <summary>
    /// Current journey context for workflow actions triggered by JourneyManager.
    /// </summary>
    public Journey? CurrentJourney { get; set; }

    /// <summary>
    /// Current journey session state for workflow actions triggered by JourneyManager.
    /// </summary>
    public JourneySessionState? CurrentJourneySessionState { get; set; }

    /// <summary>
    /// Current station context for template replacements in announcements.
    /// Set by JourneyManager when workflow is triggered at a station.
    /// </summary>
    public Station? CurrentStation { get; set; }

    public Platform? CurrentPlatform { get; set; }

    /// <summary>
    /// Journey template text for {JourneyName} placeholder in announcements.
    /// Set by JourneyManager when workflow is triggered during a journey.
    /// </summary>
    public string? JourneyTemplateText { get; set; }

    /// <summary>
    /// Current station index within the active journey (1-based).
    /// Optional and used for announcement placeholder rendering.
    /// </summary>
    public int? CurrentStationIndex { get; set; }

    /// <summary>Gets or sets the one-based feedback input that triggered the workflow.</summary>
    public uint? FeedbackInPort { get; set; }

    /// <summary>Applies a stop action through the owning journey run's cancellation and notification boundary.</summary>
    public Func<JourneyStopTransition, JourneyStopTransitionResult>? ApplyJourneyStopTransition { get; init; }
}

/// <summary>
/// Per-workflow mutable state used to create an isolated action execution context.
/// </summary>
public sealed class ActionExecutionContextState
{
    /// <summary>Gets the event that triggered this invocation.</summary>
    public IEvent? SourceEvent { get; init; }

    /// <summary>Gets the accepted feedback observation that triggered this invocation, if any.</summary>
    public FeedbackCountedObservation? SourceFeedback { get; init; }

    /// <summary>Gets the event definition or assignment identifier.</summary>
    public Guid? SourceEventDefinitionId { get; init; }

    public Project? CurrentProject { get; init; }

    public Journey? CurrentJourney { get; init; }

    public JourneySessionState? CurrentJourneySessionState { get; init; }

    public Station? CurrentStation { get; init; }

    public Platform? CurrentPlatform { get; init; }

    public string? JourneyTemplateText { get; init; }

    public int? CurrentStationIndex { get; init; }

    /// <summary>Gets the one-based feedback input that triggered the workflow.</summary>
    public uint? FeedbackInPort { get; init; }

    /// <summary>Optional active-run boundary for stop actions.</summary>
    public Func<JourneyStopTransition, JourneyStopTransitionResult>? ApplyJourneyStopTransition { get; init; }
}

/// <summary>
/// Creates isolated action execution contexts for individual workflow runs.
/// </summary>
public sealed class ActionExecutionContextFactory(ActionExecutionContext services)
{
    /// <summary>Copies invocation fields into a new context while sharing service dependencies.</summary>
    public ActionExecutionContext CreateForExecution() => Create(new ActionExecutionContextState
    {
        SourceEvent = services.SourceEvent,
        SourceFeedback = services.SourceFeedback,
        SourceEventDefinitionId = services.SourceEventDefinitionId,
        CurrentProject = services.CurrentProject,
        CurrentJourney = services.CurrentJourney,
        CurrentJourneySessionState = services.CurrentJourneySessionState,
        CurrentStation = services.CurrentStation,
        CurrentPlatform = services.CurrentPlatform,
        JourneyTemplateText = services.JourneyTemplateText,
        CurrentStationIndex = services.CurrentStationIndex,
        FeedbackInPort = services.FeedbackInPort,
        ApplyJourneyStopTransition = services.ApplyJourneyStopTransition
    });

    public ActionExecutionContext Create(ActionExecutionContextState? state = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        return new ActionExecutionContext
        {
            SourceEvent = state?.SourceEvent,
            SourceFeedback = state?.SourceFeedback,
            SourceEventDefinitionId = state?.SourceEventDefinitionId,
            Z21 = services.Z21,
            SpeechOutput = services.SpeechOutput,
            SoundPlayer = services.SoundPlayer,
            CurrentProject = state?.CurrentProject,
            CurrentJourney = state?.CurrentJourney,
            CurrentJourneySessionState = state?.CurrentJourneySessionState,
            CurrentStation = state?.CurrentStation,
            CurrentPlatform = state?.CurrentPlatform,
            JourneyTemplateText = state?.JourneyTemplateText,
            CurrentStationIndex = state?.CurrentStationIndex,
            FeedbackInPort = state?.FeedbackInPort,
            ApplyJourneyStopTransition = state?.ApplyJourneyStopTransition
        };
    }
}
