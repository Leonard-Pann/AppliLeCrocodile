using System.Net;
using System.Net.Http;
using AppliLeCrocodile.Infrastructure.Assets;
using AppliLeCrocodile.Models;
using AppliLeCrocodile.Services;
using AppliLeCrocodile.ViewModels;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace AppliLeCrocodile.Tests;

internal static class CocktailImageTests
{
    private static int assertions;

    public static async Task<int> RunAsync()
    {
        AvaloniaHeadlessPlatformOptions options = new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false };
        AppBuilder.Configure<Avalonia.Application>().UseHeadless(options).UseSkia().SetupWithoutStarting();
        Uri localFolder = new Uri("avares://AppliLeCrocodile/Assets/Images/Cocktails/");
        Check(!AssetLoader.GetAssets(localFolder, null).Any(), "No cocktail photos are shipped in the application.");
        DirectoryInfo directory = Directory.CreateTempSubdirectory("LeCrocodilePhotos-");
        try
        {
            await VerifyPhotosAsync(directory.FullName).ConfigureAwait(false);
            return assertions;
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task VerifyPhotosAsync(string directory)
    {
        Guid user = Guid.NewGuid();
        using PhotoHandler handler = new PhotoHandler();
        using HttpClient client = new HttpClient(handler);
        CocktailApiClient api = new CocktailApiClient(client, new Identity(user), new Settings());
        PhotoClock clock = new PhotoClock();
        HttpCocktailImageLoader loader = new HttpCocktailImageLoader(api, directory, clock);

        // These synthetic fixtures were encoded independently of the application decoder.
        using Bitmap? preferred = await loader.LoadAsync("SAMPLE", default).ConfigureAwait(false);
        Check(preferred?.PixelSize == new PixelSize(4, 2), "A lossless JXL must decode from the response body.");
        using MemoryStream output = new MemoryStream();
        preferred!.Save(output, PngBitmapEncoderOptions.Default);
        using SKBitmap pixels = SKBitmap.Decode(output.ToArray());
        Check(pixels.GetPixel(0, 0) == new SKColor(192, 46, 20), "Decoded pixels retain the original colors.");

        using Bitmap? scaled = await loader.LoadAsync("IT'S_WIDE", default).ConfigureAwait(false);
        Check(scaled?.PixelSize == new PixelSize(900, 600), "Lossy JXL scales proportionally to 900 pixels.");
        using Bitmap? wrapped = await loader.LoadAsync("WRAPPED", default).ConfigureAwait(false);
        Check(wrapped?.PixelSize == new PixelSize(4, 2), "A JPEG losslessly transcoded to a JXL container loads.");
        using Bitmap? fallback = await loader.LoadAsync("FALLBACK", default).ConfigureAwait(false);
        Check(fallback?.PixelSize == new PixelSize(900, 450), "A malformed JXL triggers a JPEG-only request.");

        using CocktailDetailViewModel missing = CreateDetail(loader, "MISSING");
        await missing.LoadImageAsync().ConfigureAwait(false);
        Check(missing.HasNoImage && !missing.HasImageError && !missing.IsLoadingImage,
            "An unavailable photo leaves only the original placeholder.");

        using CocktailDetailViewModel retry = CreateDetail(loader, "RETRY");
        Task loading = retry.LoadImageAsync();
        Check(retry.IsLoadingImage && !retry.HasNoImage && !retry.HasImageError, "Loading hides both placeholders.");
        await loading.ConfigureAwait(false);
        Check(retry.HasImageError && !retry.HasNoImage && !retry.IsLoadingImage && retry.ErrorMessage.Length == 0,
            "A network failure is distinct from a missing photo and does not change the favorite status.");
        await retry.LoadImageCommand.ExecuteAsync(null).ConfigureAwait(false);
        Check(retry.Image?.PixelSize == new PixelSize(900, 450) && !retry.HasImageError && !retry.IsLoadingImage,
            "Retry replaces the error with the JPEG.");
        using CocktailDetailViewModel serverError = CreateDetail(loader, "FAILED");
        await serverError.LoadImageAsync().ConfigureAwait(false);
        Check(serverError.HasImageError && !serverError.HasNoImage, "A server error is not an unavailable photo.");
        using CocktailDetailViewModel invalid = CreateDetail(loader, "INVALID");
        await invalid.LoadImageAsync().ConfigureAwait(false);
        Check(invalid.HasImageError && !invalid.HasNoImage, "Unexpected response formats are rejected.");

        using CocktailDetailViewModel closed = CreateDetail(loader, "SLOW");
        Task pending = closed.LoadImageAsync();
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        closed.Dispose();
        await pending.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Check(handler.Canceled && !closed.HasImageError && closed.Image is null, "Closing a detail cancels the photo request.");
        Check(handler.Requests.Count == 11, "Initial requests include the JPEG fallback and the retry.");
        Check(Directory.GetFiles(directory).Length == 5 && Directory.GetFiles(directory, "*.jpg").Length == 2,
            "Only decoded JPEGs and JXLs are stored. Missing, invalid, canceled and failed responses leave no files.");

        await VerifyCacheAsync(api, directory, clock, handler).ConfigureAwait(false);
        Check(handler.Requests.All(uri => uri.Scheme == "https"
            && uri.Query.Contains($"userId={user:D}", StringComparison.Ordinal)),
            "Every photo request, retry and fallback includes the persistent installation ID over HTTPS.");
    }

    private static async Task VerifyCacheAsync(CocktailApiClient api, string directory, PhotoClock clock, PhotoHandler handler)
    {
        int requests = handler.Requests.Count;
        handler.Offline = true;
        clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
        HttpCocktailImageLoader reopened = new HttpCocktailImageLoader(api, directory, clock);
        using Bitmap? cached = await reopened.LoadAsync("SAMPLE", default).ConfigureAwait(false);
        using Bitmap? jpeg = await reopened.LoadAsync("FALLBACK", default).ConfigureAwait(false);
        Check(cached?.PixelSize == new PixelSize(4, 2) && jpeg?.PixelSize == new PixelSize(900, 450)
            && handler.Requests.Count == requests, "Both formats survive a restart and work offline before expiry.");

        clock.Advance(TimeSpan.FromSeconds(1));
        using CocktailDetailViewModel expired = CreateDetail(reopened, "SAMPLE");
        await expired.LoadImageAsync().ConfigureAwait(false);
        requests++;
        Check(expired.HasImageError && expired.Image is null && handler.Requests.Count == requests,
            "Reading a photo does not extend its seven-day lifetime. Offline refresh cannot show the stale image.");
        Check(Directory.GetFiles(directory, "*.jxl").Length == 2, "The expired file is deleted even if refresh fails.");

        handler.Offline = false;
        handler.ReplaceSample = true;
        Bitmap?[] results = await Task.WhenAll(reopened.LoadAsync("SAMPLE", default), reopened.LoadAsync("SAMPLE", default))
            .ConfigureAwait(false);
        using Bitmap? refreshed = results[0];
        using Bitmap? concurrent = results[1];
        requests++;
        Check(handler.Requests.Count == requests && refreshed?.PixelSize == new PixelSize(900, 450)
            && concurrent?.PixelSize == refreshed.PixelSize && !ReferenceEquals(refreshed, concurrent),
            "Concurrent callers download one replacement and own independent bitmaps.");

        clock.Advance(TimeSpan.FromDays(2));
        using Bitmap? reused = await reopened.LoadAsync("SAMPLE", default).ConfigureAwait(false);
        Check(handler.Requests.Count == requests && reused is not null, "A downloaded replacement starts a new week.");
        using Bitmap? missing = await reopened.LoadAsync("MISSING", default).ConfigureAwait(false);
        requests++;
        Check(handler.Requests.Count == requests && missing is null, "Missing photos are requested again.");

        string corruptDirectory = Path.Combine(directory, "damaged");
        HttpCocktailImageLoader damaged = new HttpCocktailImageLoader(api, corruptDirectory, clock);
        using Bitmap? original = await damaged.LoadAsync("WRAPPED", default).ConfigureAwait(false);
        string path = Directory.GetFiles(corruptDirectory, "*.jxl").Single();
        await File.WriteAllBytesAsync(path, [1, 2, 3]).ConfigureAwait(false);
        File.SetLastWriteTimeUtc(path, clock.GetUtcNow().UtcDateTime);
        using Bitmap? repaired = await damaged.LoadAsync("WRAPPED", default).ConfigureAwait(false);
        requests += 2;
        Check(handler.Requests.Count == requests && repaired is not null && new FileInfo(path).Length > 3,
            "A damaged local file is evicted and replaced.");

        HttpCocktailImageLoader blocked = new HttpCocktailImageLoader(api, path, clock);
        using Bitmap? uncached = await blocked.LoadAsync("SAMPLE", default).ConfigureAwait(false);
        Check(uncached is not null && handler.Requests.Count == requests + 1,
            "A write failure must not hide a successfully downloaded photo.");
    }

    private static CocktailDetailViewModel CreateDetail(ICocktailImageLoader loader, string id)
    {
        return new CocktailDetailViewModel(new Cocktail(id, []), id, [], false, new MemoryFavoriteStore(), loader,
            new FixedReviewService(), new MemoryReviewerNameStore(), (_, _) => { }, () => { });
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        assertions++;
    }

    private sealed class Identity(Guid id) : IInstallationIdentity
    {
        public Task<Guid> GetOrCreateAsync(CancellationToken cancellationToken) => Task.FromResult(id);
    }

    private sealed class PhotoClock : TimeProvider
    {
        private DateTimeOffset now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan duration) => now += duration;
    }

