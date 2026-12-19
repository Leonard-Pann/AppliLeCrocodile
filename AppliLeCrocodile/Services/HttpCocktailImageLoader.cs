using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PictureSharp;
using PictureSharp.Formats.Jxl;

namespace AppliLeCrocodile.Services;

public sealed class HttpCocktailImageLoader(CocktailApiClient api, string cacheDirectory, TimeProvider clock) : ICocktailImageLoader
{
    private readonly CocktailPhotoCache cache = new CocktailPhotoCache(cacheDirectory, clock);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new(StringComparer.Ordinal);

    public Task<Bitmap?> LoadAsync(string cocktailId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cocktailId);
        return Task.Run(async () =>
        {
            // Concurrent views share a download, but each owns its own disposable bitmap.
            SemaphoreSlim gate = gates.GetOrAdd(cocktailId, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Bitmap? cached = cache.TryRead(cocktailId, cancellationToken);
                return cached ?? await DownloadAsync(cocktailId, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }, cancellationToken);
    }

    private async Task<Bitmap?> DownloadAsync(string cocktailId, CancellationToken cancellationToken)
    {
        string path = $"api/v1/cocktails/{Uri.EscapeDataString(cocktailId)}/photo";
        Task<Bitmap?> ReadAsync(HttpResponseMessage response, CancellationToken token)
        {
            return ReadPhotoAsync(cocktailId, response, token);
        }

        try
        {
            return await api.SendAsync(HttpMethod.Get, path, null, "image/jxl, image/jpeg", ReadAsync, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ImageFormatException or NotSupportedException)
        {
            // Preserve the JPEG fallback when a JXL replacement cannot be decoded.
            Bitmap? jpeg = await api.SendAsync(HttpMethod.Get, path + "?jpegOnly=true", null, "image/jpeg",
                ReadAsync, cancellationToken).ConfigureAwait(false);
            return jpeg ?? throw new InvalidDataException("No usable JPEG fallback is available.", exception);
        }
    }

    private async Task<Bitmap?> ReadPhotoAsync(string cocktailId, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        string? mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (response.StatusCode != HttpStatusCode.OK || mediaType is not ("image/jpeg" or "image/jxl"))
        {
            throw new InvalidDataException("The photo endpoint returned an unexpected response.");
        }

        // Avalonia needs a seekable input. Bound the encoded buffer even for chunked responses.
        await response.Content.LoadIntoBufferAsync(CocktailPhotoCache.MaximumPhotoBytes, cancellationToken).ConfigureAwait(false);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        bool jpegXl = mediaType == "image/jxl";
        Bitmap bitmap = CocktailPhotoDecoder.Decode(stream, jpegXl, cancellationToken);
        try
        {
            await cache.TryWriteAsync(cocktailId, jpegXl, stream, cancellationToken).ConfigureAwait(false);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}

internal static class CocktailPhotoDecoder
{
    private const int PhotoWidth = 900;

    public static Bitmap Decode(Stream stream, bool jpegXl, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return jpegXl ? DecodeJpegXl(stream, cancellationToken) : Bitmap.DecodeToWidth(stream, PhotoWidth);
    }

    private static unsafe Bitmap DecodeJpegXl(Stream stream, CancellationToken cancellationToken)
    {
        using Image image = Image.Load(stream, JpegXlOptions.Value, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        // Avalonia copies the RGBA pixels before the source buffer is unpinned and disposed.
        PixelSize size = new PixelSize(image.Width, image.Height);
        Vector dpi = new Vector(96, 96);
        fixed (byte* pixels = image.GetPixelByteSpan())
        {
            return new Bitmap(PixelFormats.Rgba8888, AlphaFormat.Unpremul, (IntPtr)pixels, size, dpi, image.Width * 4);
        }
    }

    private static readonly Lazy<DecoderOptions> JpegXlOptions = new Lazy<DecoderOptions>(() => new DecoderOptions
    {
        Configuration = ImageConfiguration.Default.ToBuilder().AddFormat(new JxlFormat()).Build(),
        FirstFrameOnly = true,
        ApplyExifOrientation = true,
        MaxDegreeOfParallelism = OperatingSystem.IsBrowser() ? 1 : -1,
        TargetSize = new(PhotoWidth, 0)
    });
}
