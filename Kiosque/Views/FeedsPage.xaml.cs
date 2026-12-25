namespace Kiosque.Views;

public partial class FeedsPage : ContentPage
{
    private readonly FeedsViewModel _vm;

    public FeedsPage(FeedsViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.LoadAsync();
    }

    private static FeedListItem? ItemOf(object? sender) => (sender as BindableObject)?.BindingContext as FeedListItem;

    private void OnFeedTapped(object? sender, TappedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _vm.OpenCommand.Execute(item);
    }

    private void OnMenu(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item) _vm.ShowMenuCommand.Execute(item);
    }

    private void OnFolderTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is FeedGroup group) _vm.OpenFolderCommand.Execute(group);
    }

    private void OnFolderMenu(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is FeedGroup group) _vm.ShowFolderMenuCommand.Execute(group);
    }

    private void OnRename(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item) _vm.RenameCommand.Execute(item);
    }

    private void OnDelete(object? sender, EventArgs e)
    {
        if (ItemOf(sender) is { } item) _vm.DeleteCommand.Execute(item);
    }
}
