using Android.Gms.Extensions;
using Xamarin.Google.Android.Play.Core.AppUpdate;
using Xamarin.Google.Android.Play.Core.AppUpdate.Install.Model;

namespace Kiosque.Droid;

/// <summary>
/// Mises à jour intégrées de Google Play, en mode « flexible » :
/// 1. le Play Store affiche sa propre fenêtre, l'utilisateur accepte ou refuse ;
/// 2. le téléchargement se fait en arrière-plan, l'application reste utilisable ;
/// 3. l'utilisateur choisit quand redémarrer pour installer.
/// Ne fonctionne que pour une application installée depuis le Play Store. Ailleurs (débogage avec F5),
/// la recherche automatique échoue en silence.
/// </summary>
public sealed class AndroidAppUpdateService(SettingsService settings, IDialogService dialogs) : IAppUpdateService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MaxPolling = TimeSpan.FromMinutes(30);

    private IAppUpdateManager? _manager;
    private bool _foreground;
    private bool _checking;
    private bool _watching;
    private bool _asking;
    private bool _installPostponed; // « Plus tard » : on n'insiste plus avant le prochain lancement

    private IAppUpdateManager Manager =>
        _manager ??= AppUpdateManagerFactory.Create(global::Android.App.Application.Context);

    public void Pause() => _foreground = false;

    // Tout s'exécute sur le thread principal : de simples booléens suffisent.
    public async Task CheckAsync(bool manual = false)
    {
        _foreground = true;
        if (_checking)
        {
            if (manual) dialogs.Toast("Recherche déjà en cours…");
            return;
        }

        _checking = true;
        try
        {
            // À l'ouverture, on laisse d'abord l'écran s'afficher
            if (!manual) await Task.Delay(StartupDelay);
            if (_foreground) await CheckCoreAsync(manual);
        }
        catch (Exception ex)
        {
            // Pas de réseau, Play Store absent, ou application installée autrement que par le Play Store
            System.Diagnostics.Debug.WriteLine($"Mise à jour : {ex.Message}");
            if (manual)
                await OfferStorePageAsync("Le Play Store n'a pas pu être interrogé. Ouvrir la fiche de Kiosque ?");
        }
        finally
        {
            _checking = false;
        }
    }

    private async Task CheckCoreAsync(bool manual)
    {
        var info = await GetInfoAsync();
        var status = info.InstallStatus();

        if (status == InstallStatus.Downloaded)
        {
            await OfferInstallAsync(manual);
            return;
        }

        if (IsRunning(status))
        {
            if (manual) dialogs.Toast("Mise à jour en cours de téléchargement…");
            _ = WatchDownloadAsync();
            return;
        }

        if (info.UpdateAvailability() != UpdateAvailability.UpdateAvailable)
        {
            if (manual) dialogs.Toast("Kiosque est à jour");
            return;
        }

        var version = info.AvailableVersionCode();
        if (!manual && !UpdatePolicy.ShouldOffer(version, settings.DeclinedUpdateVersion, settings.DeclinedUpdateUtc, DateTime.UtcNow))
            return;

        // Fenêtre du Play Store. En cas d'impossibilité, on propose sa fiche.
        var flow = info.IsUpdateTypeAllowed(AppUpdateType.Flexible) && Platform.CurrentActivity is { } activity
            ? Manager.StartUpdateFlow(info, activity, AppUpdateOptions.NewBuilder(AppUpdateType.Flexible).Build())
            : null;
        if (flow is null)
        {
            if (!await OfferStorePageAsync("Une nouvelle version de Kiosque est disponible. Ouvrir le Play Store ?"))
                Decline(version);
            return;
        }

        var answer = await flow.AsAsync<Java.Lang.Integer>();
        switch ((global::Android.App.Result)answer.IntValue())
        {
            case global::Android.App.Result.Ok:
                dialogs.Toast("Téléchargement de la mise à jour…");
                _installPostponed = false;
                _ = WatchDownloadAsync();
                break;
            case global::Android.App.Result.Canceled:
                Decline(version);
                break;
            default:
                dialogs.Toast("La mise à jour n'a pas pu démarrer");
                break;
        }
    }

    /// <summary>Suit le téléchargement tant que l'application est à l'écran, puis propose d'installer.</summary>
    private async Task WatchDownloadAsync()
    {
        if (_watching) return;
        _watching = true;
        try
        {
            var end = DateTime.UtcNow + MaxPolling;
            var notStarted = 0;
            while (DateTime.UtcNow < end)
            {
                await Task.Delay(PollInterval);
                if (!_foreground) return; // CheckAsync reprendra au retour

                var status = (await GetInfoAsync()).InstallStatus();
                if (status == InstallStatus.Downloaded)
                {
                    await OfferInstallAsync(manual: false);
                    return;
                }
                if (IsRunning(status)) continue;
                if (status == InstallStatus.Unknown && ++notStarted < 10) continue; // pas encore démarré
                if (status == InstallStatus.Failed) dialogs.Toast("Le téléchargement de la mise à jour a échoué");
                return;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Suivi de la mise à jour : {ex.Message}");
        }
        finally
        {
            _watching = false;
        }
    }

    private async Task OfferInstallAsync(bool manual)
    {
        if (_asking || (_installPostponed && !manual)) return;
        _asking = true;
        try
        {
            if (await dialogs.ConfirmAsync("Mise à jour prête",
                    "La nouvelle version de Kiosque est téléchargée. L'application va redémarrer pour l'installer.",
                    "Redémarrer", "Plus tard"))
                await Manager.CompleteUpdate().AsAsync();
            else
                _installPostponed = true;
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task<bool> OfferStorePageAsync(string message)
    {
        if (!await dialogs.ConfirmAsync("Mise à jour", message, "Ouvrir", "Plus tard")) return false;
        await Browser.Default.OpenAsync(
            $"https://play.google.com/store/apps/details?id={AppInfo.Current.PackageName}", BrowserLaunchMode.External);
        return true;
    }

    private void Decline(int version)
    {
        settings.DeclinedUpdateVersion = version;
        settings.DeclinedUpdateUtc = DateTime.UtcNow;
    }

    private Task<AppUpdateInfo> GetInfoAsync() => Manager.GetAppUpdateInfo().AsAsync<AppUpdateInfo>();

    private static bool IsRunning(int status) =>
        status is InstallStatus.Pending or InstallStatus.Downloading or InstallStatus.Installing;
}
