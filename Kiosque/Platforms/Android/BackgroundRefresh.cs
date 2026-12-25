using Android.App;
using Android.App.Job;
using Android.Content;
using Microsoft.Extensions.DependencyInjection;

namespace Kiosque.Droid;

/// <summary>
/// Planification via JobScheduler (intégré à Android, aucune dépendance) :
/// tâche périodique persistante, exécutée seulement avec un réseau disponible.
/// </summary>
public sealed class AndroidRefreshScheduler : IBackgroundRefreshScheduler
{
    private const int JobId = 4242;

    public void Apply(int intervalMinutes)
    {
        var ctx = global::Android.App.Application.Context;
        if (ctx.GetSystemService(Context.JobSchedulerService) is not JobScheduler scheduler) return;

        if (intervalMinutes <= 0)
        {
            scheduler.Cancel(JobId);
            return;
        }

        // Android impose un minimum de 15 minutes.
        var intervalMs = (long)TimeSpan.FromMinutes(Math.Max(15, intervalMinutes)).TotalMilliseconds;

        var pending = scheduler.GetPendingJob(JobId);
        if (pending is not null && pending.IntervalMillis == intervalMs) return;

        var component = new ComponentName(ctx, Java.Lang.Class.FromType(typeof(RefreshJobService)));
        var builder = new JobInfo.Builder(JobId, component);
        builder.SetRequiredNetworkType(NetworkType.Any);
        builder.SetPersisted(true); // survit au redémarrage (RECEIVE_BOOT_COMPLETED)
        builder.SetPeriodic(intervalMs, Math.Max(JobInfo.MinFlexMillis, intervalMs / 4));

        if (builder.Build() is { } job)
            scheduler.Schedule(job);
    }
}

/// <summary>Service exécuté par JobScheduler : actualise les flux, nettoie, notifie.</summary>
[Service(
    Name = "net.cordoweb.kiosque.RefreshJobService",
    Permission = "android.permission.BIND_JOB_SERVICE",
    Exported = false)]
public sealed class RefreshJobService : JobService
{
    private CancellationTokenSource? _cts;

    public override bool OnStartJob(JobParameters? parameters)
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _ = Task.Run(async () =>
        {
            var reschedule = false;
            try
            {
                var services = IPlatformApplication.Current?.Services;
                if (services is null) return;

                var feeds = services.GetRequiredService<FeedService>();
                var settings = services.GetRequiredService<SettingsService>();
                var notifier = services.GetRequiredService<INotificationService>();
                var db = services.GetRequiredService<AppDatabase>();

                var result = await feeds.RefreshAllAsync(ct: token, waitForImages: true);

                if (result.NewArticles.Count > 0)
                {
                    WeakReferenceMessenger.Default.Send(new DataChanged(null));

                    if (settings.NotificationsEnabled)
                    {
                        // Seulement les flux dont les notifications ne sont pas coupées
                        var titles = (await db.GetFeedsAsync())
                            .Where(f => !f.NotificationsMuted)
                            .ToDictionary(f => f.Id, f => f.Title);
                        notifier.ShowNewArticles(
                            result.NewArticles.Where(a => titles.ContainsKey(a.FeedId)).ToList(), titles);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                reschedule = true; // interrompu par le système : on retentera
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Warn("Kiosque", $"Actualisation en arrière-plan : {ex}");
            }
            finally
            {
                JobFinished(parameters, reschedule);
            }
        }, token);

        return true; // travail asynchrone en cours
    }

    public override bool OnStopJob(JobParameters? parameters)
    {
        _cts?.Cancel();
        return true; // replanifier
    }
}
