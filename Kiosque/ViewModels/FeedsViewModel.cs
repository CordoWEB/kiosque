namespace Kiosque.ViewModels;

/// <summary>Élément de la liste des abonnements.</summary>
public partial class FeedListItem : ObservableObject
{
    private static readonly Color[] Palette =
    [
        Color.FromArgb("#D9480F"), Color.FromArgb("#1971C2"), Color.FromArgb("#2B8A3E"),
        Color.FromArgb("#862E9C"), Color.FromArgb("#C2255C"), Color.FromArgb("#0B7285"),
        Color.FromArgb("#E67700"), Color.FromArgb("#5C7CFA"),
    ];

    public FeedListItem(Feed feed, int unread)
    {
        Feed = feed;
        UnreadCount = unread;
    }

    public Feed Feed { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int unreadCount;

    public bool HasUnread => UnreadCount > 0;
    public string Title => Feed.Title;
    public bool HasError => Feed.LastError is not null;
    public string? IconUrl => Feed.IconUrl;
    public bool HasIcon => !string.IsNullOrEmpty(Feed.IconUrl);

    public string Initial =>
        Feed.Title.FirstOrDefault(char.IsLetterOrDigit) is var c && c != default
            ? char.ToUpperInvariant(c).ToString()
            : "#";

    public Color AvatarColor => Palette[Feed.Url.Sum(ch => ch) % Palette.Length];

    public string Subtitle
    {
        get
        {
            if (Feed.LastError is { } error) return $"⚠ {error}";
            var host = Uri.TryCreate(Feed.SiteUrl ?? Feed.Url, UriKind.Absolute, out var u)
                ? u.Host.Replace("www.", string.Empty)
                : Feed.Url;
            return Feed.LastFetchedUtc is { } last ? $"{host} · actualisé {Format.Relative(last)}" : host;
        }
    }

    public void Rename(string title)
    {
        Feed.Title = title;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Initial));
    }
}

/// <summary>Gestion des abonnements.</summary>
public partial class FeedsViewModel(AppDatabase db, FeedService feeds, IDialogService dialogs) : ObservableObject
{
    public ObservableCollection<FeedListItem> Feeds { get; } = [];

    [ObservableProperty] private bool isRefreshing;
    [ObservableProperty] private string summary = string.Empty;

    private bool _isRefreshingNow;

    public async Task LoadAsync()
    {
        var list = await db.GetFeedsAsync();
        var counts = await db.GetUnreadCountsAsync();

        Feeds.Clear();
        foreach (var f in list)
            Feeds.Add(new FeedListItem(f, counts.GetValueOrDefault(f.Id)));

        var unread = counts.Values.Sum();
        Summary = list.Count == 0
            ? string.Empty
            : $"{Format.Plural(list.Count, "flux", "flux")} · {Format.Plural(unread, "non lu", "non lus")}";
    }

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
                dialogs.Toast("Pas de connexion Internet");
                return;
            }
            var result = await feeds.RefreshAllAsync();
            await LoadAsync();
            WeakReferenceMessenger.Default.Send(new DataChanged(this));
            dialogs.Toast(result.NewArticles.Count == 0
                ? "Aucun nouvel article"
                : Format.Plural(result.NewArticles.Count, "nouvel article", "nouveaux articles"));
        }
        catch (Exception ex)
        {
            await dialogs.AlertAsync("Actualisation impossible", FeedService.Describe(ex));
        }
        finally
        {
            _isRefreshingNow = false;
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private Task AddAsync() => Shell.Current.GoToAsync("addfeed");

    [RelayCommand]
    private Task OpenAsync(FeedListItem? item) =>
        item is null ? Task.CompletedTask : Shell.Current.GoToAsync($"articles?feedId={item.Feed.Id}");

    [RelayCommand]
    private async Task RenameAsync(FeedListItem? item)
    {
        if (item is null) return;
        var title = await dialogs.PromptAsync("Renommer le flux", "Nouveau nom :", item.Title);
        if (string.IsNullOrWhiteSpace(title) || title.Trim() == item.Title) return;

        item.Rename(title.Trim());
        await db.SaveFeedAsync(item.Feed);
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
    }

    [RelayCommand]
    private async Task DeleteAsync(FeedListItem? item)
    {
        if (item is null) return;
        if (!await dialogs.ConfirmAsync("Se désabonner",
                $"Supprimer « {item.Title} » et tous ses articles (favoris compris) ?", "Supprimer"))
            return;

        await db.DeleteFeedAsync(item.Feed.Id);
        Feeds.Remove(item);
        await LoadAsync();
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
    }
}
