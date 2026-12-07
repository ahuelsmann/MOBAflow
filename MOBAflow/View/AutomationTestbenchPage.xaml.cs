// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.MOBAflow.View;

using Backend.Service.AutomationTestbench;

using Common.Extension;

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

using SharedUI.ViewModel;

using System.Globalization;

/// <summary>
/// Isolated Automation Testbench editor, playback control, and trace/comparison inspection page.
/// Code-behind owns only WinUI lifecycle subscription forwarding and visual text formatting.
/// </summary>
internal sealed partial class AutomationTestbenchPage
{
    private readonly ILogger<AutomationTestbenchPage> _logger;

    public AutomationTestbenchPage(
        AutomationTestbenchViewModel viewModel,
        ILogger<AutomationTestbenchPage> logger)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public AutomationTestbenchViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ViewModel.Activate(this);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ViewModel.DeactivateAsync(this).Observe(ex => LogDeactivationFailed(_logger, ex));
    }

    internal static bool InvertBool(bool value) => !value;

    internal static double EditableOpacity(bool canEdit) => canEdit ? 1.0 : 0.6;

    internal static string FormatVirtualClockLine(string virtualTimeText, double playbackSpeed) =>
        string.Format(CultureInfo.InvariantCulture, "Virtual time: {0} | Speed: {1:0.##}x", virtualTimeText, playbackSpeed);

    internal static string FormatControlErrorTitle(string? errorCode) =>
        string.IsNullOrWhiteSpace(errorCode) ? "Control error" : $"Control error ({errorCode})";

    internal static string FormatScenarioSummary(double playbackSpeed) =>
        string.Format(CultureInfo.InvariantCulture, "Speed {0:0.##}x", playbackSpeed);

    internal static string FormatCounterSeed(uint inPort, ulong count) =>
        string.Format(CultureInfo.InvariantCulture, "InPort {0}: {1}", inPort, count);

    internal static string FormatJourneySnapshot(Guid journeyId, bool isActive, int currentPos, string stopName) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1} | Stop #{2} ({3})",
            journeyId,
            isActive ? "Active" : "Inactive",
            currentPos + 1,
            stopName);

    internal static string FormatValidationIssue(string code, string fieldPath, string message) =>
        string.IsNullOrWhiteSpace(fieldPath)
            ? $"[{code}] {message}"
            : $"[{code}] {fieldPath}: {message}";

    internal static string FormatOutcomeGlyph(bool passed) => passed ? "\uE73E" : "\uE711";

    internal static string FormatOutcomeStatus(bool passed, string? label)
    {
        var verdict = passed ? "PASS" : "FAIL";
        return string.IsNullOrWhiteSpace(label) ? verdict : $"{verdict} — {label}";
    }

    internal static string FormatOutcomeDetails(
        string expectedSummary,
        string actualSummary,
        string? failureCode,
        long? firstRelatedSequence)
    {
        var baseText = $"Expected: {expectedSummary} | Actual: {actualSummary}";
        if (!string.IsNullOrWhiteSpace(failureCode))
        {
            baseText += $" | Code: {failureCode}";
        }

        if (firstRelatedSequence.HasValue)
        {
            baseText += string.Format(CultureInfo.InvariantCulture, " | Seq #{0}", firstRelatedSequence.Value);
        }

        return baseText;
    }

    internal static string FormatMismatchHeader(AutomationComparisonOutcome? mismatch)
    {
        if (mismatch is null)
        {
            return string.Empty;
        }

        var label = string.IsNullOrWhiteSpace(mismatch.Label) ? mismatch.ExpectationId.ToString("D") : mismatch.Label;
        var code = string.IsNullOrWhiteSpace(mismatch.FailureCode) ? "mismatch" : mismatch.FailureCode;
        var seq = mismatch.FirstRelatedSequence.HasValue
            ? string.Format(CultureInfo.InvariantCulture, " at seq #{0}", mismatch.FirstRelatedSequence.Value)
            : string.Empty;
        return $"{label} ({code}{seq})";
    }

    internal static string FormatMismatchDetail(AutomationComparisonOutcome? mismatch) =>
        mismatch is null
            ? string.Empty
            : $"Expected: {mismatch.ExpectedSummary} | Actual: {mismatch.ActualSummary}";

    internal static string FormatTraceEntry(
        long sequence,
        long virtualTicks,
        AutomationTraceEntryKind kind,
        uint? inPort,
        ulong? counterValue,
        Guid? workflowId,
        Guid? journeyId,
        AutomationRecordedEffect? effect)
    {
        var ms = (double)virtualTicks / TimeSpan.TicksPerMillisecond;
        var prefix = string.Format(CultureInfo.InvariantCulture, "#{0} @{1:0.###} ms [{2}]", sequence, ms, kind);

        if (effect is not null)
        {
            var detail = effect.Kind.ToString();
            if (!string.IsNullOrWhiteSpace(effect.RenderedText))
            {
                detail += $" \"{effect.RenderedText}\"";
            }
            else if (!string.IsNullOrWhiteSpace(effect.SanitizedPath))
            {
                detail += $" {effect.SanitizedPath}";
            }
            else if (effect.Address.HasValue)
            {
                detail += string.Format(CultureInfo.InvariantCulture, " addr={0}", effect.Address.Value);
            }

            return $"{prefix} {detail}";
        }

        if (inPort.HasValue && counterValue.HasValue)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} InPort {1} = {2}", prefix, inPort.Value, counterValue.Value);
        }

        if (inPort.HasValue)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} InPort {1}", prefix, inPort.Value);
        }

        if (workflowId.HasValue)
        {
            return $"{prefix} Workflow {workflowId.Value}";
        }

        if (journeyId.HasValue)
        {
            return $"{prefix} Journey {journeyId.Value}";
        }

        return prefix;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Automation testbench page deactivation failed")]
    private static partial void LogDeactivationFailed(ILogger logger, Exception exception);
}
