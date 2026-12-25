using SQLite;

namespace Kiosque.Models;

/// <summary>Un abonnement (flux RSS, RDF ou Atom).</summary>
[Table("Feed")]
public class Feed
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    /// <summary>Adresse du flux (unique).</summary>
    [Indexed(Unique = true), NotNull]
    public string Url { get; set; } = string.Empty;

    /// <summary>Titre affiché (modifiable par l'utilisateur).</summary>
    public string Title { get; set; } = string.Empty;

    public string? SiteUrl { get; set; }
    public string? Description { get; set; }
    public string? IconUrl { get; set; }

    /// <summary>En-têtes de cache HTTP pour les requêtes conditionnelles.</summary>
    public string? ETag { get; set; }
    public string? LastModified { get; set; }

    /// <summary>Dernière erreur rencontrée lors de l'actualisation (null si OK).</summary>
    public string? LastError { get; set; }

    public DateTime? LastFetchedUtc { get; set; }
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Résultat de la requête de comptage des non-lus.</summary>
public class FeedUnreadCount
{
    public int FeedId { get; set; }
    public int Count { get; set; }
}
