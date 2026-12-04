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
}
