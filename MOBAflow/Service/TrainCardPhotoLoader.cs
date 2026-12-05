// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Service;

using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using Moba.MOBAflow.Converter;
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

    /// <summary>Returns the bytes of the stored photo, or <see langword="null"/> when it cannot be read.</summary>
    internal static byte[]? TryReadPhotoBytes(string? relativePath)
    {
        try
        {
            var absolutePath = PhotoPathToImageConverter.TryResolveAbsolutePath(relativePath);
            if (string.IsNullOrWhiteSpace(absolutePath))
            {
                return null;
            }

            var info = new FileInfo(absolutePath);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxPhotoBytes)
            {
                return null;
            }

            return File.ReadAllBytes(absolutePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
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
