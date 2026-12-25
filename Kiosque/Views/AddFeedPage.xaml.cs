namespace Kiosque.Views;

public partial class AddFeedPage : ContentPage
{
    private readonly AddFeedViewModel _vm;

    public AddFeedPage(AddFeedViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (string.IsNullOrEmpty(_vm.Url))
            UrlEntry.Focus();
    }

    private void OnSuggestionTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is FeedSuggestion s)
            _vm.UseSuggestionCommand.Execute(s);
    }
}