    private sealed class Settings : IAssetReader
    {
        public Task<string> ReadTextAsync(string relativePath, CancellationToken cancellationToken)
        {
            return Task.FromResult("""{"baseUrl":"https://photos.example/prefix/"}""");
        }
    }

    private sealed class PhotoHandler : HttpMessageHandler
    {
        private bool failedOnce;

        public List<Uri> Requests { get; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Canceled { get; private set; }
        public bool Offline { get; set; }
        public bool ReplaceSample { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            Requests.Add(uri);
            if (Offline)
            {
                throw new HttpRequestException("Simulated offline device.");
            }

            string path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (request.Method != HttpMethod.Get || !path.StartsWith("/prefix/api/v1/cocktails/", StringComparison.Ordinal)
                || !path.EndsWith("/photo", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Unexpected photo URL.");
            }

            switch (path.Split('/')[5])
            {
                case "SAMPLE":
                    return ReplaceSample ? Photo("Sample.jpg", "image/jpeg") : Photo("Sample.jxl", "image/jxl");
                case "IT'S_WIDE":
                    return Photo("It's_wide.JXL", "image/jxl");
                case "WRAPPED":
                    return Photo("Wrapped.jxl", "image/jxl");
                case "FALLBACK":
                    return uri.Query.Contains("jpegOnly=true", StringComparison.Ordinal)
                        ? Photo("Fallback.jpeg", "image/jpeg")
                        : Photo("Fallback.jxl", "image/jxl");
                case "MISSING":
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case "RETRY":
                    if (!failedOnce)
                    {
                        failedOnce = true;
                        throw new HttpRequestException("Simulated network failure.");
                    }

                    return Photo("Sample.jpg", "image/jpeg");
                case "FAILED":
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                case "INVALID":
                    return Photo("Sample.jpg", "text/html");
                case "SLOW":
                    Started.SetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        Canceled = true;
                        throw;
                    }

                    throw new InvalidOperationException("A closed detail should have canceled this request.");
                default:
                    throw new InvalidOperationException($"Unexpected request for '{path}'.");
            }
        }

        private static HttpResponseMessage Photo(string file, string mediaType)
        {
            Stream stream = AssetLoader.Open(new Uri($"avares://AppliLeCrocodile.Tests/Images/{file}"));
            HttpResponseMessage response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            return response;
        }
    }
}
