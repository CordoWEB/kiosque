namespace Kiosque;

public partial class App : Application
{
    private readonly SettingsService _settings;
    private readonly ThemeService _theme;
    private readonly IBackgroundRefreshScheduler _scheduler;
    private readonly IAppUpdateService _updates;

    public App(SettingsService settings, ThemeService theme, IBackgroundRefreshScheduler scheduler,
        IAppUpdateService updates)
    {
        InitializeComponent();
        _settings = settings;
        _theme = theme;
        _scheduler = scheduler;
        _updates = updates;
        // Mode clair / sombre + palette de couleurs, avant la création des pages
        _theme.Initialize(this);
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new AppShell()) { Title = "Kiosque" };

    protected override void OnStart()
    {
        base.OnStart();
        // L'activité Android existe maintenant : on peut teinter la barre d'état.
        _theme.ApplyColors(this);
        // (Re)planifie l'actualisation en arrière-plan selon les réglages.
        _scheduler.Apply(_settings.RefreshIntervalMinutes);
        // Nouvelle version sur le Play Store ?
        _ = _updates.CheckAsync();
    }

    protected override void OnResume()
    {
        base.OnResume();
        _ = _updates.CheckAsync();
    }

    protected override void OnSleep()
    {
        _updates.Pause();
        base.OnSleep();
    }
}
