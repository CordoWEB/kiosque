using System.Text;
using SQLite;

namespace Kiosque.Data;

/// <summary>Accès SQLite (sqlite-net). Thread-safe : la connexion asynchrone sérialise les accès.</summary>
public sealed class AppDatabase
{
    private const string ListColumns =
        "Id, FeedId, Guid, Title, Link, Author, Summary, ImageUrl, PublishedUtc, FetchedUtc, IsRead, IsFavorite";

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private SQLiteAsyncConnection? _db;

    public static string DatabasePath => Path.Combine(FileSystem.AppDataDirectory, "kiosque.db3");

    private async Task<SQLiteAsyncConnection> Db()
    {
        if (_db is not null) return _db;

        await _initLock.WaitAsync();
        try
        {
            if (_db is null)
            {
                var db = new SQLiteAsyncConnection(DatabasePath,
                    SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.SharedCache);
                await db.EnableWriteAheadLoggingAsync();
                await db.CreateTablesAsync<Feed, Article, ArticleTombstone>();
                _db = db;
            }
            return _db;
        }
        finally
        {
            _initLock.Release();
        }
    }

    // ------------------------------------------------------------------ Flux

    public async Task<List<Feed>> GetFeedsAsync()
    {
        var feeds = await (await Db()).Table<Feed>().ToListAsync();
        return feeds.OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<Feed?> GetFeedAsync(int id) =>
        await (await Db()).FindAsync<Feed>(id);

    public async Task<Feed?> GetFeedByUrlAsync(string url) =>
        await (await Db()).Table<Feed>().Where(f => f.Url == url).FirstOrDefaultAsync();

    public async Task SaveFeedAsync(Feed feed)
    {
        var db = await Db();
        if (feed.Id == 0) await db.InsertAsync(feed);
        else await db.UpdateAsync(feed);
    }

    /// <summary>
    /// Enregistre le résultat d'une actualisation, sans toucher à ce que l'utilisateur règle
    /// (titre, dossier, notifications) : il a pu le modifier pendant le téléchargement.
    /// </summary>
    public async Task SaveFetchStateAsync(Feed feed) =>
        await (await Db()).ExecuteAsync(
            "UPDATE Feed SET Title = CASE WHEN Title = '' THEN ? ELSE Title END, SiteUrl = ?, Description = ?, " +
            "IconUrl = ?, ETag = ?, LastModified = ?, LastError = ?, LastFetchedUtc = ? WHERE Id = ?",
            feed.Title, feed.SiteUrl, feed.Description, feed.IconUrl, feed.ETag, feed.LastModified,
            feed.LastError, feed.LastFetchedUtc, feed.Id);

    public async Task RenameFeedAsync(int feedId, string title) =>
        await (await Db()).ExecuteAsync("UPDATE Feed SET Title = ? WHERE Id = ?", title, feedId);

    public async Task SetFeedMutedAsync(int feedId, bool muted) =>
        await (await Db()).ExecuteAsync("UPDATE Feed SET NotificationsMuted = ? WHERE Id = ?", muted, feedId);

    // -------------------------------------------------------------- Dossiers

    /// <summary>Range un flux dans un dossier (null : aucun).</summary>
    public async Task SetFeedFolderAsync(int feedId, string? folder) =>
        await (await Db()).ExecuteAsync("UPDATE Feed SET Folder = ? WHERE Id = ?", folder, feedId);

    /// <summary>Range un flux d'après son adresse, seulement s'il n'est dans aucun dossier.</summary>
    public async Task SetFolderIfNoneAsync(string url, string folder) =>
        await (await Db()).ExecuteAsync("UPDATE Feed SET Folder = ? WHERE Url = ? AND Folder IS NULL", folder, url);

    /// <summary>Renomme un dossier, ou le supprime en gardant ses flux (<paramref name="newName"/> null).</summary>
    public async Task RenameFolderAsync(string folder, string? newName) =>
        await (await Db()).ExecuteAsync("UPDATE Feed SET Folder = ? WHERE Folder = ?", newName, folder);

    public async Task SetFolderMutedAsync(string folder, bool muted) =>
        await (await Db()).ExecuteAsync("UPDATE Feed SET NotificationsMuted = ? WHERE Folder = ?", muted, folder);

    public async Task DeleteFeedAsync(int feedId)
    {
        await (await Db()).RunInTransactionAsync(c =>
        {
            c.Execute("DELETE FROM Article WHERE FeedId = ?", feedId);
            c.Execute("DELETE FROM ArticleTombstone WHERE FeedId = ?", feedId);
            c.Delete<Feed>(feedId);
        });
    }

    public async Task<Dictionary<int, int>> GetUnreadCountsAsync()
    {
        var rows = await (await Db()).QueryAsync<FeedUnreadCount>(
            "SELECT FeedId, COUNT(*) AS Count FROM Article WHERE IsRead = 0 GROUP BY FeedId");
        return rows.ToDictionary(r => r.FeedId, r => r.Count);
    }

    // -------------------------------------------------------------- Articles

    /// <summary>Page d'articles pour les listes (sans le contenu HTML, plus léger).</summary>
    public async Task<List<Article>> GetArticlesAsync(ArticleQuery q, int skip, int take)
    {
        var (where, args) = Filter(q);
        args.Add(take);
        args.Add(skip);
        return await (await Db()).QueryAsync<Article>(
            $"SELECT {ListColumns} FROM Article WHERE {where} {Order} LIMIT ? OFFSET ?", args.ToArray());
    }

    /// <summary>Identifiants des articles à partir d'une date (incluse), pour poursuivre la lecture au-delà de la liste affichée.</summary>
    public async Task<List<int>> GetFollowingArticleIdsAsync(ArticleQuery q, DateTime fromUtc, int take)
    {
        var (where, args) = Filter(q);
        args.Add(fromUtc);
        args.Add(take);
        return await (await Db()).QueryScalarsAsync<int>(
            $"SELECT Id FROM Article WHERE {where} AND PublishedUtc <= ? {Order} LIMIT ?", args.ToArray());
    }

    // L'Id départage les articles publiés à la même seconde : l'ordre est toujours le même.
    private const string Order = "ORDER BY PublishedUtc DESC, Id DESC";

    private static (string Where, List<object> Args) Filter(ArticleQuery q)
    {
        var sql = new StringBuilder("1 = 1");
        var args = new List<object>();

        if (q.FeedId is int feedId)
        {
            sql.Append(" AND FeedId = ?");
            args.Add(feedId);
        }
        if (q.Folder is { } folder)
        {
            sql.Append(" AND FeedId IN (SELECT Id FROM Feed WHERE Folder = ?)");
            args.Add(folder);
        }
        if (q.FavoritesOnly) sql.Append(" AND IsFavorite = 1");
        if (q.UnreadOnly) sql.Append(" AND IsRead = 0");
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            sql.Append(" AND (Title LIKE ? OR Summary LIKE ?)");
            var like = $"%{q.Search.Trim()}%";
            args.Add(like);
            args.Add(like);
        }

        return (sql.ToString(), args);
    }

