namespace Kiosque.Views;

/// <summary>Liste d'articles. Sert pour un flux précis ou un dossier (route « articles?feedId= » ou « articles?folder= ») et sert de base aux onglets.</summary>
public partial class ArticlesPage : ContentPage
{
    protected ArticlesViewModel Vm { get; }

    public ArticlesPage(ArticlesViewModel vm)
    {
        InitializeComponent();
        BindingContext = Vm = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (Vm.IsSingleFeed && ToolbarItems.All(t => t.Command != Vm.DeleteFeedCommand))
            ToolbarItems.Add(new ToolbarItem
            {
                Text = "Supprimer ce flux",
                Order = ToolbarItemOrder.Secondary, // menu ⋮ de la barre du haut
                Command = Vm.DeleteFeedCommand,
            });
        await Vm.OnAppearingAsync();
    }

    private static Article? ArticleOf(object? sender) => (sender as BindableObject)?.BindingContext as Article;

    private void OnFolderTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is FolderChip chip) Vm.SelectFolderCommand.Execute(chip);
    }

    private void OnArticleTapped(object? sender, TappedEventArgs e)
    {
        if (ArticleOf(sender) is { } a) Vm.OpenCommand.Execute(a);
    }

    private void OnSwipeToggleRead(object? sender, EventArgs e)
    {
        if (ArticleOf(sender) is { } a) Vm.ToggleReadCommand.Execute(a);
    }

    private void OnSwipeToggleFavorite(object? sender, EventArgs e)
    {
        if (ArticleOf(sender) is { } a) Vm.ToggleFavoriteCommand.Execute(a);
    }
}

/// <summary>Onglet « À la une » : tous les flux.</summary>
public sealed class HomePage : ArticlesPage
{
    public HomePage(ArticlesViewModel vm) : base(vm) => vm.Configure(ArticleScope.All);
}

/// <summary>Onglet « Favoris ».</summary>
public sealed class FavoritesPage : ArticlesPage
{
    public FavoritesPage(ArticlesViewModel vm) : base(vm) => vm.Configure(ArticleScope.Favorites);
}
