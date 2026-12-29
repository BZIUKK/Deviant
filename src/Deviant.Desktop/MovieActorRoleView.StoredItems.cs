using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;
using Deviant.Export.Models;
using Microsoft.Win32;
using System.IO;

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
        PreviewStoredItem.IsEnabled=cancellation is null&&!authoredActionActive&&!itemWindowProcessing&&bulkMode&&StoredItemChoice.SelectedItem is ItemChoice item&&
            NativeRigidItemAnimationSession.CanAttempt(item.Link);
        PreviewStoredItem.ToolTip=PreviewStoredItem.IsEnabled?"Validate exact source hierarchy and full inline motion before preview.":
            "Select one stored target with complete unique standalone node-track metadata; unsupported links remain inspectable.";
    }
    private void StoredItemChoice_Changed(object sender,SelectionChangedEventArgs e)=>UpdateStoredItemButton();
    public Task<NativeRigidItemAnimationSession> OpenSelectedRigidItemAsync(CancellationToken token=default)
    {
        if(!bulkMode||RoleRows.SelectedItem is not BulkRow row||StoredItemChoice.SelectedItem is not ItemChoice choice)
            throw new InvalidOperationException("Select one supported, exact stored item target.");
        return OpenRigidItemCoreAsync(row.Evidence,choice.Link,()=>ReferenceEquals((RoleRows.SelectedItem as BulkRow)?.Evidence,row.Evidence)&&
            ReferenceEquals((StoredItemChoice.SelectedItem as ItemChoice)?.Link,choice.Link),token);
    }
    private async Task<NativeRigidItemAnimationSession> OpenRigidItemCoreAsync(CinematicActionReference action,CinematicStoredItemLink item,
        Func<bool>? selectionStillCurrent,CancellationToken token,bool previewStoredSegment=false)
    {
        if(bulkIndex is not {} index||snapshot is not {} source||budget is not {} memory||
            !NativeRigidItemAnimationSession.CanAttempt(item)||cancellation is not null||authoredActionActive||itemWindowProcessing)
            throw new InvalidOperationException("Selected animated object is unavailable; refresh animations.");
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);long current=generation;
        UpdateButtons();RoleStatus.Text="Validating the selected object's exact geometry and motion.";
        var task=Task.Run(()=>NativeRigidItemAnimationSession.OpenAsync(source,index,action,item,memory,own.Token,previewStoredSegment),own.Token);
        active.Add(task);NativeRigidItemAnimationSession? candidate=null;
        try
        {
            candidate=await task;own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(snapshot,source)||!ReferenceEquals(bulkIndex,index)||
                selectionStillCurrent is not null&&!selectionStillCurrent())throw new OperationCanceledException(own.Token);
            RoleStatus.Text="Exact isolated object motion validated. Full scene placement and material textures are not included.";
            var result=candidate;candidate=null;return result;
        }
        finally{candidate?.Dispose();active.Remove(task);if(current==generation){cancellation=null;UpdateButtons();}own.Dispose();}
    }

    /// <summary>Optional presenter for a host or headless fixture. The exact native session
    /// is always opened first; the presenter cannot substitute a different model or clip.</summary>
    public Func<NativeRigidItemAnimationSession,bool,CancellationToken,Task>? LibraryRigidItemPresenter{get;set;}
    public async Task RunLibraryRigidItemAsync(CinematicActionReference action,CinematicStoredItemLink item,bool export,CancellationToken token=default,Window? owner=null,bool previewStoredSegment=false,CinematicCutsceneEntry? cutscene=null)
    {
        NativeRigidItemAnimationSession? session=null;long current=generation;bool presentationOwned=false;
        try
        {
            session=await OpenRigidItemCoreAsync(action,item,null,token,previewStoredSegment&&!export);token.ThrowIfCancellationRequested();
            presentationOwned=itemWindowProcessing=true;UpdateButtons();
            if(LibraryRigidItemPresenter is {} presenter)
                await presenter(session,export,token);
            else if(export)
            {
                var name=string.Concat((session.StoredLabel+"-"+session.ClipName).Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c));
                if(name.Length>150)name=name[..150];
                var dialog=new SaveFileDialog{Filter="FBX model (*.fbx)|*.fbx",FileName=name+"-animated.fbx",AddExtension=true,DefaultExt=".fbx",OverwritePrompt=true};
                if((owner is null?dialog.ShowDialog():dialog.ShowDialog(owner))!=true)throw new OperationCanceledException(token);
                RoleStatus.Text="Exporting exact animated object FBX.";
                var retained=session;
                await Task.Run(()=>retained.ExportFbxAsync(dialog.FileName,new(Overwrite:true,MediaPackaging:FbxMediaPackaging.Embedded),token:token),token);
            }
            else
            {
                using var context= cutscene is not null&&session.PreviewSegment is not null&&snapshot is {} src&&budget is {} memory&&bulkIndex is {} idx&&idx.Cutscenes.Any(e=>ReferenceEquals(e,cutscene))?await Task.Run(()=>CinematicTimelinePreview.TryOpenAsync(src,cutscene,action,memory,token),token):null;
                using var window=new RigidItemPreviewWindow(session,context);if(owner is not null)window.Owner=owner;session=null;
                window.ProcessingChanged+=(_,_)=>itemWindowProcessing=window.IsProcessing;
                window.ShowDialog();
            }
            token.ThrowIfCancellationRequested();
            if(current==generation)RoleStatus.Text=export?"Animated object FBX complete.":"Exact isolated object animation preview complete.";
        }
        catch(OperationCanceledException){if(current==generation)RoleStatus.Text="Object animation operation cancelled.";throw;}
        catch(Exception error){if(current==generation)RoleStatus.Text="Object animation unavailable: "+error.Message;throw;}
        finally{if(presentationOwned)itemWindowProcessing=false;session?.Dispose();if(current==generation)UpdateButtons();}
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
