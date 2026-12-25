using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Kiosque.Droid;

/// <summary>Notifications Android (canal dédié, permission POST_NOTIFICATIONS d'Android 13).</summary>
public sealed class AndroidNotificationService : INotificationService
{
    private const string ChannelId = "new_articles";
    private const int NotificationId = 1001;

    private static Context Ctx => global::Android.App.Application.Context;

    private static NotificationManager? Manager =>
        Ctx.GetSystemService(Context.NotificationService) as NotificationManager;

    public bool CanNotify =>
        Ctx.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications) == Permission.Granted &&
        (Manager?.AreNotificationsEnabled() ?? false);

    public async Task<bool> RequestPermissionAsync()
    {
        var status = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.PostNotifications>();
        return status == PermissionStatus.Granted;
    }

    private static void EnsureChannel(NotificationManager manager)
    {
        if (manager.GetNotificationChannel(ChannelId) is not null) return;

        var channel = new NotificationChannel(ChannelId, "Nouveaux articles", NotificationImportance.Default)
        {
            Description = "Signale les nouveaux articles trouvés lors de l'actualisation en arrière-plan.",
        };
        manager.CreateNotificationChannel(channel);
    }

    public void ShowNewArticles(IReadOnlyList<Article> articles, IReadOnlyDictionary<int, string> feedTitles)
    {
        if (articles.Count == 0 || !CanNotify || Manager is not { } manager) return;
        EnsureChannel(manager);

        string FeedName(Article a) => feedTitles.TryGetValue(a.FeedId, out var t) ? t : "Kiosque";

        var launch = Ctx.PackageManager?.GetLaunchIntentForPackage(Ctx.PackageName!);
        launch?.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        var pending = launch is null
            ? null
            : PendingIntent.GetActivity(Ctx, 0, launch, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var builder = new Notification.Builder(Ctx, ChannelId);
        builder.SetSmallIcon(Resource.Drawable.ic_stat_rss);
        builder.SetAutoCancel(true);
        builder.SetNumber(articles.Count);
        if (pending is not null) builder.SetContentIntent(pending);

        if (articles.Count == 1)
        {
            var a = articles[0];
            builder.SetContentTitle(FeedName(a));
            builder.SetContentText(a.Title);
            builder.SetStyle(new Notification.BigTextStyle().BigText(a.Title));
        }
        else
        {
            builder.SetContentTitle($"{articles.Count} nouveaux articles");
            builder.SetContentText(string.Join(" · ", articles.Select(FeedName).Distinct().Take(3)));

            var inbox = new Notification.InboxStyle();
            foreach (var a in articles.Take(6))
                inbox.AddLine($"{FeedName(a)} — {a.Title}");
            if (articles.Count > 6)
                inbox.SetSummaryText($"et {articles.Count - 6} autres");
            builder.SetStyle(inbox);
        }

        manager.Notify(NotificationId, builder.Build());
    }
}
