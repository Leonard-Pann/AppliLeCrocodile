using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using LeCrocodile.Reviews.Contracts;

namespace AppliLeCrocodile.Services;

internal sealed class CocktailPhotoCache(string directory, TimeProvider clock)
{
    public const int MaximumPhotoBytes = 16 * 1024 * 1024;
    private static readonly string[] Extensions = [".jxl", ".jpg"];

    public Bitmap? TryRead(string cocktailId, CancellationToken cancellationToken)
    {
        string key = GetKey(cocktailId);
        foreach (string extension in Extensions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(directory, key + extension);
            try
            {
                FileInfo file = new FileInfo(path);
                if (!file.Exists)
                {
                    continue;
                }

                TimeSpan age = clock.GetUtcNow().UtcDateTime - file.LastWriteTimeUtc;
                if (age < TimeSpan.Zero || age >= CocktailPhotoPolicy.CacheDuration || file.Length is <= 0 or > MaximumPhotoBytes)
                {
                    TryDelete(path);
                    continue;
                }

                using FileStream stream = file.OpenRead();
                return CocktailPhotoDecoder.Decode(stream, extension == ".jxl", cancellationToken);
            }
            catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
            {
                // A damaged or unreadable local copy should never prevent a fresh download.
                Trace.TraceWarning("Cannot read cached cocktail photo: {0}", exception.Message);
                TryDelete(path);
            }
        }

        return null;
    }

    public async Task TryWriteAsync(string cocktailId, bool jpegXl, Stream encoded, CancellationToken cancellationToken)
    {
        string path = Path.Combine(directory, GetKey(cocktailId) + (jpegXl ? ".jxl" : ".jpg"));
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            encoded.Position = 0;
            await using (FileStream output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await encoded.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.SetLastWriteTimeUtc(temporaryPath, clock.GetUtcNow().UtcDateTime);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Storage is optional. The freshly decoded photo is still usable.
            Trace.TraceWarning("Cannot cache cocktail photo: {0}", exception.Message);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static string GetKey(string cocktailId) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cocktailId)));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace.TraceWarning("Cannot delete cached cocktail photo: {0}", exception.Message);
        }
    }
}
