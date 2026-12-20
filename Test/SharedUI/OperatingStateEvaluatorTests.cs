// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;

[TestFixture]
internal sealed class OperatingStateEvaluatorTests
{
    [TestCase("Speech: Unavailable", "Speech provider unavailable")]
    [TestCase("Speech: Check Failed", "Speech provider unavailable")]
    [TestCase("Speech: Announcement skipped", "Speech announcement skipped")]
    public void UnavailableSpeechDegradesTheConnectedOperatingState(string speechStatus, string expectedIssue)
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = true,
            SpeechHealthStatus = speechStatus
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.Degraded));
            Assert.That(presentation.DetailText, Does.Contain(expectedIssue));
        }
    }

    [Test]
    public void Evaluate_ReturnsFailSafe_WhenConnectionLostAfterSuccessfulConnect()
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = false,
            HasSeenSuccessfulZ21Connection = true,
            IsZ21Connecting = false,
            LastFailSafeReason = "Unexpected loss of the Z21 connection."
        });

        Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.FailSafe));
        Assert.That(presentation.IsFailSafeActive, Is.True);
        Assert.That(presentation.ShowInfoBar, Is.True);
    }

    [Test]
    public void Evaluate_ReturnsFailSafeRequiringOperatorRelease_WhenReconnectedWithOperatorAckLatched()
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = true,
            HasSeenSuccessfulZ21Connection = true,
            IsOperatorAckRequired = true
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.FailSafe));
            Assert.That(presentation.Text, Is.EqualTo("Fail-Safe Active"));
            Assert.That(presentation.DetailText, Is.EqualTo("Connection recovered. Explicit operator release is required."));
            Assert.That(presentation.ShowInfoBar, Is.True);
            Assert.That(presentation.InfoBarTitle, Is.EqualTo("Fail-safe mode active"));
            Assert.That(presentation.InfoBarMessage, Does.Contain("Critical control actions remain blocked"));
            Assert.That(presentation.IsFailSafeActive, Is.True);
            Assert.That(presentation.IsOperationalControlEnabled, Is.False);
        }
    }

    [Test]
    public void Evaluate_ReturnsDegraded_WhenRestApiUnreachable()
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = true,
            AutoStartWebApp = true,
            RestApiIsReachable = false
        });

        Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.Degraded));
        Assert.That(presentation.DetailText, Does.Contain("REST API not reachable"));
    }

    [TestCase(false, false, false, TrackPowerStateKind.Unknown, "Power: N/A", "\uE945", "Track power: Unknown (Z21 disconnected)", TestName = "{m}(disconnected, off, no short)")]
    [TestCase(false, true, false, TrackPowerStateKind.Unknown, "Power: N/A", "\uE945", "Track power: Unknown (Z21 disconnected)", TestName = "{m}(disconnected, on, no short)")]
    [TestCase(false, false, true, TrackPowerStateKind.Unknown, "Power: N/A", "\uE945", "Track power: Unknown (Z21 disconnected)", TestName = "{m}(disconnected, off, short)")]
    [TestCase(true, false, false, TrackPowerStateKind.Off, "Power: Off", "\uE945", "Track power: Off", TestName = "{m}(connected, off)")]
    [TestCase(true, true, false, TrackPowerStateKind.On, "Power: On", "\uE945", "Track power: On", TestName = "{m}(connected, on)")]
    [TestCase(true, true, true, TrackPowerStateKind.ShortCircuit, "Short Circuit", "\uEA39", "Track power: Short circuit detected (track power on)", TestName = "{m}(connected, short, power on)")]
    [TestCase(true, false, true, TrackPowerStateKind.ShortCircuit, "Short Circuit", "\uEA39", "Track power: Short circuit detected (track power off)", TestName = "{m}(connected, short, power off)")]
    public void EvaluateTrackPower_MapsConnectionPowerAndShortCircuit(
        bool isConnected,
        bool isTrackPowerOn,
        bool isShortCircuitActive,
        TrackPowerStateKind expectedState,
        string expectedText,
        string expectedGlyph,
        string expectedAccessibleName)
    {
        var presentation = OperatingStateEvaluator.EvaluateTrackPower(
            isConnected,
            isTrackPowerOn,
            isShortCircuitActive);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(presentation.State, Is.EqualTo(expectedState));
            Assert.That(presentation.StatusText, Is.EqualTo(expectedText));
            Assert.That(presentation.IconGlyph, Is.EqualTo(expectedGlyph));
            Assert.That(presentation.AccessibleName, Is.EqualTo(expectedAccessibleName));
            Assert.That(presentation.TooltipText, Is.Not.Empty);
            if (isConnected && isShortCircuitActive && isTrackPowerOn)
            {
                Assert.That(presentation.TooltipText, Does.Not.Contain("power is off"));
            }
        }
    }
}
