#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.WinUI;

using Moba.MOBAflow.Converter;
using Moba.MOBAflow.Service;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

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

    // 1x1 transparent PNG.
    private static readonly byte[] ValidPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static string CreatePhotoRoot(out string folder)
    {
        var root = Path.Combine(Path.GetTempPath(), "moba-card-photo-" + Guid.NewGuid().ToString("N"));
        folder = Path.Combine(root, "photos", "locomotives");
        Directory.CreateDirectory(folder);
        return root;
    }

    [Test]
    public static async Task ReadDecodablePhotoBytesAsync_ReturnsTheBytesOnlyForARealImage()
    {
        var root = CreatePhotoRoot(out var folder);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "real.png"), ValidPng).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(folder, "corrupt.jpg"), [1, 2, 3, 4, 5, 6, 7, 8]).ConfigureAwait(false);
            PhotoPathToImageConverter.SetPhotoBasePath(root);

            var real = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync("photos/locomotives/real.png", CancellationToken.None).ConfigureAwait(false);
            var corrupt = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync("photos/locomotives/corrupt.jpg", CancellationToken.None).ConfigureAwait(false);
            var missing = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync("photos/locomotives/missing.png", CancellationToken.None).ConfigureAwait(false);
            var none = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync(null, CancellationToken.None).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(real, Is.EqualTo(ValidPng));
                Assert.That(corrupt, Is.Null);
                Assert.That(missing, Is.Null);
                Assert.That(none, Is.Null);
            }
        }
        finally
        {
            PhotoPathToImageConverter.SetPhotoBasePath(null);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Documents a measured limit instead of claiming protection: the Windows imaging decoder tolerates a PNG that is cut
    /// off in the middle of its IDAT data (it decodes what is there and fills the rest), so such a file is still shown.
    /// Header corruption and non-image files are rejected (see the test above); a cut-off body is not detectable
    /// through the decoder, and the dialog's ImageFailed handler remains the safety net for decode failures.
    /// </summary>
    [TestCase(0.25)]
    [TestCase(0.5)]
    [TestCase(0.9)]
    public static async Task ReadDecodablePhotoBytesAsync_ATruncatedPng_IsToleratedByTheWicDecoder_KnownLimit(double keepFraction)
    {
        var root = CreatePhotoRoot(out var folder);
        try
        {
            // A valid PNG of incompressible noise, so the IDAT data is large; the file is cut in the middle of it.
            var full = await CreateNoisePngAsync(96, 96).ConfigureAwait(false);
            var truncated = full[..(int)(full.Length * keepFraction)];
            await File.WriteAllBytesAsync(Path.Combine(folder, "truncated.png"), truncated).ConfigureAwait(false);
            PhotoPathToImageConverter.SetPhotoBasePath(root);

            var result = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync("photos/locomotives/truncated.png", CancellationToken.None).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(full, Has.Length.GreaterThan(20000), "The fixture must have a large IDAT chunk.");
                Assert.That(truncated, Has.Length.LessThan(full.Length));
                Assert.That(result, Is.Not.Null, "Measured: WIC decodes a cut-off PNG body instead of failing.");
            }
        }
        finally
        {
            PhotoPathToImageConverter.SetPhotoBasePath(null);
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public static async Task ReadDecodablePhotoBytesAsync_ACancelledToken_ThrowsOperationCanceled()
    {
        var root = CreatePhotoRoot(out var folder);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "real.png"), ValidPng).ConfigureAwait(false);
            PhotoPathToImageConverter.SetPhotoBasePath(root);
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync().ConfigureAwait(false);

            Assert.That(
                async () => await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync("photos/locomotives/real.png", cts.Token).ConfigureAwait(false),
                Throws.InstanceOf<OperationCanceledException>());
        }
        finally
        {
            PhotoPathToImageConverter.SetPhotoBasePath(null);
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<byte[]> CreateNoisePngAsync(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        // Deterministic xorshift noise: incompressible, so the PNG has a large IDAT chunk.
        var state = 2463534242u;
        for (var i = 0; i < pixels.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            pixels[i] = (byte)state;
        }
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
#endif
