namespace Kiosque.ViewModels;

/// <summary>Bouton de filtre par dossier, en haut de « À la une » (<c>Folder</c> null : tous les flux).</summary>
public sealed record FolderChip(string Name, string? Folder, bool IsSelected)
{
    public bool IsNotSelected => !IsSelected;
}

/// <summary>Liste d'articles : « À la une » (tous), « Favoris », un dossier ou un flux précis.</summary>
public partial class ArticlesViewModel : ObservableObject, IQueryAttributable,
    IRecipient<ArticleStateChanged>, IRecipient<DataChanged>
{
    private const int PageSize = 40;
    private const int MaxFollowing = 500; // articles non affichés accessibles par « Suivant »

    private readonly AppDatabase _db;
    private readonly FeedService _feeds;
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly ImageCacheService _images;
    private readonly ReadingList _reading;

    private ArticleScope _scope = ArticleScope.All;
    private int? _feedId;
    private string? _folder; // dossier de la page, ou filtre choisi dans « À la une »
    private int _reloadVersion;
    private Dictionary<int, string> _feedTitles = [];
    private bool _needsReload = true;
    private bool _firstAppearance = true;
    private bool _hasMore = true;
    private bool _isLoading;
    private bool _isRefreshingNow;
    private CancellationTokenSource? _searchCts;

    public ArticlesViewModel(AppDatabase db, FeedService feeds, SettingsService settings, IDialogService dialogs,
        ImageCacheService images, ReadingList reading)
    {
        _reading = reading;
        _db = db;
        _feeds = feeds;
        _settings = settings;
        _dialogs = dialogs;
        _images = images;
        WeakReferenceMessenger.Default.RegisterAll(this);
    }

    public ObservableCollection<Article> Articles { get; } = [];

    /// <summary>Filtres par dossier (vide s'il n'y a aucun dossier, ou hors de « À la une »).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolderChips))]
    private IReadOnlyList<FolderChip> folderChips = [];

    public bool HasFolderChips => FolderChips.Count > 0;

    [ObservableProperty] private string title = "À la une";
    [ObservableProperty] private bool isRefreshing;
    [ObservableProperty] private bool unreadOnly;
    [ObservableProperty] private string? searchText;
    [ObservableProperty] private string emptyTitle = string.Empty;
    [ObservableProperty] private string emptyMessage = string.Empty;

    public void Configure(ArticleScope scope, int? feedId = null, string? folder = null)
    {
        _scope = scope;
        _feedId = feedId;
        _folder = folder;
        _needsReload = true;
        Title = scope switch
        {
            ArticleScope.Favorites => "Favoris",
            ArticleScope.All => "À la une",
            ArticleScope.Folder => folder ?? Title,
            _ => Title,
        };
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        // Shell renvoie les mêmes paramètres au retour du lecteur : ne pas recharger la liste pour autant.
        if (query.TryGetValue("feedId", out var value) && int.TryParse(value?.ToString(), out var id))
        {
            if (_feedId != id) Configure(ArticleScope.Feed, id);
        }
        else if (query.TryGetValue("folder", out var folder) && folder?.ToString() is { Length: > 0 } name)
        {
            if (_folder != name) Configure(ArticleScope.Folder, folder: name);
        }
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
                    await _db.SaveFeedAsync(new Feed { Url = s.Url, Title = s.Name, Folder = s.Topic });
                installedDefaults = true;
                _needsReload = true;
            }
        }

        // Arrivée des dossiers (1.0.4) : on range une seule fois les flux de la sélection de départ.
        if (_firstAppearance && _scope == ArticleScope.All && !_settings.DefaultFoldersApplied)
        {
            _settings.DefaultFoldersApplied = true;
            foreach (var s in FeedSuggestion.Defaults)
                await _db.SetFolderIfNoneAsync(s.Url, s.Topic);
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
        // Un filtre peut être changé pendant un chargement : seul le dernier demandé est affiché.
        var version = ++_reloadVersion;
        _isLoading = true;
        try
        {
            var feeds = await _db.GetFeedsAsync();
            if (version != _reloadVersion) return;
            _feedTitles = feeds.ToDictionary(f => f.Id, f => f.Title);
            if (_scope == ArticleScope.All) UpdateFolderChips(feeds);
            if (_scope == ArticleScope.Feed && _feedId is int id)
                Title = _feedTitles.TryGetValue(id, out var t) ? t : "Flux";

            _hasMore = true;
            var page = await FetchPageAsync(0);
            if (version != _reloadVersion) return;
            _hasMore = page.Count == PageSize;
            Articles.Clear();
            foreach (var a in page) Articles.Add(a);
            UpdateEmptyState();
        }
        finally
        {
            if (version == _reloadVersion) _isLoading = false;
        }
    }

    private void UpdateFolderChips(List<Feed> feeds)
    {
        var folders = feeds.Select(f => f.Folder).OfType<string>().Distinct()
            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (_folder is not null && !folders.Contains(_folder)) _folder = null; // dossier supprimé ou renommé

        List<FolderChip> chips = folders.Count == 0
            ? []
            : [new FolderChip("Tout", null, _folder is null), .. folders.Select(f => new FolderChip(f, f, f == _folder))];
        if (!chips.SequenceEqual(FolderChips)) FolderChips = chips;
    }

    [RelayCommand]
    private async Task SelectFolderAsync(FolderChip? chip)
    {
        if (chip is null || chip.Folder == _folder) return;
        _folder = chip.Folder;
        FolderChips = FolderChips.Select(c => c with { IsSelected = c.Folder == _folder }).ToList();
        await ReloadAsync();
    }

    private ArticleQuery CurrentQuery() => new(
        FeedId: _scope == ArticleScope.Feed ? _feedId : null,
        FavoritesOnly: _scope == ArticleScope.Favorites,
        UnreadOnly: UnreadOnly,
        Search: SearchText,
        Folder: _folder);

    private async Task<List<Article>> FetchPageAsync(int skip)
    {
        var list = await _db.GetArticlesAsync(CurrentQuery(), skip, PageSize);
        var thumbs = _settings.ShowThumbnails;
        foreach (var a in list)
        {
            a.FeedTitle = _feedTitles.GetValueOrDefault(a.FeedId, string.Empty);
            a.ShowThumbnail = thumbs && !string.IsNullOrEmpty(a.ImageUrl);
            a.Thumbnail = a.ShowThumbnail ? _images.ThumbnailFor(a.ImageUrl) : null;
        }
        return list;
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (!_hasMore || _isLoading) return;
        var version = _reloadVersion;
        _isLoading = true;
        try
        {
            // Avec le filtre « non lus », les articles lus depuis l'affichage ne comptent plus dans la base.
            var page = await FetchPageAsync(UnreadOnly ? Articles.Count(a => !a.IsRead) : Articles.Count);
            if (version != _reloadVersion) return; // la liste a été rechargée entre-temps
            _hasMore = page.Count == PageSize;
            foreach (var a in page) Articles.Add(a);
        }
        finally
        {
            if (version == _reloadVersion) _isLoading = false;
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

            var result = await _feeds.RefreshAllAsync(_scope == ArticleScope.Feed ? _feedId : null, onlyFolder: _folder);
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
    private async Task OpenAsync(Article? article)
    {
        if (article is null) return;

        // Ordre de lecture pour « Suivant / Précédent » : la liste affichée, puis la suite non encore chargée.
        var ids = Articles.Select(a => a.Id).ToList();
        if (_hasMore && Articles.Count > 0)
            ids.AddRange(await _db.GetFollowingArticleIdsAsync(CurrentQuery(), Articles[^1].PublishedUtc, MaxFollowing));
        _reading.Set(ids);

        await Shell.Current.GoToAsync($"article?id={article.Id}");
    }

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
            _ when _folder is not null => $"du dossier « {_folder} »",
            _ => "de tous les flux",
        };
        if (!await _dialogs.ConfirmAsync("Tout marquer comme lu", $"Marquer tous les articles {what} comme lus ?", "Marquer"))
            return;

        await _db.MarkAllReadAsync(_scope == ArticleScope.Feed ? _feedId : null, _scope == ArticleScope.Favorites, _folder);
        foreach (var a in Articles) a.IsRead = true;
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
        if (UnreadOnly) await ReloadAsync();
    }

    /// <summary>Vrai si la page affiche un seul flux.</summary>
    public bool IsSingleFeed => _scope == ArticleScope.Feed;

    [RelayCommand]
    private async Task DeleteFeedAsync()
    {
        if (!IsSingleFeed || _feedId is not int id) return;
        if (!await _dialogs.ConfirmAsync("Supprimer ce flux",
                $"Supprimer « {Title} » et tous ses articles (favoris compris) ?", "Supprimer"))
            return;

        await _db.DeleteFeedAsync(id);
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
        _dialogs.Toast("Flux supprimé");
        await Shell.Current.GoToAsync("..");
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
