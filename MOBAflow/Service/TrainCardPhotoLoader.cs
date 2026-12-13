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
/// Every failure (missing, empty, oversized, unreadable or undecodable file) yields <see langword="null"/>, never an exception.
/// </summary>
internal static class TrainCardPhotoLoader
{
    private const long MaxPhotoBytes = 25L * 1024 * 1024;
    private const int MaxDecodePixelWidth = 1200;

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
    /// Reads the stored photo once and proves it can be decoded, entirely off the calling (UI) thread. The pixels are
    /// really decoded (scaled down to the display width, which keeps memory bounded), so a valid header with damaged
    /// or cut-off pixel data counts as no photo. Returns the validated file bytes, or <see langword="null"/> when the
    /// photo is missing, unreadable or undecodable.
    /// </summary>
    /// <param name="relativePath">The stored relative photo path.</param>
    /// <param name="cancellationToken">Cancels the load, for example when the dialog closes.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    internal static Task<byte[]?> ReadDecodablePhotoBytesAsync(string? relativePath, CancellationToken cancellationToken) =>
        Task.Run(async () =>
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

                var scale = Math.Min(1d, (double)MaxDecodePixelWidth / decoder.PixelWidth);
                var transform = new BitmapTransform
                {
                    ScaledWidth = Math.Max(1u, (uint)(decoder.PixelWidth * scale)),
                    ScaledHeight = Math.Max(1u, (uint)(decoder.PixelHeight * scale))
                };
                _ = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        transform,
                        ExifOrientationMode.IgnoreExifOrientation,
                        ColorManagementMode.DoNotColorManage)
                    .AsTask(cancellationToken)
                    .ConfigureAwait(false);
                return bytes;
            }
            catch (Exception ex) when (ex is COMException or IOException or ArgumentException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
            {
                return null;
            }
        }, cancellationToken);

    /// <summary>
    /// Creates a new, uncached image from validated photo bytes so a replaced photo (same path) is shown exactly as
    /// printed. Awaits the decode without blocking; call it on the UI thread. <see langword="null"/> when it fails.
    /// </summary>
    internal static async Task<BitmapImage?> CreateImageAsync(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var loaded = await DecodeAsync(bytes).ConfigureAwait(true);
        return loaded?.Image;
    }

    /// <summary>Decodes the stored photo; the file is read and validated off the UI thread. <see langword="null"/> when it is missing or unreadable.</summary>
    internal static async Task<LoadedPhoto?> LoadAsync(string? relativePath)
    {
        var bytes = await ReadDecodablePhotoBytesAsync(relativePath, CancellationToken.None).ConfigureAwait(true);
        return bytes is null ? null : await DecodeAsync(bytes).ConfigureAwait(true);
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

    private static async Task<LoadedPhoto?> DecodeAsync(byte[] bytes)
    {
        try
        {
            using var stream = await CreateStreamAsync(bytes).ConfigureAwait(true);
            var image = new BitmapImage { DecodePixelWidth = MaxDecodePixelWidth };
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
