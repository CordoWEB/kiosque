namespace Kiosque.Services;

/// <summary>
/// Palette de couleurs d'accent. <see cref="Light"/> sert en mode clair (barre, boutons, liens),
/// <see cref="Dark"/> en mode sombre. Contrastes vérifiés (WCAG AA, ≥ 4,5:1) :
/// blanc sur Light, Light sur fond clair, Dark sur fond sombre.
/// </summary>
public sealed record ColorPalette(string Key, string Name, string Light, string Dark)
{
    public Color LightColor => Color.FromArgb(Light);
    public Color DarkColor => Color.FromArgb(Dark);
}

/// <summary>
/// Applique le mode (système / clair / sombre) et la palette de couleurs.
/// Les couleurs sont publiées comme ressources dynamiques de l'application
/// (Accent, AccentBrush, OnAccent, NavBarBackground, ChipBackground) : tout l'écran change à chaud.
/// </summary>
public sealed class ThemeService(SettingsService settings)
{
    public static IReadOnlyList<ColorPalette> Palettes { get; } =
    [
        new("kiosque", "Kiosque", "#C8410C", "#FF8A50"),
        new("ocean", "Océan", "#1864AB", "#74C0FC"),
        new("foret", "Forêt", "#2B7A3A", "#69DB7C"),
        new("lavande", "Lavande", "#6741D9", "#B197FC"),
        new("framboise", "Framboise", "#C2255C", "#F783AC"),
        new("lagon", "Lagon", "#0B7285", "#3BC9DB"),
        new("ambre", "Ambre", "#A85D00", "#FFC34D"),
        new("ardoise", "Ardoise", "#495A6B", "#A5B4C4"),
    ];

    private static readonly Color SurfaceLight = Color.FromArgb("#FFFFFF");
    private static readonly Color SurfaceDark = Color.FromArgb("#121212");
    private static readonly Color NavDark = Color.FromArgb("#1C1C1E");

    private bool _initialized;

    public ColorPalette CurrentPalette =>
        Palettes.FirstOrDefault(p => p.Key == settings.ColorPaletteKey) ?? Palettes[0];

    public bool IsDark => Application.Current?.RequestedTheme == AppTheme.Dark;

    /// <summary>Couleur d'accent actuelle (hexadécimal), utilisée aussi par le lecteur HTML.</summary>
    public string AccentHex => IsDark ? CurrentPalette.Dark : CurrentPalette.Light;

    /// <summary>À appeler une fois au démarrage, avant l'affichage des pages.</summary>
    public void Initialize(Application app)
    {
        if (_initialized) return;
        _initialized = true;
        ApplyMode(app);
        ApplyColors(app);
        // Bascule clair / sombre du système : on recalcule les couleurs.
        app.RequestedThemeChanged += (_, _) => MainThread.BeginInvokeOnMainThread(() => ApplyColors(app));
    }

    /// <summary>Applique le mode choisi (0 = système, 1 = clair, 2 = sombre).</summary>
    public void SetMode(int themeIndex)
    {
        settings.ThemeIndex = themeIndex;
        if (Application.Current is not { } app) return;
        ApplyMode(app);
        ApplyColors(app);
    }

    public void SetPalette(string key)
    {
        settings.ColorPaletteKey = key;
        if (Application.Current is { } app) ApplyColors(app);
    }

    private void ApplyMode(Application app) =>
        app.UserAppTheme = settings.ThemeIndex switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.Unspecified,
        };

    /// <summary>Publie les couleurs dérivées de la palette pour le mode courant.</summary>
    public void ApplyColors(Application? app = null)
    {
        app ??= Application.Current;
        if (app is null) return;

        var palette = CurrentPalette;
        var dark = app.RequestedTheme == AppTheme.Dark;
        var accent = dark ? palette.DarkColor : palette.LightColor;
        var navBar = dark ? NavDark : palette.LightColor;

        var r = app.Resources;
        r["Accent"] = accent;
        r["AccentBrush"] = new SolidColorBrush(accent);
        r["OnAccent"] = dark ? SurfaceDark : Colors.White;
        r["NavBarBackground"] = navBar;
        r["ChipBackground"] = dark ? Blend(SurfaceDark, accent, 0.22f) : Blend(SurfaceLight, accent, 0.13f);

        ApplyStatusBar(navBar);
    }

    /// <summary>Barre d'état Android : teinte un peu plus foncée que la barre de navigation.</summary>
    private static void ApplyStatusBar(Color navBar)
    {
#if ANDROID
        var statusBar = navBar.WithLuminosity(navBar.GetLuminosity() * 0.82f);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
#pragma warning disable CA1422 // Sans effet (mais sans risque) à partir d'Android 15, en affichage bord à bord
                Platform.CurrentActivity?.Window?.SetStatusBarColor(
                    global::Android.Graphics.Color.ParseColor(statusBar.ToArgbHex()));
#pragma warning restore CA1422
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Barre d'état : {ex.Message}");
            }
        });
#endif
    }

    private static Color Blend(Color from, Color to, float amount) => new(
        from.Red + (to.Red - from.Red) * amount,
        from.Green + (to.Green - from.Green) * amount,
        from.Blue + (to.Blue - from.Blue) * amount);
}
