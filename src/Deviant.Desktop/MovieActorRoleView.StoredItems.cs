using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class MovieActorRoleView
{
    private bool itemWindowProcessing;
    private sealed record ItemChoice(CinematicStoredItemLink Link)
    {
        public string Label=>$"{Link.Target.StoredObjectLabel} · {Link.Target.Kind} · catalog {Link.Target.CatalogId}";
    }
    private void UpdateStoredItemChoices()
    {
        if(StoredItemChoice is null||PreviewStoredItem is null)return;
        var items=RoleRows.SelectedItem is BulkRow row?row.Evidence.StoredItems.Select(i=>new ItemChoice(i)).ToArray():[];
        StoredItemChoice.ItemsSource=items;StoredItemChoice.SelectedIndex=items.Length==1?0:-1;
        StoredItemChoice.Visibility=PreviewStoredItem.Visibility=items.Length==0?Visibility.Collapsed:Visibility.Visible;
        UpdateStoredItemButton();
    }
    private void UpdateStoredItemButton()
    {
        if(PreviewStoredItem is null||StoredItemChoice is null)return;
        PreviewStoredItem.IsEnabled=cancellation is null&&bulkMode&&StoredItemChoice.SelectedItem is ItemChoice item&&
            NativeRigidItemAnimationSession.CanAttempt(item.Link);
        PreviewStoredItem.ToolTip=PreviewStoredItem.IsEnabled?"Validate exact source hierarchy and full inline motion before preview.":
            "Select one stored target with complete unique standalone node-track metadata; unsupported links remain inspectable.";
    }
    private void StoredItemChoice_Changed(object sender,SelectionChangedEventArgs e)=>UpdateStoredItemButton();
    public async Task<NativeRigidItemAnimationSession> OpenSelectedRigidItemAsync(CancellationToken token=default)
    {
        if(!bulkMode||bulkIndex is not {} index||snapshot is not {} source||budget is not {} memory||
            RoleRows.SelectedItem is not BulkRow row||StoredItemChoice.SelectedItem is not ItemChoice choice||
            !NativeRigidItemAnimationSession.CanAttempt(choice.Link)||cancellation is not null)
            throw new InvalidOperationException("Select one supported, exact stored item target.");
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);long current=generation;
        UpdateButtons();RoleStatus.Text="Validating exact item hierarchy, geometry and inline clip.";
        var task=Task.Run(()=>NativeRigidItemAnimationSession.OpenAsync(source,index,row.Evidence,choice.Link,memory,own.Token),own.Token);
        active.Add(task);NativeRigidItemAnimationSession? candidate=null;
        try
        {
            candidate=await task;own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(snapshot,source)||!ReferenceEquals((RoleRows.SelectedItem as BulkRow)?.Evidence,row.Evidence)||
                !ReferenceEquals((StoredItemChoice.SelectedItem as ItemChoice)?.Link,choice.Link))throw new OperationCanceledException(own.Token);
            RoleStatus.Text="Exact source-space rigid animation validated. Scene-relative placement remains unknown; geometry-only preview.";
            var result=candidate;candidate=null;return result;
        }
        finally{candidate?.Dispose();active.Remove(task);if(current==generation){cancellation=null;UpdateButtons();}own.Dispose();}
    }
    private async void PreviewStoredItem_Click(object sender,RoutedEventArgs e)
    {
        NativeRigidItemAnimationSession? item=null;
        try
        {
            item=await OpenSelectedRigidItemAsync();
            var window=new RigidItemPreviewWindow(item){Owner=Window.GetWindow(this)};item=null;
            window.ProcessingChanged+=(_,_)=>itemWindowProcessing=window.IsProcessing;
            window.ShowDialog();
        }
        catch(OperationCanceledException){RoleStatus.Text="Item preview cancelled.";}
        catch(Exception error){RoleStatus.Text="Stored item preview unavailable: "+error.Message;}
        finally{itemWindowProcessing=false;item?.Dispose();}
    }
}
