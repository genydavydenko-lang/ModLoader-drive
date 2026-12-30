using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ModLoader.UI.ViewModels;

namespace ModLoader.UI.Views;

public partial class CatalogPage : UserControl
{
    private ScrollViewer? _scrollViewer;

    public CatalogPage()
    {
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_scrollViewer is not null)
        {
            return;
        }

        _scrollViewer = FindScrollViewer(ItemsList);
        if (_scrollViewer is not null)
        {
            _scrollViewer.ScrollChanged += OnScrollChanged;
        }
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not CatalogViewModel vm || _scrollViewer is null)
        {
            return;
        }

        // Trigger prefetch even when the first page is shorter than the viewport.
        // The previous ScrollableHeight > 0 guard made the next page unreachable
        // whenever the initial result set did not fill the list.
        if (_scrollViewer.VerticalOffset >= Math.Max(0, _scrollViewer.ScrollableHeight - 500))
        {
            _ = vm.LoadMoreAsync();
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
