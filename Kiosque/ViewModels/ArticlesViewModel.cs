namespace Kiosque.ViewModels;

/// <summary>Liste d'articles : « À la une » (tous), « Favoris » ou un flux précis.</summary>
public partial class ArticlesViewModel : ObservableObject, IQueryAttributable,
    IRecipient<ArticleStateChanged>, IRecipient<DataChanged>
{
    private const int PageSize = 40;

    private readonly AppDatabase _db;
    private readonly FeedService _feeds;
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly ImageCacheService _images;

    private ArticleScope _scope = ArticleScope.All;
    private int? _feedId;
    private Dictionary<int, string> _feedTitles = [];
    private bool _needsReload = true;
    private bool _firstAppearance = true;
    private bool _hasMore = true;
    private bool _isLoading;
    private bool _isRefreshingNow;
    private CancellationTokenSource? _searchCts;

    public ArticlesViewModel(AppDatabase db, FeedService feeds, SettingsService settings, IDialogService dialogs,
        ImageCacheService images)
    {
        _db = db;
        _feeds = feeds;
        _settings = settings;
        _dialogs = dialogs;
        _images = images;
        WeakReferenceMessenger.Default.RegisterAll(this);
    }

    public ObservableCollection<Article> Articles { get; } = [];

    [ObservableProperty] private string title = "À la une";
    [ObservableProperty] private bool isRefreshing;
    [ObservableProperty] private bool unreadOnly;
    [ObservableProperty] private string? searchText;
    [ObservableProperty] private string emptyTitle = string.Empty;
    [ObservableProperty] private string emptyMessage = string.Empty;

    public void Configure(ArticleScope scope, int? feedId = null)
    {
        _scope = scope;
        _feedId = feedId;
        _needsReload = true;
        Title = scope switch
        {
            ArticleScope.Favorites => "Favoris",
            ArticleScope.All => "À la une",
            _ => Title,
        };
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("feedId", out var value) && int.TryParse(value?.ToString(), out var id))
            Configure(ArticleScope.Feed, id);
    }

    public async Task OnAppearingAsync()
    {
        // Premier lancement : abonnement à la sélection de départ, pour afficher tout de suite
        // des articles récents (supprimables ensuite depuis l'onglet Flux).
        var installedDefaults = false;
        if (_firstAppearance && _scope == ArticleScope.All && !_settings.DefaultFeedsInstalled)
        {
            _settings.DefaultFeedsInstalled = true;
            if ((await _db.GetFeedsAsync()).Count == 0)
            {
                foreach (var s in FeedSuggestion.Defaults)
                    await _db.SaveFeedAsync(new Feed { Url = s.Url, Title = s.Name });
                installedDefaults = true;
                _needsReload = true;
            }
        }

        if (_needsReload)
        {
            _needsReload = false;
            await ReloadAsync();
        }

        if (_firstAppearance)
        {
            _firstAppearance = false;
            if (_scope == ArticleScope.All && (_settings.RefreshOnStart || installedDefaults) && _feedTitles.Count > 0 &&
                Connectivity.Current.NetworkAccess == NetworkAccess.Internet)
                await RefreshCommand.ExecuteAsync(null);
        }
    }

    // ------------------------------------------------------------ Chargement

    private async Task ReloadAsync()
    {
        _isLoading = true;
        try
        {
            _feedTitles = (await _db.GetFeedsAsync()).ToDictionary(f => f.Id, f => f.Title);
            if (_scope == ArticleScope.Feed && _feedId is int id)
                Title = _feedTitles.TryGetValue(id, out var t) ? t : "Flux";

            _hasMore = true;
            var page = await FetchPageAsync(0);
            Articles.Clear();
            foreach (var a in page) Articles.Add(a);
            UpdateEmptyState();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task<List<Article>> FetchPageAsync(int skip)
    {
        var query = new ArticleQuery(
            FeedId: _scope == ArticleScope.Feed ? _feedId : null,
            FavoritesOnly: _scope == ArticleScope.Favorites,
            UnreadOnly: UnreadOnly,
            Search: SearchText);

        var list = await _db.GetArticlesAsync(query, skip, PageSize);
        var thumbs = _settings.ShowThumbnails;
        foreach (var a in list)
        {
            a.FeedTitle = _feedTitles.GetValueOrDefault(a.FeedId, string.Empty);
            a.ShowThumbnail = thumbs && !string.IsNullOrEmpty(a.ImageUrl);
            a.Thumbnail = a.ShowThumbnail ? _images.ThumbnailFor(a.ImageUrl) : null;
        }
        if (list.Count < PageSize) _hasMore = false;
        return list;
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!_hasMore || _isLoading) return;
        _isLoading = true;
        try
        {
            foreach (var a in await FetchPageAsync(Articles.Count))
                Articles.Add(a);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void UpdateEmptyState()
    {
        (EmptyTitle, EmptyMessage) = true switch
        {
            _ when _feedTitles.Count == 0 => ("Bienvenue dans Kiosque",
                "Ajoutez votre premier flux depuis l'onglet « Flux », ou partagez une page web vers Kiosque depuis votre navigateur."),
            _ when !string.IsNullOrWhiteSpace(SearchText) => ("Aucun résultat",
                $"Aucun article ne correspond à « {SearchText!.Trim()} »."),
            _ when _scope == ArticleScope.Favorites && UnreadOnly => ("Aucun favori non lu",
                "Tous vos favoris sont lus. Retirez le filtre pour les afficher."),
            _ when _scope == ArticleScope.Favorites => ("Aucun favori",
                "Balayez un article vers la gauche ou touchez l'étoile dans le lecteur pour le retrouver ici."),
            _ when UnreadOnly => ("Tout est lu",
                "Vous êtes à jour. Revenez plus tard !"),
            _ => ("Aucun article", "Tirez vers le bas pour actualiser."),
        };
    }

    // ------------------------------------------------------------- Actions

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_isRefreshingNow) return;
        _isRefreshingNow = true;
        IsRefreshing = true;
        try
        {
            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            {
                _dialogs.Toast("Pas de connexion Internet");
                return;
            }

            var result = await _feeds.RefreshAllAsync(_scope == ArticleScope.Feed ? _feedId : null);
            await ReloadAsync();
            WeakReferenceMessenger.Default.Send(new DataChanged(this));

            var n = result.NewArticles.Count;
            var message = n == 0 ? "Aucun nouvel article" : Format.Plural(n, "nouvel article", "nouveaux articles");
            if (result.FailedFeeds > 0) message += $" · {Format.Plural(result.FailedFeeds, "flux en erreur", "flux en erreur")}";
            _dialogs.Toast(message);
        }
        catch (Exception ex)
        {
            await _dialogs.AlertAsync("Actualisation impossible", FeedService.Describe(ex));
        }
        finally
        {
            _isRefreshingNow = false;
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private Task OpenAsync(Article? article) =>
        article is null ? Task.CompletedTask : Shell.Current.GoToAsync($"article?id={article.Id}");

    [RelayCommand]
    private async Task ToggleReadAsync(Article? article)
    {
        if (article is null) return;
        article.IsRead = !article.IsRead;
        await _db.SetReadAsync(article.Id, article.IsRead);
        WeakReferenceMessenger.Default.Send(new ArticleStateChanged(article.Id, article.IsRead, article.IsFavorite));
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync(Article? article)
    {
        if (article is null) return;
        article.IsFavorite = !article.IsFavorite;
        await _db.SetFavoriteAsync(article.Id, article.IsFavorite);
        _dialogs.Toast(article.IsFavorite ? "Ajouté aux favoris" : "Retiré des favoris");
        WeakReferenceMessenger.Default.Send(new ArticleStateChanged(article.Id, article.IsRead, article.IsFavorite));
    }

    [RelayCommand]
    private async Task MarkAllReadAsync()
    {
        if (Articles.Count == 0) return;

        var what = _scope switch
        {
            ArticleScope.Feed => $"de « {Title} »",
            ArticleScope.Favorites => "favoris",
            _ => "de tous les flux",
        };
        if (!await _dialogs.ConfirmAsync("Tout marquer comme lu", $"Marquer tous les articles {what} comme lus ?", "Marquer"))
            return;

        await _db.MarkAllReadAsync(_scope == ArticleScope.Feed ? _feedId : null, _scope == ArticleScope.Favorites);
        foreach (var a in Articles) a.IsRead = true;
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
        if (UnreadOnly) await ReloadAsync();
    }

    [RelayCommand]
    private void ToggleUnreadOnly() => UnreadOnly = !UnreadOnly;

    partial void OnUnreadOnlyChanged(bool value) => _ = ReloadAsync();

    partial void OnSearchTextChanged(string? value)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        DebouncedReload(_searchCts.Token);
    }

    private async void DebouncedReload(CancellationToken token)
    {
        try
        {
            await Task.Delay(350, token);
            await ReloadAsync();
        }
        catch (OperationCanceledException) { }
    }

    // ------------------------------------------------------------ Messages

    public void Receive(ArticleStateChanged message)
    {
        var item = Articles.FirstOrDefault(a => a.Id == message.Id);
        if (item is not null)
        {
            item.IsRead = message.IsRead;
            item.IsFavorite = message.IsFavorite;
            if (_scope == ArticleScope.Favorites && !message.IsFavorite)
            {
                Articles.Remove(item);
                UpdateEmptyState();
            }
        }
        else if (_scope == ArticleScope.Favorites && message.IsFavorite)
        {
            _needsReload = true;
        }
    }

    public void Receive(DataChanged message)
    {
        if (!ReferenceEquals(message.Sender, this)) _needsReload = true;
    }
}
