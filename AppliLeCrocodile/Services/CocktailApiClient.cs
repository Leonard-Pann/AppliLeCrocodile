using System.Net;
using System.Net.Http;
using System.Text.Json;
using AppliLeCrocodile.Infrastructure.Assets;
using AppliLeCrocodile.Infrastructure.Serialization;

namespace AppliLeCrocodile.Services;

public sealed class CocktailApiClient(HttpClient client, IInstallationIdentity identity, IAssetReader assetReader)
{
    private readonly SemaphoreSlim requestGate = new SemaphoreSlim(1, 1);
    private Uri? baseUri;
    private DateTimeOffset nextRequestAt;

    public static CocktailApiClient CreateForApplication(
        HttpClient client, IInstallationIdentity identity, IAssetReader assetReader)
    {
        CocktailApiClient api = new CocktailApiClient(client, identity, assetReader);
#if DEBUG
        // Only this fixed loopback endpoint can bypass the HTTPS requirement for configured URLs.
        api.baseUri = new Uri("http://127.0.0.1:7443/");
#endif
        return api;
    }

    internal Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        byte[]? body,
        string accept,
        Func<HttpResponseMessage, CancellationToken, Task<T>> readResponseAsync,
        CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            Guid userId = await identity.GetOrCreateAsync(timeout.Token).ConfigureAwait(false);
            for (int attempt = 0; ; attempt++)
            {
                Uri uri = await ReserveRequestAsync(path, userId, timeout.Token).ConfigureAwait(false);
                using HttpRequestMessage request = new HttpRequestMessage(method, uri);
                request.Headers.Accept.ParseAdd(accept);
                if (body is not null)
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                }

                using HttpResponseMessage response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (attempt == 0 && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    TimeSpan retryDelay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(retryDelay.TotalSeconds, 1, 5)), timeout.Token)
                        .ConfigureAwait(false);
                    continue;
                }

                return await readResponseAsync(response, timeout.Token).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    private async Task<Uri> ReserveRequestAsync(string path, Guid userId, CancellationToken cancellationToken)
    {
        // Space out request starts without blocking reviews while a photo is in flight.
        await requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (baseUri is null)
            {
                string json = await assetReader.ReadTextAsync("Assets/Configuration/reviews-api.json", cancellationToken)
                    .ConfigureAwait(false);
                ReviewApiSettings? settings = JsonSerializer.Deserialize(json, ReviewApiJsonContext.Default.ReviewApiSettings);
                if (!Uri.TryCreate(settings?.BaseUrl, UriKind.Absolute, out Uri? configuredUri)
                    || configuredUri.Scheme != Uri.UriSchemeHttps || configuredUri.Query.Length > 0
                    || configuredUri.Fragment.Length > 0 || configuredUri.UserInfo.Length > 0)
                {
                    throw new InvalidDataException("The API base URL must be an absolute HTTPS URL without credentials or query.");
                }

                baseUri = new Uri(configuredUri.AbsoluteUri.TrimEnd('/') + "/");
            }

            TimeSpan delay = nextRequestAt - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            nextRequestAt = DateTimeOffset.UtcNow.AddMilliseconds(220);
            string separator = path.Contains('?') ? "&" : "?";
            return new Uri(baseUri, $"{path}{separator}userId={userId:D}");
        }
        finally
        {
            requestGate.Release();
        }
    }
}
