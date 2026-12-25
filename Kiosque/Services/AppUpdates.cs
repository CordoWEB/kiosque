namespace Kiosque.Services;

/// <summary>Mises à jour de l'application via le Play Store (implémentation dans Platforms/Android).</summary>
public interface IAppUpdateService
{
    /// <summary>
    /// Cherche une mise à jour et la propose à l'utilisateur.
    /// <paramref name="manual"/> : demandé depuis les réglages, on affiche toujours un résultat.
    /// Sinon (ouverture de l'application), on ne dérange que s'il y a quelque chose à proposer.
    /// </summary>
    Task CheckAsync(bool manual = false);

    /// <summary>L'application passe en arrière-plan : plus de boîte de dialogue ni de suivi.</summary>
    void Pause();
}

/// <summary>Décide si une mise à jour peut être proposée sans être insistant.</summary>
public static class UpdatePolicy
{
    /// <summary>Délai avant de reproposer une version que l'utilisateur a refusée.</summary>
    public static readonly TimeSpan ReminderDelay = TimeSpan.FromDays(7);

    public static bool ShouldOffer(int availableVersion, int declinedVersion, DateTime declinedUtc, DateTime nowUtc)
    {
        if (availableVersion != declinedVersion) return true;
        var elapsed = nowUtc - declinedUtc;
        return elapsed >= ReminderDelay || elapsed < TimeSpan.Zero; // négatif : l'horloge a été changée
    }
}
