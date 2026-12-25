namespace Kiosque.ViewModels;

/// <summary>Ajout d'un abonnement (saisie, collage, suggestions ou partage depuis le navigateur).</summary>
public partial class AddFeedViewModel(FeedService feeds) : ObservableObject, IQueryAttributable
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string? url;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;

    private string? _suggestedFolder; // dossier de la suggestion touchée

    public bool IsNotBusy => !IsBusy;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public IReadOnlyList<FeedSuggestion> Suggestions => FeedSuggestion.Defaults;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("url", out var value) && value?.ToString() is { Length: > 0 } shared)
        {
            Url = shared;
            AddCommand.Execute(null);
        }
    }

    private bool CanAdd() => !IsBusy && !string.IsNullOrWhiteSpace(Url);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private async Task AddAsync()
    {
        Error = null;
        IsBusy = true;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var feed = await feeds.AddFeedAsync(Url!, cts.Token, _suggestedFolder);
            WeakReferenceMessenger.Default.Send(new DataChanged(this));
            // Remplace la page d'ajout par la liste des articles du nouveau flux
            await Shell.Current.GoToAsync($"../articles?feedId={feed.Id}");
        }
        catch (FeedException ex)
        {
            Error = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            Error = ex.StatusCode is { } code
                ? $"Le serveur a répondu par une erreur ({(int)code})."
                : "Impossible de joindre le site. Vérifiez l'adresse et votre connexion.";
        }
        catch (OperationCanceledException)
        {
            Error = "Le site met trop de temps à répondre.";
        }
        catch (Exception ex)
        {
            Error = $"Erreur inattendue : {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PasteAsync()
    {
        if (Clipboard.Default.HasText)
            Url = (await Clipboard.Default.GetTextAsync())?.Trim();
    }

    [RelayCommand]
    private async Task UseSuggestionAsync(FeedSuggestion? suggestion)
    {
        if (suggestion is null || IsBusy) return;
        Url = suggestion.Url;
        _suggestedFolder = suggestion.Topic;
        try { await AddCommand.ExecuteAsync(null); }
        finally { _suggestedFolder = null; }
    }
}
