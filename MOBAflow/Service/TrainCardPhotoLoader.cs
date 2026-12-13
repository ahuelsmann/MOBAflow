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

    /// <summary>Returns whether the stored photo currently exists as a readable, non-empty file (no decoding).</summary>
    internal static bool HasReadablePhotoFile(string? relativePath) => TryResolveReadableFile(relativePath) is not null;

    /// <summary>
    /// Returns whether the stored photo is a readable file whose header an image decoder accepts,
    /// so a corrupt file is treated like a missing one. Safe on any thread; never throws.
    /// </summary>
    internal static bool HasDecodablePhoto(string? relativePath)
    {
        var bytes = TryReadPhotoBytes(relativePath);
        if (bytes is null)
        {
            return false;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                _ = writer.StoreAsync().AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
                writer.DetachStream();
            }

            stream.Seek(0);
            var decoder = BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false).GetAwaiter().GetResult();
            return decoder.PixelWidth > 0 && decoder.PixelHeight > 0;
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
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
    /// Decodes the current file content into a new, uncached image for the on-screen card so a replaced photo
    /// (same path) is shown exactly as printed. Must run on the UI thread; <see langword="null"/> when missing or unreadable.
    /// </summary>
    internal static BitmapImage? CreateScreenImage(string? relativePath)
    {
        var bytes = TryReadPhotoBytes(relativePath);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                _ = writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                writer.DetachStream();
            }

            stream.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = MaxDecodePixelWidth };
            image.SetSource(stream);
            return image;
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Decodes the stored photo on the UI thread; <see langword="null"/> when it is missing or unreadable.</summary>
    internal static async Task<LoadedPhoto?> LoadAsync(string? relativePath)
    {
        var bytes = TryReadPhotoBytes(relativePath);
        if (bytes is null)
        {
            return null;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = MaxDecodePixelWidth };
            await image.SetSourceAsync(stream);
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
