using System.Windows;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    // History owns identifiers only. Pages retain their filters and selection,
    // while the viewport independently manages its bounded return lease.
    private sealed record PageVisit(string View, Guid? Collection = null, RenderTextureSelection? Texture = null);
    private readonly List<PageVisit> pageHistory = [new("home")];
    private int pageIndex;
    private int? replayIndex;

    private void ResetPageHistory()
    {
        replayIndex = null;
        pageHistory.Clear();
        pageIndex = -1;
        RememberPage(currentView == "library" ? new(libraryView, displayedCollection) :
            new(currentView is "model" ? "scenes" : currentView));
        if (pageIndex < 0) RememberPage(new("home"));
    }

    private void RememberPage(PageVisit page)
    {
        if (replayIndex is int requested && pageHistory[requested] == page)
        {
            pageIndex = requested;
            replayIndex = null;
        }
        else
        {
            replayIndex = null;
            // Modal pickers and transient record inspectors cannot be reopened
            // by name alone. Back still returns to their originating page.
            if (page.View is "home" or "audio" or "strings" or "characters" or "textures" or "dds" or
                "scenes" or "records" or "movies" or "animation" or "bookmarks" or "recent" or "filters" or
                "collections" or "collection" && (pageIndex < 0 || pageHistory[pageIndex] != page))
            {
                pageHistory.RemoveRange(pageIndex + 1, pageHistory.Count - pageIndex - 1);
                pageHistory.Add(page);
                if (pageHistory.Count > 64) pageHistory.RemoveAt(0);
                pageIndex = pageHistory.Count - 1;
            }
        }
        RefreshHistoryButtons();
    }

    private bool OnHistoryPage => pageIndex >= 0 && pageHistory[pageIndex].View ==
        (currentView == "library" ? libraryView : currentView);

    private void RefreshHistoryButtons()
    {
        if (HistoryBack is null || HistoryForward is null) return;
        bool enabled = IsWorkspaceValidated && replayIndex is null && pageIndex >= 0;
        HistoryBack.IsEnabled = enabled && (!OnHistoryPage || pageIndex > 0);
        HistoryForward.IsEnabled = enabled && OnHistoryPage && pageIndex + 1 < pageHistory.Count;
    }

    private async void HistoryBack_Click(object sender, RoutedEventArgs e) => await MoveHistoryAsync(-1);
    private async void HistoryForward_Click(object sender, RoutedEventArgs e) => await MoveHistoryAsync(1);

    private async Task MoveHistoryAsync(int direction)
    {
        if (!(direction < 0 ? HistoryBack : HistoryForward).IsEnabled || !IsWorkspaceValidated) return;
        int target = OnHistoryPage ? pageIndex + direction : pageIndex;
        if ((uint)target >= (uint)pageHistory.Count) return;
        var visit = pageHistory[target];
        replayIndex = target;
        RefreshHistoryButtons();
        try
        {
            switch (visit.View)
            {
                case "home":
                    Home_Click(this, new());
                    break;
                case "bookmarks" or "recent" or "filters" or "collections" or "collection":
                    BeginNavigation();
                    ShowLibrary(visit.View, visit.Collection);
                    SelectExplorerView(visit.View == "collection" ? "collections" : visit.View);
                    break;
                case "dds":
                    BeginNavigation();
                    ShowBrowse("dds");
                    break;
                case "textures" when visit.Texture is { } texture:
                    await OpenRenderedTextureAsync(texture, CancellationToken.None);
                    break;
                default:
                    await OpenHomeViewAsync(visit.View);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { NavigationError(error); }
        finally
        {
            if (replayIndex == target) replayIndex = null;
            RefreshHistoryButtons();
        }
    }
}
