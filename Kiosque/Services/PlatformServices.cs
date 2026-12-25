namespace Kiosque.Services;

/// <summary>Notifications système (implémentation Android dans Platforms/Android).</summary>
public interface INotificationService
{
    bool CanNotify { get; }
    Task<bool> RequestPermissionAsync();
    void ShowNewArticles(IReadOnlyList<Article> articles, IReadOnlyDictionary<int, string> feedTitles);
}

/// <summary>Planification de l'actualisation en arrière-plan.</summary>
public interface IBackgroundRefreshScheduler
{
    /// <summary>Planifie (minutes &gt; 0) ou annule (0) l'actualisation périodique.</summary>
    void Apply(int intervalMinutes);
}

/// <summary>
/// Boîte aux lettres des URL partagées vers l'application (menu « Partager » d'Android).
/// </summary>
public static class ShareInbox
{
    private static string? _pending;

    public static event Action? Received;

    public static void Push(string url)
    {
        _pending = url;
        Received?.Invoke();
    }

    public static string? Take() => Interlocked.Exchange(ref _pending, null);
}
