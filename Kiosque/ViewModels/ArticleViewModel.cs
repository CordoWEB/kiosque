namespace Kiosque.ViewModels;

/// <summary>Lecteur d'article.</summary>
public partial class ArticleViewModel(AppDatabase db, SettingsService settings, ThemeService theme, IDialogService dialogs,
    ReadingList reading)
    : ObservableObject, IQueryAttributable
{
    private Article? _article;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNeighbors))]
    private bool hasPrevious;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNeighbors))]
    private bool hasNext;

    public bool HasNeighbors => HasPrevious || HasNext;

    [ObservableProperty] private HtmlWebViewSource? html;
    [ObservableProperty] private string feedTitle = string.Empty;
    [ObservableProperty] private bool isRead;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteIcon))]
    private bool isFavorite;

    public ImageSource FavoriteIcon => IsFavorite ? "ic_star.png" : "ic_star_border.png";

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!query.TryGetValue("id", out var value) || !int.TryParse(value?.ToString(), out var id)) return;
        try
        {
            if (!await LoadAsync(id)) await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Erreur", $"Impossible d'ouvrir l'article : {ex.Message}");
        }
    }

    [RelayCommand]
    private Task NextAsync() => MoveAsync(+1);

    [RelayCommand]
    private Task PreviousAsync() => MoveAsync(-1);

    private async Task MoveAsync(int step)
    {
        if (_article is null) return;
        try
        {
            // Un article peut avoir été supprimé entre-temps : on passe au voisin d'après.
            for (var id = reading.Neighbor(_article.Id, step); id is int next; id = reading.Neighbor(next, step))
                if (await LoadAsync(next)) return;

            if (step > 0) HasNext = false;
            else HasPrevious = false;
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Erreur", $"Impossible d'ouvrir l'article : {ex.Message}");
        }
    }

    /// <summary>Affiche un article. Renvoie faux s'il n'existe plus.</summary>
    private async Task<bool> LoadAsync(int id)
    {
        var article = await db.GetArticleAsync(id);
        if (article is null) return false;

        _article = article;
        var feed = await db.GetFeedAsync(article.FeedId);
        FeedTitle = feed?.Title ?? string.Empty;
        article.FeedTitle = FeedTitle;
        IsFavorite = article.IsFavorite;

        if (settings.MarkReadOnOpen && !article.IsRead)
        {
            article.IsRead = true;
            await db.SetReadAsync(article.Id, true);
            Broadcast();
        }
        IsRead = article.IsRead;
        HasPrevious = reading.Neighbor(id, -1) is not null;
        HasNext = reading.Neighbor(id, +1) is not null;

        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        var host = HostOf(article.Link) ?? HostOf(feed?.SiteUrl) ?? HostOf(feed?.Url);
        Html = new HtmlWebViewSource
        {
            Html = HtmlUtil.BuildReaderPage(article, FeedTitle, host, dark, settings.ReaderFontSize, theme.AccentHex),
            BaseUrl = article.Link,
        };
        return true;
    }

    [RelayCommand]
    private async Task OpenInBrowserAsync()
    {
        if (_article?.Link is not { } link) return;
        try
        {
            await Browser.Default.OpenAsync(link, BrowserLaunchMode.SystemPreferred);
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Navigateur", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ShareArticleAsync()
    {
        if (_article is null) return;
        await Share.Default.RequestAsync(new ShareTextRequest
        {
            Title = "Partager l'article",
            Subject = _article.Title,
            Text = _article.Title,
            Uri = _article.Link,
        });
    }

    [RelayCommand]
    private async Task ToggleFavoriteAsync()
    {
        if (_article is null) return;
        _article.IsFavorite = !_article.IsFavorite;
        IsFavorite = _article.IsFavorite;
        await db.SetFavoriteAsync(_article.Id, _article.IsFavorite);
        dialogs.Toast(IsFavorite ? "Ajouté aux favoris" : "Retiré des favoris");
        Broadcast();
    }

    [RelayCommand]
    private async Task MarkUnreadAsync()
    {
        if (_article is null) return;
        _article.IsRead = false;
        IsRead = false;
        await db.SetReadAsync(_article.Id, false);
        Broadcast();
        await Shell.Current.GoToAsync("..");
    }

    private static string? HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host)
            ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host)
            : null;

    private void Broadcast()
    {
        if (_article is not null)
            WeakReferenceMessenger.Default.Send(new ArticleStateChanged(_article.Id, _article.IsRead, _article.IsFavorite));
    }
}
