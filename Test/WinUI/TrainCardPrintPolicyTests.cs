#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.WinUI;

using Moba.MOBAflow.Service;
using Moba.SharedUI.Interface;

[TestFixture]
internal static class TrainCardPrintPolicyTests
{
    private const double A5WidthDip = 148.0 / 25.4 * 96.0;
    private const double A5HeightDip = 210.0 / 25.4 * 96.0;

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
}
#endif
