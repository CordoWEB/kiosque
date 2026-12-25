namespace Kiosque.Services;

/// <summary>
/// Suite d'articles en cours de lecture, dans l'ordre de la liste d'où l'on vient.
/// Figée à l'ouverture du lecteur : elle ne bouge pas quand les articles passent à « lu ».
/// </summary>
public sealed class ReadingList
{
    private List<int> _ids = [];

    public void Set(IEnumerable<int> articleIds) => _ids = articleIds.Distinct().ToList();

    /// <summary>Article voisin : <paramref name="step"/> vaut +1 (suivant) ou -1 (précédent). Null s'il n'y en a pas.</summary>
    public int? Neighbor(int articleId, int step)
    {
        var index = _ids.IndexOf(articleId);
        if (index < 0) return null;
        index += step;
        return index >= 0 && index < _ids.Count ? _ids[index] : null;
    }
}