    public async Task<Article?> GetArticleAsync(int id) =>
        await (await Db()).FindAsync<Article>(id);

    public async Task SetReadAsync(int articleId, bool isRead) =>
        await (await Db()).ExecuteAsync("UPDATE Article SET IsRead = ? WHERE Id = ?", isRead, articleId);

    public async Task SetFavoriteAsync(int articleId, bool isFavorite) =>
        await (await Db()).ExecuteAsync("UPDATE Article SET IsFavorite = ? WHERE Id = ?", isFavorite, articleId);

    public async Task MarkAllReadAsync(int? feedId, bool favoritesOnly, string? folder = null)
    {
        var db = await Db();
        if (feedId is int id)
            await db.ExecuteAsync("UPDATE Article SET IsRead = 1 WHERE IsRead = 0 AND FeedId = ?", id);
        else if (folder is not null)
            await db.ExecuteAsync(
                "UPDATE Article SET IsRead = 1 WHERE IsRead = 0 AND FeedId IN (SELECT Id FROM Feed WHERE Folder = ?)", folder);
        else if (favoritesOnly)
            await db.ExecuteAsync("UPDATE Article SET IsRead = 1 WHERE IsRead = 0 AND IsFavorite = 1");
        else
            await db.ExecuteAsync("UPDATE Article SET IsRead = 1 WHERE IsRead = 0");
    }

    /// <summary>Insère les articles inconnus et renvoie uniquement ceux qui sont réellement nouveaux.</summary>
    public async Task<List<Article>> InsertNewArticlesAsync(int feedId, IReadOnlyList<Article> articles)
    {
        var inserted = new List<Article>();
        if (articles.Count == 0) return inserted;

        await (await Db()).RunInTransactionAsync(c =>
        {
            var purged = c.Query<ArticleTombstone>(
                    "SELECT Guid FROM ArticleTombstone WHERE FeedId = ?", feedId)
                .Select(t => t.Guid)
                .ToHashSet();

            foreach (var article in articles)
            {
                if (purged.Contains(article.Guid)) continue;
                // OR IGNORE : l'index unique (FeedId, Guid) écarte les articles déjà connus,
                // ce qui préserve leur état lu / favori.
                if (c.Insert(article, "OR IGNORE") > 0)
                    inserted.Add(article);
            }
        });

        return inserted;
    }

    /// <summary>Articles à préparer pour la lecture hors ligne : non lus et favoris, les plus récents d'abord.</summary>
    public async Task<List<Article>> GetArticlesForImageCacheAsync(int take) =>
        await (await Db()).QueryAsync<Article>(
            "SELECT Id, FeedId, Link, ImageUrl, ContentHtml FROM Article " +
            "WHERE IsRead = 0 OR IsFavorite = 1 ORDER BY PublishedUtc DESC LIMIT ?", take);

    /// <summary>Supprime les articles lus, non favoris, plus anciens que la date donnée.</summary>
    public async Task<int> PurgeReadArticlesAsync(DateTime olderThanUtc)
    {
        var deleted = 0;
        var now = DateTime.UtcNow;

        await (await Db()).RunInTransactionAsync(c =>
        {
            c.Execute(
                "INSERT OR IGNORE INTO ArticleTombstone (FeedId, Guid, DeletedUtc) " +
                "SELECT FeedId, Guid, ? FROM Article WHERE IsRead = 1 AND IsFavorite = 0 AND PublishedUtc < ?",
                now, olderThanUtc);

            deleted = c.Execute(
                "DELETE FROM Article WHERE IsRead = 1 AND IsFavorite = 0 AND PublishedUtc < ?",
                olderThanUtc);

            // Les traces de plus d'un an ne servent plus à rien.
            c.Execute("DELETE FROM ArticleTombstone WHERE DeletedUtc < ?", now.AddDays(-365));
        });

        return deleted;
    }
}
