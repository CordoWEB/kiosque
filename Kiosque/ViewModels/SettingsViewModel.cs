namespace Kiosque.ViewModels;

/// <summary>Pastille de couleur proposée dans les réglages.</summary>
public partial class PaletteOption(ColorPalette palette) : ObservableObject
{
    public ColorPalette Palette { get; } = palette;
    public string Name => Palette.Name;
    public Color Swatch => Palette.LightColor;

    [ObservableProperty] private bool isSelected;
}

/// <summary>Réglages. Chaque modification est enregistrée immédiatement.</summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly INotificationService _notifications;
    private readonly IBackgroundRefreshScheduler _scheduler;
    private readonly OpmlService _opml;
    private readonly FeedService _feeds;
    private readonly IDialogService _dialogs;
    private readonly ThemeService _theme;
    private readonly ImageCacheService _images;
    private readonly IAppUpdateService _updates;
    private bool _loading;

    public SettingsViewModel(SettingsService settings, INotificationService notifications,
        IBackgroundRefreshScheduler scheduler, OpmlService opml, FeedService feeds, IDialogService dialogs,
        ThemeService theme, ImageCacheService images, IAppUpdateService updates)
    {
        _updates = updates;
        _theme = theme;
        _images = images;
        _settings = settings;
        _notifications = notifications;
        _scheduler = scheduler;
        _opml = opml;
        _feeds = feeds;
        _dialogs = dialogs;
        Load();
    }

    public string[] RefreshOptions => SettingsService.RefreshLabels;
    public string[] RetentionOptions => SettingsService.RetentionLabels;
    public string[] ThemeOptions => SettingsService.ThemeLabels;
    public string[] ImageCacheOptions => SettingsService.ImageCacheLabels;
    public string[] ImageCacheSizeOptions => SettingsService.ImageCacheSizeLabels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageCacheEnabled))]
    private int imageCacheIndex;

    [ObservableProperty] private bool imageWifiOnly;
    [ObservableProperty] private int imageCacheSizeIndex;
    [ObservableProperty] private string imageCacheUsage = string.Empty;

    public bool ImageCacheEnabled => ImageCacheIndex > 0;
    public string AppVersion => $"Kiosque {AppInfo.Current.VersionString}";

    [RelayCommand]
    private Task CheckForUpdateAsync() => _updates.CheckAsync(manual: true);

    // ---------------------------------------------------------- Nous contacter

    public string ContactIntro =>
        $"Kiosque est édité par {AppContact.Publisher}. Une question, un flux qui ne fonctionne pas, une suggestion : écrivez-nous.";
    public string ContactEmail => AppContact.Email;
    public string WebsiteLabel => AppContact.WebsiteLabel;

    [RelayCommand]
    private async Task ContactByEmailAsync()
    {
        try
        {
            if (Email.Default.IsComposeSupported)
            {
                await Email.Default.ComposeAsync(new EmailMessage
                {
                    Subject = $"Kiosque {AppInfo.Current.VersionString}",
                    To = [AppContact.Email],
                });
                return;
            }
            await Launcher.Default.OpenAsync(new Uri($"mailto:{AppContact.Email}"));
        }
        catch (Exception)
        {
            // Aucune application de messagerie : on copie l'adresse
            await Clipboard.Default.SetTextAsync(AppContact.Email);
            _dialogs.Toast($"Adresse copiée : {AppContact.Email}");
        }
    }

    [RelayCommand]
    private Task OpenWebsiteAsync() => OpenUrlAsync(AppContact.Website);

    [RelayCommand]
    private Task OpenPrivacyAsync() => OpenUrlAsync(AppContact.PrivacyPage);

    private async Task OpenUrlAsync(string url)
    {
        try { await Browser.Default.OpenAsync(url, BrowserLaunchMode.SystemPreferred); }
        catch (Exception ex) { await _dialogs.AlertAsync("Navigateur", ex.Message); }
    }

    /// <summary>Palettes de couleurs proposées (pastilles).</summary>
    public IReadOnlyList<PaletteOption> Palettes { get; } =
        ThemeService.Palettes.Select(p => new PaletteOption(p)).ToList();

    [ObservableProperty] private string paletteName = string.Empty;

    [ObservableProperty] private int refreshIndex;
    [ObservableProperty] private bool refreshOnStart;
    [ObservableProperty] private bool notificationsEnabled;
    [ObservableProperty] private bool markReadOnOpen;
    [ObservableProperty] private bool showThumbnails;
    [ObservableProperty] private int themeIndex;
    [ObservableProperty] private int retentionIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontSizeLabel))]
    private double fontSize;

    public string FontSizeLabel => $"Taille du texte : {FontSize:0}";

    private void Load()
    {
        _loading = true;
        RefreshIndex = Math.Max(0, Array.IndexOf(SettingsService.RefreshChoices, _settings.RefreshIntervalMinutes));
        RetentionIndex = Math.Max(0, Array.IndexOf(SettingsService.RetentionChoices, _settings.RetentionDays));
        RefreshOnStart = _settings.RefreshOnStart;
        NotificationsEnabled = _settings.NotificationsEnabled && _notifications.CanNotify;
        MarkReadOnOpen = _settings.MarkReadOnOpen;
        ShowThumbnails = _settings.ShowThumbnails;
        ThemeIndex = _settings.ThemeIndex;
        FontSize = _settings.ReaderFontSize;
        MarkSelectedPalette(_theme.CurrentPalette.Key);
        ImageCacheIndex = Math.Clamp(_settings.ImageCacheMode, 0, SettingsService.ImageCacheLabels.Length - 1);
        ImageWifiOnly = _settings.ImageCacheWifiOnly;
        ImageCacheSizeIndex = Math.Max(0, Array.IndexOf(SettingsService.ImageCacheSizeChoices, _settings.ImageCacheMaxMb));
        _loading = false;
    }

    partial void OnRefreshIndexChanged(int value)
    {
        if (_loading || value < 0) return;
        _settings.RefreshIntervalMinutes = SettingsService.RefreshChoices[value];
        _scheduler.Apply(_settings.RefreshIntervalMinutes);
    }

    partial void OnRetentionIndexChanged(int value)
    {
        if (_loading || value < 0) return;
        _settings.RetentionDays = SettingsService.RetentionChoices[value];
    }

    partial void OnRefreshOnStartChanged(bool value)
    {
        if (!_loading) _settings.RefreshOnStart = value;
    }

    partial void OnMarkReadOnOpenChanged(bool value)
    {
        if (!_loading) _settings.MarkReadOnOpen = value;
    }

    partial void OnShowThumbnailsChanged(bool value)
    {
        if (_loading) return;
        _settings.ShowThumbnails = value;
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (_loading || value < 0) return;
        _theme.SetMode(value);
    }

    [RelayCommand]
    private void SelectPalette(PaletteOption? option)
    {
        if (option is null || option.IsSelected) return;
        _theme.SetPalette(option.Palette.Key);
        MarkSelectedPalette(option.Palette.Key);
    }

    private void MarkSelectedPalette(string key)
    {
        foreach (var p in Palettes) p.IsSelected = p.Palette.Key == key;
        PaletteName = Palettes.FirstOrDefault(p => p.IsSelected)?.Name ?? string.Empty;
    }

    partial void OnFontSizeChanged(double value)
    {
        if (_loading) return;
        var rounded = Math.Round(value);
        if (Math.Abs(rounded - value) > 0.001)
        {
            FontSize = rounded;
            return;
        }
        _settings.ReaderFontSize = rounded;
    }

    partial void OnNotificationsEnabledChanged(bool value)
    {
        if (_loading) return;
        if (value) _ = EnableNotificationsAsync();
        else _settings.NotificationsEnabled = false;
    }

    private async Task EnableNotificationsAsync()
    {
        if (!await _notifications.RequestPermissionAsync())
        {
            _loading = true;
            NotificationsEnabled = false;
            _loading = false;
            await _dialogs.AlertAsync("Notifications",
                "L'autorisation a été refusée. Vous pouvez l'accorder dans Paramètres Android › Applications › Kiosque › Notifications.");
            return;
        }

        _settings.NotificationsEnabled = true;
        if (_settings.RefreshIntervalMinutes == 0)
            await _dialogs.AlertAsync("Notifications",
                "Les notifications sont envoyées lors de l'actualisation automatique : choisissez aussi une fréquence.");
    }

    // ------------------------------------------------------- Images hors ligne

    partial void OnImageCacheIndexChanged(int value)
    {
        if (_loading || value < 0) return;
        var before = _settings.ImageCacheMode;
        _settings.ImageCacheMode = value;
        // Activation (ou passage aux images des articles) : on prépare tout de suite les articles récents
        if (value > before) _ = PrefetchAndRefreshUsageAsync();
    }

    partial void OnImageWifiOnlyChanged(bool value)
    {
        if (!_loading) _settings.ImageCacheWifiOnly = value;
    }

    partial void OnImageCacheSizeIndexChanged(int value)
    {
        if (_loading || value < 0) return;
        _settings.ImageCacheMaxMb = SettingsService.ImageCacheSizeChoices[value];
    }

    /// <summary>À appeler à l'affichage de la page : espace occupé par les images.</summary>
    public async Task RefreshImageCacheUsageAsync()
    {
        var bytes = await Task.Run(() => _images.GetSizeBytes());
        ImageCacheUsage = bytes == 0 ? "Aucune image en cache" : $"Espace utilisé : {ImageCacheService.FormatSize(bytes)}";
    }

    private async Task PrefetchAndRefreshUsageAsync()
    {
        _dialogs.Toast("Téléchargement des images des articles récents…");
        await _images.PrefetchRecentAsync();
        await RefreshImageCacheUsageAsync();
    }

    [RelayCommand]
    private async Task ClearImageCacheAsync()
    {
        if (!await _dialogs.ConfirmAsync("Vider le cache des images",
                "Les images conservées pour la lecture hors ligne seront supprimées. Elles seront retéléchargées si besoin.",
                "Vider"))
            return;
        await _images.ClearAsync();
        await RefreshImageCacheUsageAsync();
        _dialogs.Toast("Cache des images vidé");
    }

    [RelayCommand]
    private async Task PurgeNowAsync()
    {
        var removed = await _feeds.CleanupAsync();
        WeakReferenceMessenger.Default.Send(new DataChanged(this));
        _dialogs.Toast(removed == 0 ? "Rien à supprimer" : $"{Format.Plural(removed, "article supprimé", "articles supprimés")}");
    }

    [RelayCommand]
    private async Task ImportOpmlAsync()
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Choisir un fichier OPML",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.Android] = ["*/*"],
                }),
            });
            if (file is null) return;

            await using var stream = await file.OpenReadAsync();
            var added = await _opml.ImportAsync(stream);
            WeakReferenceMessenger.Default.Send(new DataChanged(this));

            if (added == 0)
            {
                await _dialogs.AlertAsync("Import OPML", "Aucun nouveau flux dans ce fichier.");
                return;
            }

            _dialogs.Toast($"{Format.Plural(added, "flux importé", "flux importés")} — actualisation…");
            var result = await _feeds.RefreshAllAsync();
            WeakReferenceMessenger.Default.Send(new DataChanged(this));
            _dialogs.Toast(Format.Plural(result.NewArticles.Count, "article récupéré", "articles récupérés"));
        }
        catch (Exception ex)
        {
            await _dialogs.AlertAsync("Import OPML", FeedService.Describe(ex));
        }
    }

    [RelayCommand]
    private async Task ExportOpmlAsync()
    {
        try
        {
            var path = await _opml.ExportToFileAsync();
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "Exporter mes abonnements",
                File = new ShareFile(path, "text/x-opml"),
            });
        }
        catch (Exception ex)
        {
            await _dialogs.AlertAsync("Export OPML", ex.Message);
        }
    }
}
