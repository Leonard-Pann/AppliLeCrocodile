using System.Net.Http;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AppliLeCrocodile.Models;
using AppliLeCrocodile.Services;
using LeCrocodile.Reviews.Contracts;

namespace AppliLeCrocodile.ViewModels;

public sealed partial class CocktailDetailViewModel : ViewModelBase, IDisposable
{
    private readonly IFavoriteCocktailStore favoriteStore;
    private readonly ICocktailImageLoader imageLoader;
    private readonly ICocktailReviewService reviewService;
    private readonly IReviewerNameStore reviewerNameStore;
    private readonly Action close;
    private readonly Action<string, bool> favoriteChanged;
    private readonly Action<ReviewSummary>? reviewsChanged;
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private long? nextBefore;
    private bool isDisposed;
    private ReviewResponse? ownReview;
    private bool hasLoadedReviewState;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlcoholText))]
    private int? alcoholLevel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReviewActionText))]
    private bool hasOwnReview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteActionText))]
    private bool isFavorite;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoImage))]
    private Bitmap? image;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoImage))]
    private bool isLoadingImage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoImage))]
    [NotifyPropertyChangedFor(nameof(HasImageError))]
    private string imageErrorMessage = string.Empty;

    [ObservableProperty]
    private string errorMessage = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<CocktailReview> reviews = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatingText))]
    [NotifyPropertyChangedFor(nameof(RatingStars))]
    [NotifyPropertyChangedFor(nameof(HasReviews))]
    private long totalReviewCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatingText))]
    [NotifyPropertyChangedFor(nameof(RatingStars))]
    private double averageRating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshReviewsCommand))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreReviewsCommand))]
    private bool isLoadingReviews;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreReviewsCommand))]
    private bool hasMoreReviews;

    [ObservableProperty]
    private bool hasReviewError;

    [ObservableProperty]
    private string reviewStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReviewComposer))]
    private ReviewComposerViewModel? reviewComposer;

    [ObservableProperty]
    private string submissionStatus = string.Empty;

    public CocktailDetailViewModel(
        Cocktail cocktail,
        string name,
        IReadOnlyList<string> ingredients,
        bool isFavorite,
        IFavoriteCocktailStore favoriteStore,
        ICocktailImageLoader imageLoader,
        ICocktailReviewService reviewService,
        IReviewerNameStore reviewerNameStore,
        Action<string, bool> favoriteChanged,
        Action close,
        Action<ReviewSummary>? reviewsChanged = null)
    {
        Cocktail = cocktail;
        Name = name;
        Ingredients = ingredients;
        this.isFavorite = isFavorite;
        this.favoriteStore = favoriteStore;
        this.imageLoader = imageLoader;
        this.reviewService = reviewService;
        this.reviewerNameStore = reviewerNameStore;
        this.close = close;
        this.favoriteChanged = favoriteChanged;
        this.reviewsChanged = reviewsChanged;
        CloseCommand = new RelayCommand(Close);
    }

    public Cocktail Cocktail { get; }

    public string Name { get; }

    public IReadOnlyList<string> Ingredients { get; }

    public string Description => string.IsNullOrWhiteSpace(Cocktail.Description) ? "Description à venir." : Cocktail.Description;

    public string AlcoholText => AlcoholLevel switch
    {
        0 => "Alcool : faible",
        1 => "Alcool : moyen",
        2 => "Alcool : chargé",
        _ => "Alcool : niveau inconnu"
    };

    public string ReviewActionText => HasOwnReview ? "Modifier son commentaire" : "Ajouter un commentaire";

    public bool HasNoImage => Image is null && !IsLoadingImage && !HasImageError;

    public bool HasImageError => ImageErrorMessage.Length > 0;

    public string FavoriteActionText => IsFavorite ? "Retirer des favoris" : "Ajouter aux favoris";

    public string RatingText => TotalReviewCount == 0
        ? "Pas encore d’avis"
        : $"{AverageRating:0.0} / 5";

    public bool HasReviews => TotalReviewCount > 0;

    public IReadOnlyList<RatingStarViewModel> RatingStars
    {
        get
        {
            if (!HasReviews)
            {
                return [];
            }

            double average = AverageRating;
            return Enumerable.Range(0, 5)
                .Select(index => new RatingStarViewModel(Math.Clamp(average - index, 0d, 1d) * 20d)).ToArray();
        }
    }

    public IRelayCommand CloseCommand { get; }

    public bool HasReviewComposer => ReviewComposer is not null;

    public bool IsDemo => reviewService.IsDemo;

    private bool CanOpenReviewComposer() => hasLoadedReviewState && !IsLoadingReviews && !HasReviewError && !isDisposed;

    [RelayCommand(CanExecute = nameof(CanOpenReviewComposer))]
    private async Task OpenReviewComposerAsync()
    {
        if (ReviewComposer is not null || isDisposed)
        {
            return;
        }

        SubmissionStatus = string.Empty;
        ReviewComposer = new ReviewComposerViewModel(
            Cocktail.NameId, reviewService, reviewerNameStore, OnReviewSubmittedAsync, CloseReviewComposer, ownReview);
        await ReviewComposer.LoadNameAsync();
    }

    private async Task OnReviewSubmittedAsync()
    {
        CloseReviewComposer();
        SubmissionStatus = reviewService.IsDemo
            ? "Merci ! En mode démonstration, cet avis n’est pas conservé."
            : "Merci ! Votre avis a été enregistré. Un nouvel envoi remplacera votre avis sur ce cocktail.";
        Task? pendingRefresh = RefreshReviewsCommand.ExecutionTask;
        Task? pendingPage = LoadMoreReviewsCommand.ExecutionTask;
        if (pendingRefresh is not null)
        {
            await pendingRefresh;
        }

        if (pendingPage is not null)
        {
            await pendingPage;
        }

        if (!isDisposed)
        {
            await RefreshReviewsCommand.ExecuteAsync(null);
        }
    }

    private bool CanRefreshReviews() => !isDisposed && !IsLoadingReviews;

    private bool CanLoadMoreReviews() => CanRefreshReviews() && HasMoreReviews;

    [RelayCommand(CanExecute = nameof(CanRefreshReviews))]
    private Task RefreshReviewsAsync() => LoadReviewsAsync(false);

    [RelayCommand(CanExecute = nameof(CanLoadMoreReviews))]
    private Task LoadMoreReviewsAsync() => LoadReviewsAsync(true);

    private async Task LoadReviewsAsync(bool append)
    {
        if (!CanRefreshReviews())
        {
            return;
        }

        IsLoadingReviews = true;
        OpenReviewComposerCommand.NotifyCanExecuteChanged();
        HasReviewError = false;
        ReviewStatus = "Chargement des avis…";
        try
        {
            ReviewPage page = await reviewService.GetReviewPageAsync(Cocktail.NameId, append ? nextBefore : null, lifetime.Token);
            if (isDisposed)
            {
                return;
            }

            CocktailReview[] loaded = page.Items.Select(review => new CocktailReview(
                review.UserName, review.Rating, review.Comment)).ToArray();
            Reviews = append ? Reviews.Concat(loaded).ToArray() : loaded;
            ownReview = page.OwnReview ?? (append ? ownReview : page.Items.FirstOrDefault(review => review.IsOwnReview));
            HasOwnReview = ownReview is not null;
            AlcoholLevel = page.AlcoholLevel;
            hasLoadedReviewState = true;
            TotalReviewCount = page.TotalCount;
            AverageRating = page.AverageRating;
            nextBefore = page.NextBefore;
            HasMoreReviews = nextBefore is not null;
            ReviewStatus = TotalReviewCount == 0 ? "Soyez le premier à donner votre avis." : string.Empty;
            reviewsChanged?.Invoke(new ReviewSummary(Cocktail.NameId, TotalReviewCount, AverageRating));
        }
        catch (OperationCanceledException) when (isDisposed)
        {
        }
        catch (Exception)
        {
            if (!isDisposed)
            {
                HasReviewError = true;
                ReviewStatus = "Impossible de charger les avis. Vérifiez votre connexion puis réessayez.";
            }
        }
        finally
        {
            IsLoadingReviews = false;
            OpenReviewComposerCommand.NotifyCanExecuteChanged();
        }
    }

    private void CloseReviewComposer()
    {
        ReviewComposerViewModel? composer = ReviewComposer;
        ReviewComposer = null;
        composer?.Dispose();
    }

    private void Close()
    {
        if (ReviewComposer is not null)
        {
            if (ReviewComposer.CancelCommand.CanExecute(null))
            {
                ReviewComposer.CancelCommand.Execute(null);
            }

            return;
        }

        close();
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync()
    {
        ErrorMessage = string.Empty;
        try
        {
            bool newValue = !IsFavorite;
            await favoriteStore.SetFavoriteAsync(Cocktail.NameId, newValue, lifetime.Token);
            favoriteChanged(Cocktail.NameId, newValue);
            if (!isDisposed)
            {
                IsFavorite = newValue;
            }
        }
        catch (OperationCanceledException) when (isDisposed)
        {
        }
        catch (Exception)
        {
            ErrorMessage = "Impossible d’enregistrer ce favori. Réessayez en touchant l’étoile.";
        }
    }

    [RelayCommand]
    public async Task LoadImageAsync()
    {
        if (isDisposed || IsLoadingImage || Image is not null)
        {
            return;
        }

        IsLoadingImage = true;
        ImageErrorMessage = string.Empty;
        try
        {
            Bitmap? loadedImage = await imageLoader.LoadAsync(Cocktail.NameId, lifetime.Token);
            if (isDisposed)
            {
                loadedImage?.Dispose();
                return;
            }

            Image = loadedImage;
        }
        catch (OperationCanceledException) when (isDisposed)
        {
        }
        catch (Exception exception)
        {
            if (!isDisposed)
            {
                ImageErrorMessage = exception is HttpRequestException or OperationCanceledException
                    ? "Un problème réseau empêche le chargement de la photo."
                    : "Impossible d’afficher la photo de ce cocktail.";
            }
        }
        finally
        {
            IsLoadingImage = false;
        }
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        RefreshReviewsCommand.NotifyCanExecuteChanged();
        LoadMoreReviewsCommand.NotifyCanExecuteChanged();
        CloseReviewComposer();
        lifetime.Cancel();
        Image?.Dispose();
        lifetime.Dispose();
    }
}

public sealed record RatingStarViewModel(double FillWidth);
