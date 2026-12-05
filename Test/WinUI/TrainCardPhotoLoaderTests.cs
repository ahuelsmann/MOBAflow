#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.WinUI;

using Moba.MOBAflow.Converter;
using Moba.MOBAflow.Service;

[TestFixture]
[NonParallelizable]
internal static class TrainCardPhotoLoaderTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("photos/locomotives/does-not-exist.jpg")]
    [TestCase("../../outside.jpg")]
    public static void TryReadPhotoBytes_ReturnsNullForMissingOrInvalidPathsWithoutThrowing(string? relativePath)
    {
        Assert.That(TrainCardPhotoLoader.TryReadPhotoBytes(relativePath), Is.Null);
    }

    [Test]
    public static void TryReadPhotoBytes_ReadsAStoredPhotoAndRejectsAnEmptyOne()
    {
        var root = Path.Combine(Path.GetTempPath(), "moba-card-photo-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "photos", "locomotives");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "ok.jpg"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(folder, "empty.jpg"), []);
            PhotoPathToImageConverter.SetPhotoBasePath(root);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(TrainCardPhotoLoader.TryReadPhotoBytes("photos/locomotives/ok.jpg"), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
                Assert.That(TrainCardPhotoLoader.TryReadPhotoBytes("photos/locomotives/empty.jpg"), Is.Null);
            }
        }
        finally
        {
            PhotoPathToImageConverter.SetPhotoBasePath(null);
            Directory.Delete(root, recursive: true);
        }
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("photos/locomotives/does-not-exist.jpg")]
    [TestCase("../../outside.jpg")]
    public static void HasReadablePhotoFile_IsFalseForMissingOrInvalidPaths(string? relativePath)
    {
        Assert.That(TrainCardPhotoLoader.HasReadablePhotoFile(relativePath), Is.False);
    }

    [Test]
    public static void HasReadablePhotoFile_IsTrueOnlyForANonEmptyStoredFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "moba-card-photo-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "photos", "locomotives");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "ok.jpg"), [1, 2, 3, 4]);
            File.WriteAllBytes(Path.Combine(folder, "empty.jpg"), []);
            PhotoPathToImageConverter.SetPhotoBasePath(root);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(TrainCardPhotoLoader.HasReadablePhotoFile("photos/locomotives/ok.jpg"), Is.True);
                Assert.That(TrainCardPhotoLoader.HasReadablePhotoFile("photos/locomotives/empty.jpg"), Is.False);
            }

            File.Delete(Path.Combine(folder, "ok.jpg"));
            Assert.That(TrainCardPhotoLoader.HasReadablePhotoFile("photos/locomotives/ok.jpg"), Is.False);
        }
        finally
        {
            PhotoPathToImageConverter.SetPhotoBasePath(null);
            Directory.Delete(root, recursive: true);
        }
    }
}
#endif
