using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using AppliLeCrocodile.Infrastructure.Serialization;
using AppliLeCrocodile.Models;
using LeCrocodile.Reviews.Contracts;

namespace AppliLeCrocodile.Services;

public sealed class HttpCocktailReviewService(CocktailApiClient api) : ICocktailReviewService
{
    public bool IsDemo => false;

    public async Task<IReadOnlyDictionary<string, int>> GetAlcoholLevelsAsync(CancellationToken cancellationToken)
    {
        AlcoholSummary[] summaries = await SendAsync(HttpMethod.Get, "api/v1/cocktails/alcohol-summaries", null,
            ReviewApiJsonContext.Default.AlcoholSummaryArray, cancellationToken).ConfigureAwait(false);
        if (summaries.Any(summary => string.IsNullOrWhiteSpace(summary.CocktailId) || summary.Level is < 0 or > 2)
            || summaries.Select(summary => summary.CocktailId).Distinct(StringComparer.Ordinal).Count() != summaries.Length)
        {
            throw new InvalidDataException("The review API returned invalid alcohol levels.");
        }

        return summaries.ToDictionary(summary => summary.CocktailId, summary => summary.Level, StringComparer.Ordinal);
    }

    public Task<AppCompatibility> GetCompatibilityAsync(CancellationToken cancellationToken)
    {
        return SendAsync(HttpMethod.Get, "api/v1/compatibility", null,
            ReviewApiJsonContext.Default.AppCompatibility, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, ReviewSummary>> GetSummariesAsync(
        IReadOnlyList<string> cocktailIds, CancellationToken cancellationToken)
    {
        ReviewSummary[] summaries = await SendAsync(HttpMethod.Get, "api/v1/cocktails/review-summaries", null,
            ReviewApiJsonContext.Default.ReviewSummaryArray, cancellationToken).ConfigureAwait(false);
        HashSet<string> requestedIds = cocktailIds.ToHashSet(StringComparer.Ordinal);
        if (summaries.Any(summary => summary.TotalCount <= 0 || summary.AverageRating is < 1 or > 5
            || !double.IsFinite(summary.AverageRating))
            || summaries.Select(summary => summary.CocktailId).Distinct(StringComparer.Ordinal).Count() != summaries.Length)
        {
            throw new InvalidDataException("The review API returned invalid rating summaries.");
        }

        return summaries.Where(summary => requestedIds.Contains(summary.CocktailId))
            .ToDictionary(summary => summary.CocktailId, StringComparer.Ordinal);
    }

    public async Task<ReviewPage> GetReviewPageAsync(string cocktailId, long? before, CancellationToken cancellationToken)
    {
        string path = $"api/v1/cocktails/{Uri.EscapeDataString(cocktailId)}/reviews";
        if (before is not null)
        {
            path += $"?before={before.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        }

        ReviewPage page = await SendAsync(HttpMethod.Get, path, null,
            ReviewApiJsonContext.Default.ReviewPage, cancellationToken).ConfigureAwait(false);
        if (page.Items is null || page.Items.Length > 100 || page.TotalCount < page.Items.Length
            || page.AverageRating is < 0 or > 5 || !double.IsFinite(page.AverageRating)
            || (page.TotalCount == 0) != (page.AverageRating == 0)
            || page.Items.Any(review => review.Id <= 0 || string.IsNullOrWhiteSpace(review.UserName)
                || review.UserName.Length > 40 || review.Rating is < 1 or > 5 || review.Comment is null
                || review.Comment.Length > 2000)
            || page.Items.Select(review => review.Id).Distinct().Count() != page.Items.Length
            || page.AlcoholLevel is < 0 or > 2
            || (page.OwnReview is not null && (!page.OwnReview.IsOwnReview || page.OwnReview.Id <= 0
                || string.IsNullOrWhiteSpace(page.OwnReview.UserName) || page.OwnReview.UserName.Length > 40
                || page.OwnReview.Rating is < 1 or > 5 || page.OwnReview.Comment is null
                || page.OwnReview.Comment.Length > 2000 || page.OwnReview.AlcoholLevel is < 0 or > 2))
            || !page.Items.Select(review => review.Id).SequenceEqual(page.Items.Select(review => review.Id).OrderDescending())
            || (before is not null && page.Items.Any(review => review.Id >= before.Value))
            || (page.NextBefore is not null && (page.Items.Length == 0 || page.NextBefore != page.Items[^1].Id))
            || page.NextBefore is <= 0 || (before is not null && page.NextBefore >= before))
        {
            throw new InvalidDataException("The review API returned an invalid review page.");
        }

        return page;
    }

    public async Task SubmitReviewAsync(string cocktailId, CocktailReview review, CancellationToken cancellationToken)
    {
        SubmitReviewRequest request = new SubmitReviewRequest(review.UserName, review.Rating, review.Comment, review.AlcoholLevel);
        byte[] body = await Task.Run(() => JsonSerializer.SerializeToUtf8Bytes(
            request, ReviewApiJsonContext.Default.SubmitReviewRequest), cancellationToken).ConfigureAwait(false);
        await SendAsync(HttpMethod.Put, $"api/v1/cocktails/{Uri.EscapeDataString(cocktailId)}/reviews", body,
            ReviewApiJsonContext.Default.ReviewResponse, cancellationToken).ConfigureAwait(false);
    }

    private Task<T> SendAsync<T>(
        HttpMethod method, string path, byte[]? body, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        return api.SendAsync(method, path, body, "application/json", async (response, token) =>
        {
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(1024 * 1024, token).ConfigureAwait(false);
            await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            T? result = await JsonSerializer.DeserializeAsync(stream, typeInfo, token).ConfigureAwait(false);
            return result ?? throw new InvalidDataException("The review API returned an empty JSON response.");
        }, cancellationToken);
    }
}
