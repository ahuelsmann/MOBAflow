// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Service;

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using Moba.MOBAflow.Converter;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

/// <summary>
/// Reads and decodes a stored locomotive photo for the printed train card.
/// Every read or decode failure (missing, empty, oversized, unreadable or undecodable file) yields <see langword="null"/>;
/// the only exception is <see cref="OperationCanceledException"/> when the caller cancels.
/// </summary>
internal static class TrainCardPhotoLoader
{
    private const long MaxPhotoBytes = 25L * 1024 * 1024;
    private const uint MaxDecodePixelSide = 1200;

    /// <summary>A photo whose file Windows imaging could decode, with its original pixel size.</summary>
    /// <param name="Bytes">The validated file content.</param>
    /// <param name="PixelWidth">The original pixel width.</param>
    /// <param name="PixelHeight">The original pixel height.</param>
    /// <param name="ValidatedByteCount">The size of the bounded pixel buffer that validation decoded.</param>
    internal sealed record ValidatedPhoto(byte[] Bytes, uint PixelWidth, uint PixelHeight, long ValidatedByteCount);

    /// <summary>A decoded photo with its decoded pixel size.</summary>
    internal sealed record LoadedPhoto(BitmapImage Image, double PixelWidth, double PixelHeight);

    /// <summary>Resolves the stored photo to an existing, non-empty file within the size limit, or <see langword="null"/>.</summary>
    private static string? TryResolveReadableFile(string? relativePath)
    {
        try
        {
            var absolutePath = PhotoPathToImageConverter.TryResolveAbsolutePath(relativePath);
            if (string.IsNullOrWhiteSpace(absolutePath))
            {
                return null;
            }

            var info = new FileInfo(absolutePath);
            return info.Exists && info.Length > 0 && info.Length <= MaxPhotoBytes ? absolutePath : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Returns the bytes of the stored photo, or <see langword="null"/> when it cannot be read.</summary>
    internal static byte[]? TryReadPhotoBytes(string? relativePath)
    {
        try
        {
            var absolutePath = TryResolveReadableFile(relativePath);
            return absolutePath is null ? null : File.ReadAllBytes(absolutePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Scales a pixel size down so that neither side exceeds the decode limit, keeping the aspect ratio and never
    /// upscaling. This bounds the decoded buffer (at most about 1200 x 1200 x 4 bytes) for any aspect ratio.
    /// </summary>
    internal static (uint Width, uint Height) GetBoundedDecodeSize(uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return (width, height);
        }

        var scale = Math.Min(1d, Math.Min((double)MaxDecodePixelSide / width, (double)MaxDecodePixelSide / height));
        return (Math.Max(1u, (uint)(width * scale)), Math.Max(1u, (uint)(height * scale)));
    }

    /// <summary>
    /// Reads the stored photo once and checks, entirely off the calling (UI) thread, that Windows imaging (WIC) can
    /// decode its pixels. The pixels are decoded into a bounded buffer (both sides capped, see
    /// <see cref="GetBoundedDecodeSize"/>), so a missing, unreadable, non-image or header-corrupt file counts as no
    /// photo. Known limit: WIC tolerates a file whose pixel data is cut off (it decodes what is present), so that
    /// case is not detected here; the dialog's ImageFailed handler is the remaining safety net.
    /// </summary>
    /// <param name="relativePath">The stored relative photo path.</param>
    /// <param name="cancellationToken">Cancels the load, for example when the dialog closes.</param>
    /// <returns>The validated photo, or <see langword="null"/> when it is missing, unreadable or undecodable.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled; this is the only exception thrown.</exception>
    internal static Task<ValidatedPhoto?> ReadDecodablePhotoBytesAsync(string? relativePath, CancellationToken cancellationToken) =>
        Task.Run<ValidatedPhoto?>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = TryReadPhotoBytes(relativePath);
            if (bytes is null)
            {
                return null;
            }

            try
            {
                using var stream = await CreateStreamAsync(bytes).ConfigureAwait(false);
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken).ConfigureAwait(false);
                if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
                {
                    return null;
                }

                var (scaledWidth, scaledHeight) = GetBoundedDecodeSize(decoder.PixelWidth, decoder.PixelHeight);
                var pixels = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        new BitmapTransform { ScaledWidth = scaledWidth, ScaledHeight = scaledHeight },
                        ExifOrientationMode.IgnoreExifOrientation,
                        ColorManagementMode.DoNotColorManage)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
                return new ValidatedPhoto(bytes, decoder.PixelWidth, decoder.PixelHeight, pixels.DetachPixelData().LongLength);
            }
            catch (Exception ex) when (ex is COMException or IOException or ArgumentException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
            {
                return null;
            }
        }, cancellationToken);

    /// <summary>
    /// Creates a new, uncached image from a validated photo so a replaced photo (same path) is shown exactly as
    /// printed. The decode is bounded on the dominant side. Awaits without blocking; call it on the UI thread.
    /// <see langword="null"/> when it fails.
    /// </summary>
    internal static async Task<BitmapImage?> CreateImageAsync(ValidatedPhoto photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        var loaded = await DecodeAsync(photo).ConfigureAwait(true);
        return loaded?.Image;
    }

    /// <summary>Decodes the stored photo; the file is read and validated off the UI thread. <see langword="null"/> when it is missing or unreadable.</summary>
    internal static async Task<LoadedPhoto?> LoadAsync(string? relativePath)
    {
        var photo = await ReadDecodablePhotoBytesAsync(relativePath, CancellationToken.None).ConfigureAwait(true);
        return photo is null ? null : await DecodeAsync(photo).ConfigureAwait(true);
    }

    private static async Task<InMemoryRandomAccessStream> CreateStreamAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                _ = await writer.StoreAsync().AsTask().ConfigureAwait(false);
                writer.DetachStream();
            }

            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static async Task<LoadedPhoto?> DecodeAsync(ValidatedPhoto photo)
    {
        try
        {
            using var stream = await CreateStreamAsync(photo.Bytes).ConfigureAwait(true);
            var image = new BitmapImage();

            // Bound the decoded size on the dominant side only; the other side follows from the aspect ratio.
            if (photo.PixelWidth >= photo.PixelHeight)
            {
                image.DecodePixelWidth = (int)Math.Min(photo.PixelWidth, MaxDecodePixelSide);
            }
            else
            {
                image.DecodePixelHeight = (int)Math.Min(photo.PixelHeight, MaxDecodePixelSide);
            }

            await image.SetSourceAsync(stream).AsTask().ConfigureAwait(true);
            return image.PixelWidth > 0 && image.PixelHeight > 0
                ? new LoadedPhoto(image, image.PixelWidth, image.PixelHeight)
                : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
}
