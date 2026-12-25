using System.Security.Cryptography;
using System.Text;

namespace Kiosque.Services;

/// <summary>Ce qui est conservé pour la lecture hors ligne.</summary>
public enum ImageCacheMode
{
    Off = 0,
    Thumbnails = 1,
    All = 2,
}

/// <summary>
/// Cache disque des images (vignettes et images des articles) pour la lecture hors ligne.
/// Un fichier par URL (nom = SHA-1 de l'URL), éviction des moins récemment utilisés
/// au-delà de la taille maximale choisie dans les réglages.
/// </summary>
public sealed class ImageCacheService(HttpClient http, AppDatabase db, SettingsService settings)
{
    private const long MaxImageBytes = 8 * 1024 * 1024;   // une image plus lourde n'est pas conservée
    private const int MaxImagesPerArticle = 12;
    private const int PrefetchArticles = 150;              // non lus + favoris les plus récents
    private const int MaxParallel = 4;

    private static readonly string Folder = Path.Combine(FileSystem.CacheDirectory, "images");
    private readonly SemaphoreSlim _prefetchGate = new(1, 1);
    private readonly object _trimLock = new();

    public ImageCacheMode Mode => (ImageCacheMode)settings.ImageCacheMode;

    // ------------------------------------------------------------- Lecture

    /// <summary>Chemin du fichier en cache pour cette URL, ou null.</summary>
    public string? GetCachedPath(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var path = PathFor(url);
        if (!File.Exists(path)) return null;
        Touch(path);
        return path;
    }

    /// <summary>Source d'une vignette : le fichier local s'il existe, sinon l'URL (chargée par MAUI).</summary>
    public ImageSource? ThumbnailFor(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (Mode != ImageCacheMode.Off && GetCachedPath(url) is { } path)
            return ImageSource.FromFile(path);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? ImageSource.FromUri(uri) : null;
    }

    /// <summary>Type MIME déduit des premiers octets du fichier.</summary>
    public static string MimeOf(string path)
    {
        Span<byte> h = stackalloc byte[16];
        int n;
        using (var fs = File.OpenRead(path)) n = fs.Read(h);
        h = h[..n];
        if (n >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return "image/jpeg";
        if (n >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47) return "image/png";
        if (n >= 6 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F') return "image/gif";
        if (n >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F' && h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P') return "image/webp";
        if (n >= 12 && h[4] == 'f' && h[5] == 't' && h[6] == 'y' && h[7] == 'p') return "image/avif";
        if (n >= 1 && (h[0] == '<' || h[0] == 0xEF)) return "image/svg+xml";
        return "application/octet-stream";
    }

    // ------------------------------------------------------- Téléchargement

    /// <summary>Renvoie le fichier en cache, en le téléchargeant si besoin. Null en cas d'échec.</summary>
    public async Task<string?> GetOrDownloadAsync(string url, CancellationToken ct = default)
    {
        if (GetCachedPath(url) is { } cached) return cached;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentType?.MediaType is { } type &&
                !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
            if (response.Content.Headers.ContentLength > MaxImageBytes) return null;

            Directory.CreateDirectory(Folder);
            var path = PathFor(url);
            var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";

            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(temp))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaxImageBytes) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                if (total > MaxImageBytes)
                {
                    output.Close();
                    File.Delete(temp);
                    return null;
                }
            }

            File.Move(temp, path, overwrite: true); // écriture atomique
            TrimIfNeeded();
            return path;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Cache image {url} : {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Télécharge les images des articles récents non lus et des favoris, selon le mode choisi.
    /// Ignoré si une autre préparation est en cours, ou hors Wi-Fi quand « Wi-Fi uniquement » est activé.
    /// </summary>
    public async Task PrefetchRecentAsync(CancellationToken ct = default)
    {
        if (Mode == ImageCacheMode.Off) return;
        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet) return;
        if (settings.ImageCacheWifiOnly && !Connectivity.Current.ConnectionProfiles.Contains(ConnectionProfile.WiFi)) return;
        if (!await _prefetchGate.WaitAsync(0, ct)) return;

        try
        {
            var articles = await db.GetArticlesForImageCacheAsync(PrefetchArticles);
            var urls = new List<string>();
            foreach (var a in articles)
            {
                if (!string.IsNullOrEmpty(a.ImageUrl)) urls.Add(a.ImageUrl);
                if (Mode == ImageCacheMode.All)
                {
                    var baseUri = Uri.TryCreate(a.Link, UriKind.Absolute, out var u) ? u : null;
                    urls.AddRange(HtmlUtil.AllImages(a.ContentHtml, baseUri, MaxImagesPerArticle));
                }
            }

            var todo = urls.Distinct().Where(u => !File.Exists(PathFor(u))).ToList();
            await Parallel.ForEachAsync(
                todo, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct },
                async (url, token) => await GetOrDownloadAsync(url, token));
        }
        catch (OperationCanceledException)
        {
            // interrompu (tâche de fond arrêtée par le système) : on reprendra à la prochaine actualisation
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Préchargement des images : {ex.Message}");
        }
        finally
        {
            _prefetchGate.Release();
        }
    }

    // --------------------------------------------------------------- Taille

    public long GetSizeBytes()
    {
        if (!Directory.Exists(Folder)) return 0;
        return new DirectoryInfo(Folder).EnumerateFiles().Sum(f => f.Length);
    }

    public Task ClearAsync() => Task.Run(() =>
    {
        lock (_trimLock)
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        }
    });

    /// <summary>Supprime les images les moins récemment utilisées au-delà de la taille maximale.</summary>
    private void TrimIfNeeded()
    {
        var max = settings.ImageCacheMaxMb * 1024L * 1024L;
        lock (_trimLock)
        {
            if (!Directory.Exists(Folder)) return;
            var files = new DirectoryInfo(Folder).EnumerateFiles()
                .Where(f => !f.Name.EndsWith(".tmp", StringComparison.Ordinal)).ToList();
            var total = files.Sum(f => f.Length);
            if (total <= max) return;

            // On descend à 90 % de la limite pour ne pas nettoyer à chaque image
            var target = max * 9 / 10;
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= target) break;
                try
                {
                    total -= f.Length;
                    f.Delete();
                }
                catch (IOException) { /* fichier en cours de lecture : on passe */ }
            }
        }
    }

    // --------------------------------------------------------------- Outils

    private static string PathFor(string url) =>
        Path.Combine(Folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))));

    /// <summary>Marque le fichier comme récemment utilisé (l'heure d'accès n'est pas fiable sur Android).</summary>
    private static void Touch(string path)
    {
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{bytes / 1024.0:0} Ko",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} Mo",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} Go",
    };
}
