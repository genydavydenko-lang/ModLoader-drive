using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace ModLoader.UI.Services;

/// <summary>Separate window with the embedded WebView2 browser. Used for diagnostics and manual site checks.</summary>
public partial class ModWebViewWindow : Window
{
    private readonly string _url;

    public ModWebViewWindow(string url, string? title = null)
    {
        InitializeComponent();
        _url = url;
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
        }

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var environment = await EmbeddedBrowserEnvironment.GetAsync();
            await Browser.EnsureCoreWebView2Async(environment);
            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            Browser.CoreWebView2.Settings.IsStatusBarEnabled = true;
            Browser.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess && Browser.Source is not null)
                {
                    AddressText.Text = Browser.Source.AbsoluteUri;
                }
                else if (!args.IsSuccess)
                {
                    AddressText.Text = $"Ошибка загрузки страницы ({args.WebErrorStatus}): {Browser.Source}";
                }
            };
            Browser.Source = new Uri(_url);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ErrorPanel.Visibility = Visibility.Visible;
            Browser.Visibility = Visibility.Collapsed;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try
        {
            Browser.Dispose();
        }
        catch
        {
            // ignored
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Browser.CanGoBack) Browser.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e)
    {
        if (Browser.CanGoForward) Browser.GoForward();
    }

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Browser.Reload();
        }
        catch
        {
            if (Browser.Source is not null) Browser.Source = new Uri(_url);
        }
    }
}
