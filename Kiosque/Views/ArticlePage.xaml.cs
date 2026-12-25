namespace Kiosque.Views;

/// <summary>Lecteur. Les liens touchés sont ouverts à l'extérieur par <c>CachingWebViewClient</c>.</summary>
public partial class ArticlePage : ContentPage
{
    public ArticlePage(ArticleViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
