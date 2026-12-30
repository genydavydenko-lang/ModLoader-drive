using System.Windows;
using System.Windows.Controls;
using ModLoader.UI.Services;
using ModLoader.UI.ViewModels;

namespace ModLoader.UI.Views;

public partial class ModDetailsPage : UserControl
{
    private ModDetailsViewModel? _viewModel;
    private string? _loadedUrl;

    public ModDetailsPage()
    {
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Attach();
        _ = EnsureBrowserAsync();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Attach();
        _loadedUrl = null;
        if (IsLoaded)
        {
            _ = EnsureBrowserAsync();
        }
    }

    private void Attach()
    {
        if (_viewModel is not null)
        {
            _viewModel.ReloadEmbeddedRequested -= OnReloadRequested;
        }

        _viewModel = DataContext as ModDetailsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.ReloadEmbeddedRequested += OnReloadRequested;
        }
    }

    private void OnReloadRequested()
    {
        try
        {
            if (Browser.CoreWebView2 is not null)
            {
                Browser.Reload();
            }
            else
            {
                _loadedUrl = null;
                _ = EnsureBrowserAsync();
            }
        }
        catch
        {
            // The error panel is already shown.
        }
    }

    private async Task EnsureBrowserAsync()
    {
        var url = _viewModel?.PageUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            BrowserErrorPanel.Visibility = Visibility.Visible;
            BrowserErrorText.Text = "У этой модификации нет ссылки на страницу сайта.";
            return;
        }

        if (_loadedUrl == url && Browser.CoreWebView2 is not null)
        {
            return;
        }

        try
        {
            var environment = await EmbeddedBrowserEnvironment.GetAsync();
            await Browser.EnsureCoreWebView2Async(environment);
            _loadedUrl = url;
            Browser.Source = new Uri(url);
        }
        catch (Exception ex)
        {
            BrowserErrorText.Text = ex.Message;
            BrowserErrorPanel.Visibility = Visibility.Visible;
            Browser.Visibility = Visibility.Collapsed;
        }
    }
}
