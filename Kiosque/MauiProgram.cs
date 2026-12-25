using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Kiosque;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        // Encodages historiques (windows-1252, iso-8859-15…) encore utilisés par certains flux.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        ConfigureReaderWebView();

        var services = builder.Services;

        // HTTP : un seul client pour toute l'application
        services.AddSingleton(_ =>
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = true,
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(25),
                MaxResponseContentBufferSize = 10 * 1024 * 1024,
            };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Linux; Android) Kiosque/1.0 (lecteur RSS)");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
                "application/rss+xml, application/atom+xml, application/rdf+xml;q=0.9, " +
                "application/xml;q=0.9, text/xml;q=0.9, text/html;q=0.8, */*;q=0.5");
            return client;
        });

        // Services
        services.AddSingleton<AppDatabase>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<FeedParser>();
        services.AddSingleton<ImageCacheService>();
        services.AddSingleton<ReadingList>();
        services.AddSingleton<FeedService>();
        services.AddSingleton<OpmlService>();
        services.AddSingleton<IDialogService, DialogService>();
#if ANDROID
        services.AddSingleton<INotificationService, Droid.AndroidNotificationService>();
        services.AddSingleton<IBackgroundRefreshScheduler, Droid.AndroidRefreshScheduler>();
        services.AddSingleton<IAppUpdateService, Droid.AndroidAppUpdateService>();
#endif

        // ViewModels
        services.AddTransient<ArticlesViewModel>();
        services.AddTransient<ArticleViewModel>();
        services.AddTransient<FeedsViewModel>();
        services.AddTransient<AddFeedViewModel>();
        services.AddTransient<SettingsViewModel>();

        // Pages (résolues automatiquement par Shell)
        services.AddTransient<HomePage>();
        services.AddTransient<FavoritesPage>();
        services.AddTransient<ArticlesPage>();
        services.AddTransient<ArticlePage>();
        services.AddTransient<FeedsPage>();
        services.AddTransient<AddFeedPage>();
        services.AddTransient<SettingsPage>();

        return builder.Build();
    }

    /// <summary>WebView du lecteur : JavaScript désactivé, images http autorisées, fond transparent, images en cache.</summary>
    private static void ConfigureReaderWebView()
    {
        Microsoft.Maui.Handlers.WebViewHandler.Mapper.AppendToMapping("KiosqueReader", (handler, _) =>
        {
#if ANDROID
            var settings = handler.PlatformView.Settings;
            settings.JavaScriptEnabled = false;
            settings.MixedContentMode = global::Android.Webkit.MixedContentHandling.AlwaysAllow;
            settings.SetSupportZoom(false);
            handler.PlatformView.SetBackgroundColor(global::Android.Graphics.Color.Transparent);
            // Images servies depuis le cache disque (lecture hors ligne)
            if (handler is Microsoft.Maui.Handlers.WebViewHandler webViewHandler)
                handler.PlatformView.SetWebViewClient(new Droid.CachingWebViewClient(webViewHandler));
#endif
        });
    }
}
