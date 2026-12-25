namespace Kiosque.Views;

public partial class ArticlePage : ContentPage
{
    private bool _contentLoaded;

    public ArticlePage(ArticleViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }

    private void OnNavigated(object? sender, WebNavigatedEventArgs e) => _contentLoaded = true;

    /// <summary>
    /// Une fois l'article affiché, tout lien touché s'ouvre à l'extérieur
    /// (onglet personnalisé du navigateur, ou application dédiée pour mailto:).
    /// </summary>
    private async void OnNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (!_contentLoaded) return;

        e.Cancel = true;
        var url = e.Url;
        try
        {
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                await Browser.Default.OpenAsync(url, BrowserLaunchMode.SystemPreferred);
            else if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                await Launcher.Default.OpenAsync(new Uri(url));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Lien externe : {ex.Message}");
        }
    }
}
