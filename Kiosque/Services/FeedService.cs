using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kiosque.Services;

/// <summary>Erreur destinée à être affichée telle quelle à l'utilisateur.</summary>
public sealed class FeedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Abonnement, découverte automatique et actualisation des flux.</summary>
public sealed partial class FeedService(HttpClient http, FeedParser parser, AppDatabase db, SettingsService settings,
    ImageCacheService images)
{
    private const int MaxParallelFeeds = 4;

    // Une seule actualisation à la fois (interface et tâche de fond partagent le même processus).
    private static readonly SemaphoreSlim RefreshGate = new(1, 1);

    private static readonly string[] CommonFeedPaths =
        ["feed", "rss", "feed.xml", "rss.xml", "atom.xml", "index.xml"];

    // ------------------------------------------------------------- Ajout

    public static Uri? NormalizeUrl(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = input.Trim();

        if (s.StartsWith("feed://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s[7..];
        else if (s.StartsWith("feed:", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        if (!s.Contains("://")) s = "https://" + s;

        return Uri.TryCreate(s, UriKind.Absolute, out var uri) &&
               uri.Scheme is "http" or "https" &&
               uri.Host.Contains('.')
            ? uri
            : null;
    }

    /// <summary>
    /// Ajoute un flux à partir de l'adresse d'un flux OU d'un site (découverte automatique).
    /// </summary>
    public async Task<Feed> AddFeedAsync(string input, CancellationToken ct = default, string? folder = null)
    {
        var uri = NormalizeUrl(input) ?? throw new FeedException("Cette adresse ne semble pas valide.");

        if (await db.GetFeedByUrlAsync(uri.ToString()) is not null)
            throw new FeedException("Vous êtes déjà abonné à ce flux.");

        var (feedUri, parsed) = await DiscoverAsync(uri, ct);
        var url = feedUri.ToString();

        if (await db.GetFeedByUrlAsync(url) is not null)
            throw new FeedException("Vous êtes déjà abonné à ce flux.");

        var feed = new Feed
        {
            Url = url,
            Title = parsed.Title,
            Folder = folder,
            SiteUrl = parsed.SiteUrl,
            Description = parsed.Description,
            IconUrl = parsed.ImageUrl,
            LastFetchedUtc = DateTime.UtcNow,
        };
        await db.SaveFeedAsync(feed);
        await StoreAsync(feed, parsed, feedUri);
        return feed;
    }

    private async Task<(Uri FeedUri, ParsedFeed Parsed)> DiscoverAsync(Uri uri, CancellationToken ct)
    {
        var page = await FetchAsync(uri, ct);
        if (TryParse(page.Data, page.FinalUri, out var direct))
            return (page.FinalUri, direct);

        // Page HTML : cherche <link rel="alternate" type="application/rss+xml" …>
        var html = FeedParser.DecodeText(page.Data, page.Charset);
        var candidates = DiscoverLinks(html, page.FinalUri).ToList();

        // À défaut, essaie les chemins habituels
        if (candidates.Count == 0)
        {
            var root = new Uri(page.FinalUri.GetLeftPart(UriPartial.Authority) + "/");
            candidates.AddRange(CommonFeedPaths.Select(p => new Uri(root, p)));
        }

        foreach (var candidate in candidates.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = await FetchAsync(candidate, ct);
                if (TryParse(result.Data, result.FinalUri, out var parsed))
                    return (result.FinalUri, parsed);
            }
            catch (HttpRequestException) { /* candidat suivant */ }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { /* délai dépassé : suivant */ }
        }

        throw new FeedException("Aucun flux RSS ou Atom n'a été trouvé à cette adresse.");
    }

    private static IEnumerable<Uri> DiscoverLinks(string html, Uri pageUri)
    {
        foreach (Match tag in LinkTag().Matches(html))
        {
            var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match a in HtmlAttribute().Matches(tag.Value))
            {
                var value = a.Groups[2].Success ? a.Groups[2].Value
                          : a.Groups[3].Success ? a.Groups[3].Value
                          : a.Groups[4].Value;
                attrs.TryAdd(a.Groups[1].Value, WebUtility.HtmlDecode(value));
            }

            if (!attrs.TryGetValue("rel", out var rel) || !rel.Contains("alternate", StringComparison.OrdinalIgnoreCase)) continue;
            if (!attrs.TryGetValue("type", out var type)) continue;
            if (!type.Contains("rss", StringComparison.OrdinalIgnoreCase) &&
                !type.Contains("atom", StringComparison.OrdinalIgnoreCase) &&
                !type.Contains("rdf", StringComparison.OrdinalIgnoreCase)) continue;
            if (!attrs.TryGetValue("href", out var href)) continue;

            if (FeedParser.Resolve(href, pageUri) is { } url)
                yield return new Uri(url);
        }
    }

    // ------------------------------------------------------ Actualisation

    /// <summary>
    /// Actualise tous les flux (ou un seul, ou un dossier) et renvoie les nouveaux articles.
    /// Les images hors ligne sont ensuite téléchargées : en tâche de fond pour l'interface,
    /// ou attendues (<paramref name="waitForImages"/>) pour la tâche planifiée.
    /// </summary>
    public async Task<RefreshResult> RefreshAllAsync(int? onlyFeedId = null, CancellationToken ct = default,
        bool waitForImages = false, string? onlyFolder = null)
    {
        await RefreshGate.WaitAsync(ct);
        try
        {
            List<Feed> feeds;
            if (onlyFeedId is int id)
            {
                feeds = [];
                if (await db.GetFeedAsync(id) is { } single) feeds.Add(single);
            }
            else
            {
                feeds = await db.GetFeedsAsync();
                if (onlyFolder is not null) feeds = feeds.Where(f => f.Folder == onlyFolder).ToList();
            }

            var newArticles = new ConcurrentBag<Article>();
            var failed = 0;
            using var throttle = new SemaphoreSlim(MaxParallelFeeds);

            var tasks = feeds.Select(feed => Task.Run(async () =>
            {
                await throttle.WaitAsync(ct);
                try
                {
                    foreach (var a in await RefreshFeedAsync(feed, ct))
                        newArticles.Add(a);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failed);
                    feed.LastError = Describe(ex);
                    feed.LastFetchedUtc = DateTime.UtcNow;
                    await db.SaveFetchStateAsync(feed);
                }
                finally
                {
                    throttle.Release();
                }
            }, ct));

            await Task.WhenAll(tasks);
            await CleanupAsync();

            var prefetch = Task.Run(() => images.PrefetchRecentAsync(ct));
            if (waitForImages) await prefetch;

            return new RefreshResult(
                newArticles.OrderByDescending(a => a.PublishedUtc).ToList(),
                failed,
                feeds.Count);
        }
        finally
        {
            RefreshGate.Release();
        }
    }

    private async Task<List<Article>> RefreshFeedAsync(Feed feed, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, feed.Url);
        // Requête conditionnelle : le serveur répond 304 si rien n'a changé (économise données et batterie).
        if (!string.IsNullOrEmpty(feed.ETag))
            request.Headers.TryAddWithoutValidation("If-None-Match", feed.ETag);
        if (!string.IsNullOrEmpty(feed.LastModified))
            request.Headers.TryAddWithoutValidation("If-Modified-Since", feed.LastModified);

        using var response = await http.SendAsync(request, ct);
        feed.LastFetchedUtc = DateTime.UtcNow;

        if (response.StatusCode == HttpStatusCode.NotModified)
        {
            feed.LastError = null;
            await db.SaveFetchStateAsync(feed);
            return [];
        }

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);

        var data = await response.Content.ReadAsByteArrayAsync(ct);
        var finalUri = response.RequestMessage?.RequestUri ?? new Uri(feed.Url);
        var parsed = parser.Parse(data, finalUri);

        // Les articles d'abord : si leur enregistrement échoue, on ne mémorise pas l'ETag,
        // sinon le serveur répondrait 304 et ils ne seraient jamais récupérés.
        var added = await StoreAsync(feed, parsed, finalUri);

        // Flux abîmé lu en partie : pas d'ETag non plus, pour redemander le flux complet la prochaine fois.
        feed.ETag = parsed.IsPartial ? null : response.Headers.ETag?.ToString();
        feed.LastModified = parsed.IsPartial ? null : response.Content.Headers.LastModified?.ToString("R");
        if (string.IsNullOrWhiteSpace(feed.Title)) feed.Title = parsed.Title;
        feed.SiteUrl ??= parsed.SiteUrl;
        feed.IconUrl ??= parsed.ImageUrl;
        feed.Description ??= parsed.Description;
        feed.LastError = null;
        await db.SaveFetchStateAsync(feed);

        return added;
    }

    private Task<List<Article>> StoreAsync(Feed feed, ParsedFeed parsed, Uri feedUri)
    {
        var now = DateTime.UtcNow;
        var articles = new List<Article>();
        var seen = new HashSet<string>();
        var index = 0;

        foreach (var item in parsed.Items)
        {
            var guid = item.Id ?? item.Link ?? Hash($"{item.Title}|{item.PublishedUtc:O}|{item.SummaryHtml?.Length}");
            if (!seen.Add(guid)) continue;

            // Sans date : on conserve l'ordre du flux.
            var published = item.PublishedUtc ?? now.AddSeconds(-index);
            if (published > now.AddHours(1)) published = now;

            var title = HtmlUtil.ToPlainText(item.Title);
            var itemUri = item.Link is not null && Uri.TryCreate(item.Link, UriKind.Absolute, out var u) ? u : feedUri;

            articles.Add(new Article
            {
                FeedId = feed.Id,
                Guid = guid,
                Title = title.Length > 0 ? title : "(Sans titre)",
                Link = item.Link,
                Author = item.Author,
                Summary = HtmlUtil.ToPlainText(item.SummaryHtml, 280),
                ContentHtml = item.ContentHtml is null ? null : HtmlUtil.Sanitize(item.ContentHtml),
                ImageUrl = item.ImageUrl ?? HtmlUtil.FirstImage(item.ContentHtml, itemUri),
                PublishedUtc = published,
                FetchedUtc = now,
            });
            index++;
        }

        return db.InsertNewArticlesAsync(feed.Id, articles);
    }

    /// <summary>Applique la durée de conservation des articles lus.</summary>
    public async Task<int> CleanupAsync()
    {
        var days = settings.RetentionDays;
        return days <= 0 ? 0 : await db.PurgeReadArticlesAsync(DateTime.UtcNow.AddDays(-days));
    }

    // ------------------------------------------------------------ Outils

    private sealed record FetchResult(byte[] Data, Uri FinalUri, string? Charset);

    private async Task<FetchResult> FetchAsync(Uri uri, CancellationToken ct)
    {
        using var response = await http.GetAsync(uri, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);

        var data = await response.Content.ReadAsByteArrayAsync(ct);
        return new FetchResult(data, response.RequestMessage?.RequestUri ?? uri, response.Content.Headers.ContentType?.CharSet);
    }

    private bool TryParse(byte[] data, Uri uri, out ParsedFeed parsed)
    {
        try
        {
            parsed = parser.Parse(data, uri);
            return true;
        }
        catch (FeedFormatException)
        {
            parsed = null!;
            return false;
        }
    }

    public static string Describe(Exception ex) => ex switch
    {
        FeedException fe => fe.Message,
        FeedFormatException ffe => ffe.Message,
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "Flux introuvable (404)",
        HttpRequestException { StatusCode: HttpStatusCode.Gone } => "Flux supprimé (410)",
        HttpRequestException { StatusCode: { } code } => $"Erreur du serveur ({(int)code})",
        HttpRequestException => "Connexion impossible",
        TaskCanceledException or TimeoutException => "Délai dépassé",
        _ => ex.Message,
    };

    private static string Hash(string s) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();

    [GeneratedRegex(@"([a-zA-Z\-:]+)\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))")]
    private static partial Regex HtmlAttribute();
}
