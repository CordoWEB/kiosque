using Android.Webkit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;

namespace Kiosque.Droid;

/// <summary>
/// Client WebView du lecteur : sert les images depuis le cache disque (lecture hors ligne)
/// et, en mode « Vignettes et images des articles », conserve celles qui manquent au passage.
/// Hérite du client de MAUI : la navigation (liens ouverts à l'extérieur) reste inchangée.
/// </summary>
public sealed class CachingWebViewClient(WebViewHandler handler) : MauiWebViewClient(handler)
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".svg"];

    // Appelée par la WebView sur un thread d'arrière-plan : on peut y attendre un téléchargement.
    public override WebResourceResponse? ShouldInterceptRequest(global::Android.Webkit.WebView? view, IWebResourceRequest? request)
    {
        try
        {
            if (request is { IsForMainFrame: false, Method: "GET" } &&
                request.Url?.ToString() is { } url &&
                url.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                IPlatformApplication.Current?.Services.GetService<ImageCacheService>() is { Mode: not ImageCacheMode.Off } cache)
            {
                var path = cache.GetCachedPath(url);

                if (path is null && cache.Mode == ImageCacheMode.All && LooksLikeImage(request, url) &&
                    Connectivity.Current.NetworkAccess == NetworkAccess.Internet)
                {
                    path = cache.GetOrDownloadAsync(url).GetAwaiter().GetResult();
                }

                if (path is not null)
                    return new WebResourceResponse(ImageCacheService.MimeOf(path), null, File.OpenRead(path));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Lecteur, image en cache : {ex.Message}");
        }

        return base.ShouldInterceptRequest(view, request);
    }

    private static bool LooksLikeImage(IWebResourceRequest request, string url)
    {
        if (request.RequestHeaders is { } headers &&
            headers.TryGetValue("Accept", out var accept) &&
            accept?.Contains("image/", StringComparison.OrdinalIgnoreCase) == true)
            return true;

        var path = url.Split('?', '#')[0];
        return ImageExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }
}
