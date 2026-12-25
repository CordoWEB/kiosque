using SQLite;

namespace Kiosque.Models;

/// <summary>Un article. Observable pour que l'état lu / favori se mette à jour dans les listes.</summary>
[Table("Article")]
public class Article : ObservableObject
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    // Index unique composite (FeedId, Guid) : évite les doublons à chaque actualisation.
    [Indexed(Name = "UX_Article_Feed_Guid", Order = 1, Unique = true)]
    public int FeedId { get; set; }

    [Indexed(Name = "UX_Article_Feed_Guid", Order = 2, Unique = true)]
    public string Guid { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;
    public string? Link { get; set; }
    public string? Author { get; set; }

    /// <summary>Résumé en texte brut (pour la liste).</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Contenu HTML nettoyé (pour le lecteur).</summary>
    public string? ContentHtml { get; set; }

    public string? ImageUrl { get; set; }

    [Indexed]
    public DateTime PublishedUtc { get; set; }

    public DateTime FetchedUtc { get; set; }

    private bool _isRead;
    public bool IsRead
    {
        get => _isRead;
        set => SetProperty(ref _isRead, value);
    }

    private bool _isFavorite;
    public bool IsFavorite
    {
        get => _isFavorite;
        set => SetProperty(ref _isFavorite, value);
    }

    // ---- Propriétés d'affichage (non persistées) ----

    [Ignore]
    public string FeedTitle { get; set; } = string.Empty;

    [Ignore]
    public bool ShowThumbnail { get; set; }

    /// <summary>Vignette à afficher : fichier en cache s'il existe, sinon l'URL.</summary>
    [Ignore]
    public ImageSource? Thumbnail { get; set; }

    [Ignore]
    public string PublishedDisplay => Format.Relative(PublishedUtc);
}

/// <summary>
/// Trace d'un article purgé : empêche qu'il réapparaisse comme « non lu »
/// tant qu'il figure encore dans le flux.
/// </summary>
[Table("ArticleTombstone")]
public class ArticleTombstone
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    [Indexed(Name = "UX_Tombstone_Feed_Guid", Order = 1, Unique = true)]
    public int FeedId { get; set; }

    [Indexed(Name = "UX_Tombstone_Feed_Guid", Order = 2, Unique = true)]
    public string Guid { get; set; } = string.Empty;

    public DateTime DeletedUtc { get; set; }
}
