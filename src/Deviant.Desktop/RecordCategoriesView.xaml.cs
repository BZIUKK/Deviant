using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Deviant.Assets;
using Deviant.Core;

namespace Deviant.Desktop;

internal partial class RecordCategoriesView : UserControl
{
    public RecordCategoriesView() => InitializeComponent();
    public event Action<NavigationItem>? OpenCategoryRequested;
    public event Action<string, ResourceIdentity>? OpenContainerRequested;
    private sealed record Category(NavigationItem Item)
    {
        public string Label => Item.Label;
        public string Description => Item.View switch
        {
            "shader-picker" => "Read stored shader programs and source text in a selected container. Some containers contain no shaders.",
            "physics-picker" => "Inspect stored physics records in a selected container. This is not a physics simulator.",
            "raw-archive" => "Open the raw archive browser for resource types, IDs, and container-level research in a separate window.",
            _ => "Inspect specialist records in this archive."
        };
    }
    private sealed record ContainerRow(ResourceIdentity Identity, uint Id, long Ordinal, string Volume, long StoredBytes)
    { public string ResourceId => $"{Id} (0x{Id:X8})"; }
    private ContainerRow[] all=[];
    private string? picker;
    private Category[] categories=[];

    public void SetCategories(IEnumerable<NavigationItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        categories=items.Select(item=>new Category(item)).ToArray();
        ShowCategories();
    }
    public void ShowCategories()
    {
        picker=null; all=[];
        ContainerPicker.Visibility=Visibility.Collapsed; CategoryPanel.Visibility=Visibility.Visible;
        ContainerRows.ItemsSource=null;
        ResearchTitle.Text="Advanced / Research";
        ResearchPurpose.Text="Specialist archive tools. Most assets are easier to browse through the normal workspace pages.";
        CategoryButtons.ItemsSource=categories;
        CategoryButtons.Visibility=categories.Length==0?Visibility.Collapsed:Visibility.Visible;
        EmptyState.Visibility=categories.Length==0?Visibility.Visible:Visibility.Collapsed;
    }
    public void ShowContainerPicker(ArchiveSnapshot snapshot,string view)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if(view is not ("shader-picker" or "physics-picker"))throw new ArgumentException("Unknown research container tool.",nameof(view));
        picker=view;
        all=snapshot.Records.Where(r=>r.Type==29).Select(r=>new ContainerRow(new(snapshot.IndexContentId,r.Ordinal),r.Id,r.Ordinal,r.VolumeName,r.StoredSize)).ToArray();
        CategoryPanel.Visibility=Visibility.Collapsed;ContainerPicker.Visibility=Visibility.Visible;
        ResearchTitle.Text=view=="shader-picker"?"Shader sources · Research":"Physics records · Research";
        ResearchPurpose.Text=view=="shader-picker"?"Select a container to scan its stored shader source text. A container may contain no shaders.":"Select a container to scan its stored physics records. Simulation is unavailable.";
        ContainerSearch.Text=""; ApplySearch();
    }
    private void ApplySearch()
    {
        if(picker is null)return;
        var term=ContainerSearch.Text.Trim();
        ContainerRows.ItemsSource=all.Where(r=>term.Length==0 || r.ResourceId.Contains(term,StringComparison.OrdinalIgnoreCase)||r.Ordinal.ToString().Contains(term,StringComparison.OrdinalIgnoreCase)||r.Volume.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
        ContainerRows.SelectedItem=null; UpdateSelection();
    }
    private void UpdateSelection()
    {
        if(picker is null)return;
        var selected=ContainerRows.SelectedItem as ContainerRow;
        OpenContainerButton.IsEnabled=ClearContainerSelection.IsEnabled=selected is not null;
        OpenContainerButton.Content=picker=="shader-picker"?"Scan selected container":"Inspect selected container";
        ContainerStatus.Text=$"{ContainerRows.Items.Count:N0} of {all.Length:N0} containers. "+(selected is null?(ContainerRows.Items.Count==0?"No matches. Clear or change the search.":"Select a container to continue."):$"Selected {selected.ResourceId}, ordinal {selected.Ordinal}; open this container to see the results.");
    }
    private void Category_Click(object sender,RoutedEventArgs e)
    {if(sender is FrameworkElement{DataContext:Category category})OpenCategoryRequested?.Invoke(category.Item);}
    private void SearchChanged(object sender,TextChangedEventArgs e){if(ContainerRows is not null)ApplySearch();}
    private void SelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateSelection();
    private void Clear_Click(object sender,RoutedEventArgs e){ContainerRows.SelectedItem=null;UpdateSelection();}
    private void Back_Click(object sender,RoutedEventArgs e)=>ShowCategories();
    private void Open_Click(object sender,RoutedEventArgs e)=>OpenSelected();
    private void RowDoubleClick(object sender,MouseButtonEventArgs e)
    {if(e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(ContainerRows,source) is ListViewItem)OpenSelected();}
    private void OpenSelected()
    {if(picker is {} view&&ContainerRows.SelectedItem is ContainerRow row)OpenContainerRequested?.Invoke(view,row.Identity);else UpdateSelection();}
}
