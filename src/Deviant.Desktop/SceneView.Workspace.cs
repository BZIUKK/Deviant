using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Deviant.Desktop;

public partial class SceneView
{
    private bool listVisible = true, inspectorVisible = true, compact;
    private GridLength listWidth = new(238), inspectorWidth = new(272);

    private void SceneLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        bool next = e.NewSize.Width < 990;
        if (next != compact)
        {
            compact = next;
            if (compact && listVisible && inspectorVisible)
            {
                inspectorVisible = selectedOccurrence is not null;
                listVisible = !inspectorVisible;
            }
            else if (!compact) listVisible = inspectorVisible = true;
        }
        ApplyPanels();
    }

    private void ApplyPanels()
    {
        double width = SceneLayout.ActualWidth;
        if (width <= 0) return;
        // Bound the splitter positions as well as the initial widths, so the
        // center stays usable after moving a wide window to a smaller display.
        Configure(SceneListColumn, SceneTabs, ListSplitter, 1, listVisible, 180, ref listWidth);
        Configure(InspectorColumn, SceneInspector, InspectorSplitter, 3, inspectorVisible, 202, ref inspectorWidth);
        SceneListToggle.Content = listVisible ? "Hide list" : "Show list";
        InspectorToggle.Content = inspectorVisible ? "Hide inspector" : "Inspector";

        void Configure(ColumnDefinition column, FrameworkElement panel, GridSplitter splitter,
            int splitIndex, bool show, int minimum, ref GridLength saved)
        {
            if (column.Width.Value > 0) saved = column.Width;
            column.MinWidth = show ? minimum : 0;
            column.MaxWidth = show ? Math.Max(minimum, Math.Min(480, width * (compact ? .46 : .31))) : 0;
            column.Width = show ? saved : new GridLength(0);
            SceneLayout.ColumnDefinitions[splitIndex].Width = new GridLength(show ? 7 : 0);
            panel.Visibility = splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SceneListToggle_Click(object sender, RoutedEventArgs e)
    {
        listVisible = !listVisible;
        if (compact && listVisible) inspectorVisible = false;
        ApplyPanels();
    }

    private void InspectorToggle_Click(object sender, RoutedEventArgs e)
    {
        inspectorVisible = !inspectorVisible;
        if (compact && inspectorVisible) listVisible = false;
        ApplyPanels();
    }

    private void RegionToggle_Click(object sender, RoutedEventArgs e)
    {
        ExportPanel.Visibility = Visibility.Collapsed;
        RegionPanel.Visibility = RegionPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ExportToggle_Click(object sender, RoutedEventArgs e)
    {
        RegionPanel.Visibility = Visibility.Collapsed;
        ExportPanel.Visibility = ExportPanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateSceneActions()
    {
        if (SceneWelcome is null || Rows is null || SceneViewport is null) return;
        var choice = Rows.SelectedItem as SceneCatalogRow;
        bool busy = scenePipelineActive || sectionLoadingActive || renderLoadingActive || exportActive;
        bool loaded = renderSnapshot is not null;
        ResumeMaterialsButton.Visibility = !busy && renderSnapshot is { } source &&
            source.Revision == session?.Revision && SceneViewport.CanResumeMaterials(source)
            ? Visibility.Visible : Visibility.Collapsed;
        ResumeMaterialsButton.IsEnabled = !SceneViewport.MaterialUpdatesDraining;
        LoadSceneButton.IsEnabled = choice is not null && !busy;
        LoadSceneButton.Content = loaded && choice?.Identity == section?.Descriptor.Identity ? "Reload scene" : "Load scene";
        MetadataButton.IsEnabled = section is not null && !busy;
        DiscoverMore.Visibility = DiscoverMore.IsEnabled || session?.Progress.HasMore == true
            ? Visibility.Visible : Visibility.Collapsed;
        Previous.Visibility = Next.Visibility = Previous.IsEnabled || Next.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        ExportLoadedButton.IsEnabled = loaded && !busy;
        ExportAllButton.IsEnabled = loaded && !busy && SelectedBranchIdentity is not null;
        QueueScene.IsEnabled = loaded && !busy && QueueRequested is not null;
        RegionToggle.IsEnabled = section is not null;
        ExportToggle.IsEnabled = section is not null;
        ShowHidden.IsEnabled = loaded;
        SceneWelcome.Visibility = !loaded && !busy && !regionsLoadingActive && !SceneViewport.HasVisibleGeometry
            ? Visibility.Visible : Visibility.Collapsed;
        if (SceneWelcome.Visibility == Visibility.Visible)
        {
            SceneWelcomeTitle.Text = choice?.Label ?? (Rows.Items.Count == 0 && Search.Text.Length != 0
                ? "No matching scenes" : "Choose a scene");
            SceneWelcomeHint.Text = choice is not null ? "Load the whole scene, then select an object to inspect its meshes and textures."
                : Rows.Items.Count == 0 && Search.Text.Length != 0 ? "Try a shorter name or clear the search."
                : "Choose a scene from the list and press Enter or double-click to load it.";
            WelcomeLoad.Content = choice is null ? "Browse scenes" : "Load scene";
        }
        if (!ReferenceEquals(SceneTitle.Tag, section?.Descriptor))
        {
            SceneTitle.Tag = section?.Descriptor;
            SceneTitle.Text = section is { } current ? new SceneCatalogRow(current.Descriptor).Label : "";
        }
    }

    private void ResumeMaterials_Click(object sender, RoutedEventArgs e)
    {
        if (!ResumeMaterialsButton.IsVisible || !ResumeMaterialsButton.IsEnabled ||
            renderSnapshot is not { } source || source.Revision != session?.Revision) return;
        SceneViewport.ResumeMaterials(source);
    }

    private async void WelcomeLoad_Click(object sender, RoutedEventArgs e)
    {
        if (Rows.SelectedItem is SceneCatalogRow) { await LoadSelectedSceneAsync(); return; }
        listVisible = true;
        if (compact) inspectorVisible = false;
        ApplyPanels();
        SceneTabs.SelectedIndex = 0;
        Search.Focus();
        Search.SelectAll();
    }

    private async void LoadSceneButton_Click(object sender, RoutedEventArgs e) => await LoadSelectedSceneAsync();

    private async void SceneRows_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (!e.IsRepeat) await LoadSelectedSceneAsync();
    }

    private async void SceneSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Down) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (searchTimer.IsEnabled || queryActive)
        {
            searchTimer.Stop();
            try { await QueryAsync(); }
            catch (OperationCanceledException) { return; }
        }
        if (queriesSuspended || Rows.Items.Count == 0 || !Search.IsKeyboardFocusWithin) return;
        Rows.SelectedIndex = 0;
        if (e.Key == Key.Enter && Rows.Items.Count == 1) await LoadSelectedSceneAsync();
        else
        {
            Rows.ScrollIntoView(Rows.SelectedItem);
            (Rows.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
        }
    }

    private async void OpenMappedTexture_Click(object sender, RoutedEventArgs e) => await OpenMappedTextureAsync();

    private async void MappedTextures_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (!e.IsRepeat) await OpenMappedTextureAsync();
    }
}
