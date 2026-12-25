namespace Kiosque.Models;

public enum ArticleScope
{
    All,
    Favorites,
    Feed,
    Folder
}

/// <summary>Critères de recherche des articles.</summary>
public sealed record ArticleQuery(
    int? FeedId = null,
    bool FavoritesOnly = false,
    bool UnreadOnly = false,
    string? Search = null,
    string? Folder = null);

/// <summary>Résultat d'une actualisation.</summary>
public sealed record RefreshResult(IReadOnlyList<Article> NewArticles, int FailedFeeds, int TotalFeeds);

/// <summary>Flux proposé à l'ajout.</summary>
public sealed record FeedSuggestion(string Name, string Topic, string Url)
{
    public static IReadOnlyList<FeedSuggestion> Defaults { get; } =
    [
        new("Smartphone France", "Smartphone", "https://www.smartphonefrance.info/fmf.asp"),
        new("Smartphone France Android", "Smartphone", "https://android.smartphonefrance.info/fmf.asp"),
        new("Korben", "Tech & numérique", "https://korben.info/feedfull"),
        new("Numerama", "Tech & numérique", "https://www.numerama.com/feed/"),
        new("BFM", "Actualité", "https://www.bfmtv.com/rss/news-24-7/"),
        new("CNews", "Actualité", "https://www.cnews.fr/rss.xml"),
        new("France Info", "Actualité", "https://www.francetvinfo.fr/titres.rss"),
        new("Le Monde", "Actualité", "https://www.lemonde.fr/rss/une.xml"),
    ];
}

// ---- Messages échangés entre ViewModels (WeakReferenceMessenger) ----

/// <summary>L'état lu / favori d'un article a changé.</summary>
public sealed record ArticleStateChanged(int Id, bool IsRead, bool IsFavorite);

/// <summary>Les données ont changé globalement (actualisation, ajout, suppression…).</summary>
public sealed record DataChanged(object? Sender);
