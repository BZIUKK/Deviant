using System.Windows;
using System.Windows.Controls;

namespace Deviant.Desktop;

internal partial class RecordCategoriesView : UserControl
{
    public RecordCategoriesView() => InitializeComponent();

    public event Action<NavigationItem>? OpenCategoryRequested;

    private sealed record Category(NavigationItem Item)
    {
        public string Label => Item.Label;
        public string Description => Item.View switch
        {
            "animation" => "Browse animation metadata and clip references. Playback is unavailable.",
            "shader-picker" => "Choose a container to read stored shader programs and their source text.",
            "physics-picker" => "Choose a container to inspect physics records. Simulation is unavailable.",
            _ => "Inspect records in this archive."
        };
    }

    public void SetCategories(IEnumerable<NavigationItem> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var items = categories.Select(item => new Category(item)).ToArray();
        CategoryButtons.ItemsSource = items;
        CategoryButtons.Visibility = items.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Category category })
            OpenCategoryRequested?.Invoke(category.Item);
    }
}
