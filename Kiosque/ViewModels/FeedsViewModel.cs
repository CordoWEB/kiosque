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
            var prefix = Feed.NotificationsMuted ? "Notifications coupées · " : string.Empty;
            var host = Uri.TryCreate(Feed.SiteUrl ?? Feed.Url, UriKind.Absolute, out var u)
                ? u.Host.Replace("www.", string.Empty)
                : Feed.Url;
            return Feed.LastFetchedUtc is { } last ? $"{prefix}{host} · actualisé {Format.Relative(last)}" : prefix + host;
        }
    }
}

/// <summary>Dossier de la liste des abonnements, avec ses flux (<c>Folder</c> null : flux sans dossier).</summary>
public sealed class FeedGroup(string? folder, IReadOnlyList<FeedListItem> items, bool showHeader) : List<FeedListItem>(items)
{
    public string? Folder { get; } = folder;
    public string Name { get; } = folder ?? "Sans dossier";
    public bool ShowHeader { get; } = showHeader;
    public bool IsFolder => Folder is not null;
    public int UnreadCount { get; } = items.Sum(i => i.UnreadCount);
    public bool HasUnread => UnreadCount > 0;
}

/// <summary>Gestion des abonnements.</summary>
public partial class FeedsViewModel(AppDatabase db, FeedService feeds, IDialogService dialogs, SettingsService settings)
    : ObservableObject
{
    private const string NewFolder = "Nouveau dossier…";
    private const string NoFolder = "Sortir du dossier";

    /// <summary>Flux regroupés par dossier, dossiers par ordre alphabétique, flux sans dossier à la fin.</summary>
    [ObservableProperty] private IReadOnlyList<FeedGroup> groups = [];

    [ObservableProperty] private bool isRefreshing;
    [ObservableProperty] private string summary = string.Empty;

    private bool _isRefreshingNow;

    public async Task LoadAsync()
    {
        var list = await db.GetFeedsAsync();
        var counts = await db.GetUnreadCountsAsync();

        var hasFolders = list.Any(f => f.Folder is not null);
        Groups = list
            .GroupBy(f => f.Folder)
            .OrderBy(g => g.Key is null)
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new FeedGroup(g.Key,
                g.Select(f => new FeedListItem(f, counts.GetValueOrDefault(f.Id))).ToList(), hasFolders))
            .ToList();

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

        await db.RenameFeedAsync(item.Feed.Id, title.Trim());
        await ReloadAsync();
    }

    // -------------------------------------------------------- Menus « ⋮ »

    /// <summary>Menu d'un flux : dossier, notifications, renommer, supprimer.</summary>
    [RelayCommand]
    private async Task ShowMenuAsync(FeedListItem? item)
    {
        if (item is null) return;
        const string move = "Ranger dans un dossier…", rename = "Renommer", delete = "Supprimer ce flux";
        var notify = NotifyLabel(item.Feed.NotificationsMuted);

        switch (await dialogs.ChooseAsync(item.Title, [move, notify, rename], delete))
        {
            case move: await MoveToFolderAsync(item); break;
            case rename: await RenameAsync(item); break;
            case delete: await DeleteAsync(item); break;
            case { } choice when choice == notify:
                var muted = !item.Feed.NotificationsMuted;
                await db.SetFeedMutedAsync(item.Feed.Id, muted);
                await LoadAsync();
                ConfirmMuted(muted);
                break;
        }
    }

    /// <summary>Menu d'un dossier : notifications, renommer, supprimer (les flux sont conservés).</summary>
    [RelayCommand]
    private async Task ShowFolderMenuAsync(FeedGroup? group)
    {
        if (group?.Folder is not { } folder) return;
        const string rename = "Renommer le dossier", delete = "Supprimer le dossier";
        var allMuted = group.All(i => i.Feed.NotificationsMuted);
        var notify = NotifyLabel(allMuted);

        switch (await dialogs.ChooseAsync(folder, [notify, rename], delete))
        {
            case rename:
                var name = CleanFolderName(await dialogs.PromptAsync("Renommer le dossier", "Nouveau nom :", folder), except: folder);
                if (name is null || name == folder) return;
                await db.RenameFolderAsync(folder, name);
                await ReloadAsync();
                break;
            case delete:
                await db.RenameFolderAsync(folder, null);
                await ReloadAsync();
                dialogs.Toast("Dossier supprimé, ses flux sont conservés");
                break;
            case { } choice when choice == notify:
                await db.SetFolderMutedAsync(folder, !allMuted);
                await LoadAsync();
                ConfirmMuted(!allMuted);
                break;
        }
    }

    private async Task MoveToFolderAsync(FeedListItem item)
    {
        var current = item.Feed.Folder;
        var others = Groups.Select(g => g.Folder).OfType<string>().Where(f => f != current).ToList();

        var choice = await dialogs.ChooseAsync($"Ranger « {item.Title} »",
            [.. others, NewFolder, .. current is null ? Array.Empty<string>() : [NoFolder]]);
        var folder = choice switch
        {
            null => current,
            NoFolder => null,
            NewFolder => CleanFolderName(await dialogs.PromptAsync("Nouveau dossier", "Nom du dossier :")) ?? current,
            _ => choice,
        };
        if (folder == current) return;

        await db.SetFeedFolderAsync(item.Feed.Id, folder);
        await ReloadAsync();
    }

    /// <summary>Nom saisi sans espaces superflus ; un nom déjà pris (« tech » / « Tech ») désigne le dossier existant.</summary>
    private string? CleanFolderName(string? name, string? except = null)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        return Groups.Select(g => g.Folder)
            .FirstOrDefault(f => f is not null && f != except && string.Equals(f, name, StringComparison.CurrentCultureIgnoreCase)) ?? name;
    }

    private static string NotifyLabel(bool muted) => muted ? "Activer les notifications" : "Couper les notifications";

    private void ConfirmMuted(bool muted) => dialogs.Toast(
        muted ? "Notifications coupées"
        : settings.NotificationsEnabled ? "Notifications activées"
        : "Activez aussi les notifications dans les réglages");

    /// <summary>Recharge l'écran et prévient les autres onglets.</summary>
    private async Task ReloadAsync()
    {
        await LoadAsync();
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
    }

    [RelayCommand]
    private Task OpenFolderAsync(FeedGroup? group) =>
        group?.Folder is { } folder
            ? Shell.Current.GoToAsync($"articles?folder={Uri.EscapeDataString(folder)}")
            : Task.CompletedTask;

    [RelayCommand]
    private async Task DeleteAsync(FeedListItem? item)
    {
        if (item is null) return;
        if (!await dialogs.ConfirmAsync("Supprimer ce flux",
                $"Supprimer « {item.Title} » et tous ses articles (favoris compris) ?", "Supprimer"))
            return;

        await db.DeleteFeedAsync(item.Feed.Id);
        await ReloadAsync();
    }
}
