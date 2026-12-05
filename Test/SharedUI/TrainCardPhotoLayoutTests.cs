// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.SharedUI.Service;

[TestFixture]
internal static class TrainCardPhotoLayoutTests
{
    [Test]
    public static void Fit_ScalesLandscapePhotoToWidthAndKeepsAspectRatio()
    {
        var size = TrainCardPhotoLayout.Fit(2000, 1000, 400, 300);

        Assert.That(size, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(size!.Value.Width, Is.EqualTo(400).Within(0.001));
            Assert.That(size.Value.Height, Is.EqualTo(200).Within(0.001));
        }
    }

    [Test]
    public static void Fit_BoundsTallPhotoByHeight()
    {
        var size = TrainCardPhotoLayout.Fit(1000, 4000, 400, 100);

        Assert.That(size, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(size!.Value.Width, Is.EqualTo(25).Within(0.001));
            Assert.That(size.Value.Height, Is.EqualTo(100).Within(0.001));
        }
    }

    [Test]
    public static void Fit_NeverUpscalesSmallPhoto()
    {
        var size = TrainCardPhotoLayout.Fit(100, 50, 400, 300);

        Assert.That(size, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(size!.Value.Width, Is.EqualTo(100).Within(0.001));
            Assert.That(size.Value.Height, Is.EqualTo(50).Within(0.001));
        }
    }

    [TestCase(0, 100, 400, 100)]
    [TestCase(100, 0, 400, 100)]
    [TestCase(-1, 100, 400, 100)]
    [TestCase(double.NaN, 100, 400, 100)]
    [TestCase(100, 100, 0, 100)]
    [TestCase(100, 100, 400, double.PositiveInfinity)]
    public static void Fit_ReturnsNullForInvalidGeometry(double pw, double ph, double mw, double mh)
    {
        Assert.That(TrainCardPhotoLayout.Fit(pw, ph, mw, mh), Is.Null);
    }

    [Test]
    public static void PrintMaxHeightDip_IsThirtyFiveMillimeters()
    {
        Assert.That(TrainCardPhotoLayout.PrintMaxHeightDip, Is.EqualTo(35.0 / 25.4 * 96.0).Within(0.001));
    }

    [Test]
    public static void ResolvePrintMaxHeightDip_KeepsThirtyFiveMillimetersOnRoomyPages()
    {
        Assert.That(TrainCardPhotoLayout.ResolvePrintMaxHeightDip(1000, 4), Is.EqualTo(TrainCardPhotoLayout.PrintMaxHeightDip).Within(0.001));
    }

    [Test]
    public static void ResolvePrintMaxHeightDip_ClampsToTheChunkBudgetMinusSpacingOnSmallPages()
    {
        Assert.That(TrainCardPhotoLayout.ResolvePrintMaxHeightDip(60, 4), Is.EqualTo(56).Within(0.001));
    }

    [TestCase(4, 4)]
    [TestCase(3, 4)]
    [TestCase(0, 4)]
    [TestCase(double.NaN, 4)]
    [TestCase(100, double.NaN)]
    public static void ResolvePrintMaxHeightDip_ReturnsZeroWhenNothingFits(double budget, double spacing)
    {
        var max = TrainCardPhotoLayout.ResolvePrintMaxHeightDip(budget, spacing);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(max, Is.Zero);
            Assert.That(TrainCardPhotoLayout.Fit(800, 600, 500, max), Is.Null);
        }
    }
}
