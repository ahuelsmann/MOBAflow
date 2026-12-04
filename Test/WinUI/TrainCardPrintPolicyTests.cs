#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.WinUI;

using System.Runtime.InteropServices;
using Moba.MOBAflow.Service;
using Moba.SharedUI.Interface;

[TestFixture]
internal static class TrainCardPrintPolicyTests
{
    private const double A5WidthDip = 148.0 / 25.4 * 96.0;
    private const double A5HeightDip = 210.0 / 25.4 * 96.0;

    private static readonly string[] ExpectedFailureOrder = ["finish", "failure"];

    // Marshal builds the COMException without a direct throw of a runtime-reserved type (CA2201).
    private static Exception CreateDriverFailure() => Marshal.GetExceptionForHR(unchecked((int)0x80070490))!;

    [Test]
    public static void IsIsoA5Portrait_TrustsMeasuredA5Dimensions()
    {
        Assert.That(TrainCardPrintPolicy.IsIsoA5Portrait(A5WidthDip, A5HeightDip), Is.True);
    }

    [TestCase(793.7, 1122.5, TestName = "A4 portrait")]
    [TestCase(A5HeightDip, A5WidthDip, TestName = "A5 landscape")]
    [TestCase(double.NaN, A5HeightDip, TestName = "non-finite width")]
    [TestCase(A5WidthDip, double.PositiveInfinity, TestName = "non-finite height")]
    public static void IsIsoA5Portrait_RejectsOtherMeasuredSizes(double width, double height)
    {
        Assert.That(TrainCardPrintPolicy.IsIsoA5Portrait(width, height), Is.False);
    }

    [Test]
    public static void CreateCallbackFailureResult_IsFailedAndKeepsMediaState()
    {
        var result = TrainCardPrintPolicy.CreateCallbackFailureResult("preparing the pages", true, "note");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(TrainCardPrintStatus.Failed));
            Assert.That(result.Message, Does.Contain("preparing the pages"));
            Assert.That(result.UsedRequestedA5Portrait, Is.True);
            Assert.That(result.MediaNote, Is.EqualTo("note"));
        }
    }

    [Test]
    public static void RunGuarded_ThrowingBody_RunsFinishThenOnFailureOnce()
    {
        var order = new List<string>();

        var ok = TrainCardPrintPolicy.RunGuarded(
            () => throw new InvalidOperationException("boom"),
            () => order.Add("finish"),
            _ => order.Add("failure"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ok, Is.False);
            Assert.That(order, Is.EqualTo(ExpectedFailureOrder));
        }
    }

    [Test]
    public static void RunGuarded_SuccessfulBody_RunsNeitherFinishNorOnFailure()
    {
        var calls = 0;

        var ok = TrainCardPrintPolicy.RunGuarded(() => { }, () => calls++, _ => calls++);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ok, Is.True);
            Assert.That(calls, Is.Zero);
        }
    }

    [TestCase(typeof(COMException))]
    [TestCase(typeof(InvalidOperationException))]
    [TestCase(typeof(ArgumentException))]
    [TestCase(typeof(NotSupportedException))]
    [TestCase(typeof(UnauthorizedAccessException))]
    public static void RunGuarded_ListedExceptionTypes_AreHandled(Type exceptionType)
    {
        var failures = 0;

        var ok = TrainCardPrintPolicy.RunGuarded(
            () => throw (Exception)Activator.CreateInstance(exceptionType)!,
            null,
            _ => failures++);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ok, Is.False);
            Assert.That(failures, Is.EqualTo(1));
        }
    }

    [Test]
    public static void RunGuarded_ThrowingFinish_DoesNotPreventOnFailure()
    {
        var failures = 0;

        TrainCardPrintPolicy.RunGuarded(
            () => throw CreateDriverFailure(),
            () => throw new NotSupportedException("finish"),
            _ => failures++);

        Assert.That(failures, Is.EqualTo(1));
    }

    [Test]
    public static void RunGuarded_UnlistedExceptionInBody_Propagates()
    {
        var failures = 0;

        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<FormatException>(() => TrainCardPrintPolicy.RunGuarded(
                () => throw new FormatException("bug"),
                null,
                _ => failures++));
            Assert.That(failures, Is.Zero);
        }
    }

    [Test]
    public static void RunGuarded_UnlistedExceptionInFinish_Propagates()
    {
        var failures = 0;

        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<FormatException>(() => TrainCardPrintPolicy.RunGuarded(
                () => throw CreateDriverFailure(),
                () => throw new FormatException("bug"),
                _ => failures++));
            Assert.That(failures, Is.Zero);
        }
    }

    [Test]
    public static void RunGuarded_SecondFailure_CompletesSessionOnlyOnce()
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = 0;

        for (var i = 0; i < 2; i++)
        {
            var stage = $"stage {i}";
            TrainCardPrintPolicy.RunGuarded(
                () => throw new InvalidOperationException(),
                null,
                _ =>
                {
                    if (completion.TrySetResult(stage))
                    {
                        accepted++;
                    }
                });
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(accepted, Is.EqualTo(1));
            Assert.That(completion.Task.Result, Is.EqualTo("stage 0"));
        }
    }
}
#endif
