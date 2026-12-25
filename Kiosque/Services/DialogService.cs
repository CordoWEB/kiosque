namespace Kiosque.Services;

public interface IDialogService
{
    Task AlertAsync(string title, string message, string cancel = "OK");
    Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Annuler");
    Task<string?> PromptAsync(string title, string message, string? initialValue = null);

    /// <summary>Choix dans une liste. Renvoie le texte choisi, ou null si l'utilisateur annule.</summary>
    Task<string?> ChooseAsync(string title, IEnumerable<string> options, string? destructive = null);

    void Toast(string message);
}

/// <summary>Boîtes de dialogue et toasts, utilisables depuis les ViewModels.</summary>
public sealed class DialogService : IDialogService
{
    private static Page? CurrentPage =>
        Shell.Current?.CurrentPage ?? Application.Current?.Windows.FirstOrDefault()?.Page;

    public Task AlertAsync(string title, string message, string cancel = "OK") =>
        CurrentPage?.DisplayAlertAsync(title, message, cancel) ?? Task.CompletedTask;

    public Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Annuler") =>
        CurrentPage?.DisplayAlertAsync(title, message, accept, cancel) ?? Task.FromResult(false);

    public async Task<string?> PromptAsync(string title, string message, string? initialValue = null)
    {
        if (CurrentPage is not { } page) return null;
        return await page.DisplayPromptAsync(title, message, "OK", "Annuler", initialValue: initialValue);
    }

    public async Task<string?> ChooseAsync(string title, IEnumerable<string> options, string? destructive = null)
    {
        const string cancel = "Annuler";
        if (CurrentPage is not { } page) return null;
        var choice = await page.DisplayActionSheetAsync(title, cancel, destructive, options.ToArray());
        return string.IsNullOrEmpty(choice) || choice == cancel ? null : choice;
    }

    public void Toast(string message)
    {
#if ANDROID
        MainThread.BeginInvokeOnMainThread(() =>
            global::Android.Widget.Toast.MakeText(
                global::Android.App.Application.Context, message,
                global::Android.Widget.ToastLength.Short)?.Show());
#endif
    }
}
