namespace Kiosque.Services;

/// <summary>Préférences utilisateur (stockées via Preferences / SharedPreferences).</summary>
public sealed class SettingsService
{
    private static IPreferences P => Preferences.Default;

    public static readonly int[] RefreshChoices = [0, 15, 30, 60, 180, 360, 720];
    public static readonly string[] RefreshLabels =
        ["Manuelle uniquement", "Toutes les 15 min", "Toutes les 30 min", "Toutes les heures",
         "Toutes les 3 h", "Toutes les 6 h", "Toutes les 12 h"];

    public static readonly int[] RetentionChoices = [7, 30, 90, 0];
    public static readonly string[] RetentionLabels = ["7 jours", "30 jours", "90 jours", "Toujours"];

    public static readonly string[] ImageCacheLabels =
        ["Désactivées", "Vignettes seulement", "Vignettes et images des articles"];

    public static readonly int[] ImageCacheSizeChoices = [100, 250, 500, 1000];
    public static readonly string[] ImageCacheSizeLabels = ["100 Mo", "250 Mo", "500 Mo", "1 Go"];

    public static readonly string[] ThemeLabels = ["Selon le système", "Clair", "Sombre"];

    public int RefreshIntervalMinutes
    {
        get => P.Get(nameof(RefreshIntervalMinutes), 60);
        set => P.Set(nameof(RefreshIntervalMinutes), value);
    }

    public bool RefreshOnStart
    {
        get => P.Get(nameof(RefreshOnStart), true);
        set => P.Set(nameof(RefreshOnStart), value);
    }

    public bool NotificationsEnabled
    {
        get => P.Get(nameof(NotificationsEnabled), false);
        set => P.Set(nameof(NotificationsEnabled), value);
    }

    public int RetentionDays
    {
        get => P.Get(nameof(RetentionDays), 30);
        set => P.Set(nameof(RetentionDays), value);
    }

    public bool MarkReadOnOpen
    {
        get => P.Get(nameof(MarkReadOnOpen), true);
        set => P.Set(nameof(MarkReadOnOpen), value);
    }

    public bool ShowThumbnails
    {
        get => P.Get(nameof(ShowThumbnails), true);
        set => P.Set(nameof(ShowThumbnails), value);
    }

    public double ReaderFontSize
    {
        get => P.Get(nameof(ReaderFontSize), 17d);
        set => P.Set(nameof(ReaderFontSize), value);
    }

    /// <summary>0 = système, 1 = clair, 2 = sombre.</summary>
    public int ThemeIndex
    {
        get => P.Get(nameof(ThemeIndex), 0);
        set => P.Set(nameof(ThemeIndex), value);
    }

    /// <summary>Images hors ligne : 0 = désactivées, 1 = vignettes, 2 = vignettes et images des articles.</summary>
    public int ImageCacheMode
    {
        get => P.Get(nameof(ImageCacheMode), 1);
        set => P.Set(nameof(ImageCacheMode), value);
    }

    /// <summary>Téléchargement automatique des images uniquement en Wi-Fi.</summary>
    public bool ImageCacheWifiOnly
    {
        get => P.Get(nameof(ImageCacheWifiOnly), true);
        set => P.Set(nameof(ImageCacheWifiOnly), value);
    }

    public int ImageCacheMaxMb
    {
        get => P.Get(nameof(ImageCacheMaxMb), 250);
        set => P.Set(nameof(ImageCacheMaxMb), value);
    }

    /// <summary>Vrai une fois la sélection de flux de départ proposée (premier lancement).</summary>
    public bool DefaultFeedsInstalled
    {
        get => P.Get(nameof(DefaultFeedsInstalled), false);
        set => P.Set(nameof(DefaultFeedsInstalled), value);
    }

    /// <summary>Dernière mise à jour refusée par l'utilisateur (code de version), et quand.</summary>
    public int DeclinedUpdateVersion
    {
        get => P.Get(nameof(DeclinedUpdateVersion), 0);
        set => P.Set(nameof(DeclinedUpdateVersion), value);
    }

    public DateTime DeclinedUpdateUtc
    {
        get => P.Get(nameof(DeclinedUpdateUtc), DateTime.MinValue);
        set => P.Set(nameof(DeclinedUpdateUtc), value);
    }

    /// <summary>Vrai une fois les flux de la sélection de départ rangés dans des dossiers (version 1.0.4).</summary>
    public bool DefaultFoldersApplied
    {
        get => P.Get(nameof(DefaultFoldersApplied), false);
        set => P.Set(nameof(DefaultFoldersApplied), value);
    }

    /// <summary>Clé de la palette de couleurs (voir <see cref="ThemeService.Palettes"/>).</summary>
    public string ColorPaletteKey
    {
        get => P.Get(nameof(ColorPaletteKey), "kiosque");
        set => P.Set(nameof(ColorPaletteKey), value);
    }
}
