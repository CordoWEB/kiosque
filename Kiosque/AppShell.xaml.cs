namespace Kiosque;

public partial class AppShell : Shell
{
    static AppShell()
    {
        Routing.RegisterRoute("articles", typeof(ArticlesPage));
        Routing.RegisterRoute("article", typeof(ArticlePage));
        Routing.RegisterRoute("addfeed", typeof(AddFeedPage));
    }

    public AppShell()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        ShareInbox.Received += OnSharedUrl;
        OnSharedUrl(); // URL reçue avant que le Shell ne soit prêt
    }

    private void OnUnloaded(object? sender, EventArgs e) => ShareInbox.Received -= OnSharedUrl;

    private void OnSharedUrl() => Dispatcher.Dispatch(async () =>
    {
        if (ShareInbox.Take() is not { } url) return;
        try
        {
            await GoToAsync($"addfeed?url={Uri.EscapeDataString(url)}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Navigation partage : {ex}");
        }
    });
}
