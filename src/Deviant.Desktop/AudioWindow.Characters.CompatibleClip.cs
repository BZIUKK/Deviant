using System.IO;
using Deviant.Core;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Export.Models;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private sealed record CompatibleClipSelection(AssetDescriptor Model,CharacterModelBindingResult ModelBinding,
        CharacterMeshLodBinding Detail,CompatibleArchiveClipSelector Selector,AssignedGameplayClipRequest? Assignment=null,AuthoredCinematicClipRequest? Authored=null,AuthoredCinematicSegmentSpec? SegmentSpec=null);
    private CompatibleClipSelection? compatibleClipSelection;
    private void ClearCompatibleClipSelection()
    {
        compatibleClipSelection=null;charactersView.SetCompatibleClipExportState(false);
    }

    private bool HasCompatibleClipSelection(AssetDescriptor model,CharacterModelBindingResult binding,CharacterMeshLodBinding detail) =>
        compatibleClipSelection is {} clip && modelView.HasAnimation && ReferenceEquals(clip.Model,model)&&
        ReferenceEquals(clip.ModelBinding,binding)&&ReferenceEquals(clip.Detail,detail);

    private async Task LoadCompatibleClipAsync(AssetDescriptor model,CharacterModelBindingResult binding,
        CharacterMeshLodBinding detail,CancellationToken token)
    {
        var owner=session??throw new InvalidOperationException("Open a workspace first.");
        var navigation=navigationGeneration;
        VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,token);
        var budget=renderMemoryBudget??throw new InvalidOperationException("The asset session is unavailable.");
        var selector=PickCompatibleClip(owner.Snapshot,budget,token);
        if(selector is null)throw new OperationCanceledException(token);
        await LoadExactCompatibleClipAsync(model,binding,detail,selector,null,token);
    }

    private async Task LoadExactCompatibleClipAsync(AssetDescriptor model,CharacterModelBindingResult binding,
        CharacterMeshLodBinding detail,CompatibleArchiveClipSelector selector,AssignedGameplayClipRequest? assignment,
        CancellationToken token,AuthoredCinematicClipRequest? authored=null,AuthoredCinematicSegmentSpec? segmentSpec=null)
    {
        var owner=session??throw new InvalidOperationException("Open a workspace first.");
        var navigation=navigationGeneration;
        var budget=renderMemoryBudget??throw new InvalidOperationException("The asset session is unavailable.");
        if(assignment is not null&&(assignment.Model.Catalog!=binding.CatalogIdentity||
            assignment.Model.SourceRig!=binding.SelectedIdentity||assignment.Revision!=binding.Revision||
            assignment.Selector!=selector||assignment.Clip.MemberPath is null))
            throw new InvalidOperationException("The assigned clip or selected source model changed.");
        if(authored is not null&&(assignment is not null||authored.Catalog!=binding.CatalogIdentity||authored.SourceRig!=binding.SelectedIdentity||authored.Revision!=binding.Revision||!selector.TopLevelInline||selector.ContainerOrdinal!=authored.Clip.Ordinal||selector.NativeId!=authored.Action.RawClip.Id||selector.ExactMemberPath is not null))
            throw new InvalidOperationException("The authored clip or exact selected model variant changed.");
        VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,token);
        ClearCharacterPose(); await LoadCharacterModelAsync(model,token);
        VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,token);
        var preview=modelView.CurrentSnapshot??throw new InvalidOperationException("Model preview unavailable.");
        await AttachCompatibleClipAsync(owner,navigation,model,binding,detail,selector,preview,budget,token,assignment,authored,segmentSpec);
    }

    private async Task AttachCompatibleClipAsync(AudioExplorerSession owner,long navigation,AssetDescriptor model,
        CharacterModelBindingResult binding,CharacterMeshLodBinding detail,CompatibleArchiveClipSelector selector,
        RenderAssetSnapshot preview,AssetMemoryBudget budget,CancellationToken token,AssignedGameplayClipRequest? assignment=null,AuthoredCinematicClipRequest? authored=null,AuthoredCinematicSegmentSpec? segmentSpec=null)
    {
        using var snapshotLease=preview.AcquireLease();
        var mesh=preview.Meshes.Values.Single(m=>m.Identity==detail.MeshDataIdentity&&m.GroupIndex==detail.GroupIndex);
        CompatibleArchiveClipSession? clip=null;
        bool animationAttached=false;CinematicTimelinePreview? timeline=null;
        try
        {
            clip=await Task.Run(()=>CompatibleArchiveClipSession.OpenAsync(owner.Snapshot,binding,mesh,selector,budget,token),token);
            VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,token);
            if(!ReferenceEquals(preview,modelView.CurrentSnapshot))throw new OperationCanceledException(token);
            var retained=clip;
            var exact=retained.Selector;
            if(assignment is not null&&(assignment.Selector!=exact||assignment.Clip!=retained.Descriptor.Identity))
                throw new InvalidDataException("The resolved clip does not match the selected named graph row.");
            if(authored is not null&&(retained.Descriptor.Identity!=authored.Clip||retained.Binding.SkeletonIdentity!=authored.SourceRig||!exact.TopLevelInline||exact.InlineSha256 is null))
                throw new InvalidDataException("The resolved inline clip or rig does not match the authored variant.");
            // SetAnimationAsync takes ownership even on failure; no stale clip state until it returns.
            var display=authored is not null?retained.Descriptor with{Label=authored.DisplayName}:assignment is null?retained.Descriptor:retained.Descriptor with{Label=assignment.DisplayName};
            var segment=authored?.PreviewStoredSegment==true?segmentSpec?.Bind(retained.Binding.Timing):null;
            if(segment is not null&&authored?.Cutscene is {} entry)
                timeline=await Task.Run(()=>CinematicTimelinePreview.TryOpenAsync(owner.Snapshot,entry,authored.Action,budget,token),token);
            clip=null;
            await modelView.SetAnimationAsync(display,segment?.Duration??retained.Binding.Timing.Duration,
                (seconds,inPlace,cancellation)=>Task.Run(()=>retained.CreateFrame(segment?.SourceSeconds(seconds)??(float)seconds,inPlace,cancellation),cancellation),
                ct=>{VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,ct);retained.EnsureUnchanged();return Task.CompletedTask;},
                retained,token,ownerMotionOnly:retained.OwnerOnlyMotionWitnessSeconds is not null,segment:segment,timeline:timeline);
            timeline=null;
            animationAttached=true;
            VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,token);
            compatibleClipSelection=new(model,binding,detail,exact,assignment,authored,segment is null?null:segmentSpec);
            charactersView.SetCompatibleClipExportState(true);
            charactersView.SetStatus(authored is not null?(segment is not null?"Stored cutscene segment on isolated model. Timing only; scene placement and synchronization unverified. Export uses complete source clip.":authored.PreviewStoredSegment?"Selected stored action timing unavailable for isolated segment preview; full source clip shown.":"Exact authored catalog clip decoded on selected isolated model; runtime performer and scene placement unverified. Use Animation to play or scrub."):assignment is null?"Compatible clip only; original actor not established. Use the Animation tab to play or scrub.":$"{assignment.StoredGraphLabel} selected on {assignment.Model.ModelLabel}. {assignment.Model.EvidenceLabel} graph availability; original individual clip performer not established.");
        }
        catch
        {
            // SetAnimationAsync may have completed just before cancellation. Do not leave an
            // orphaned named preview, and never clear a newer navigation/selection's animation.
            if(animationAttached&&navigation==navigationGeneration&&ReferenceEquals(owner,session)&&
                ReferenceEquals(model,charactersView.SelectedDescriptor)&&ReferenceEquals(preview,modelView.CurrentSnapshot))
                await modelView.ClearAnimationAsync();
            throw;
        }
        finally { clip?.Dispose();timeline?.Dispose(); }
    }

    private static Task<T> RunCompatibleClipSamplingAsync<T>(Func<CancellationToken,Task<T>> sample,CancellationToken token) =>
        Task.Run(()=>sample(token),token);

    private async Task ExportCompatibleClipFbxAsync(AudioExplorerSession owner,long navigation,
        AssetDescriptor model,CharacterModelBindingResult binding,CharacterMeshLodBinding detail,CancellationToken token)
    {
        VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,token);
        if(!HasCompatibleClipSelection(model,binding,detail)||compatibleClipSelection is not {} selectedClip)
            throw new InvalidOperationException("The compatible clip preview changed.");
        var preview=modelView.CurrentSnapshot??throw new InvalidOperationException("Preview the model first.");
        using var retained=preview.AcquireLease();
        var mesh=preview.Meshes.Values.Single(m=>m.Identity==detail.MeshDataIdentity&&m.GroupIndex==detail.GroupIndex);
        var path=PickCharacterFbxPath(selectedClip.Authored?.ExportFileLabel??selectedClip.Assignment?.ExportFileLabel);if(path is null)throw new OperationCanceledException(token);
        void Verify(CancellationToken ct)
        {
            VerifyCharacterPoseSelection(owner,navigation,model,binding,detail,ct);
            if(!ReferenceEquals(compatibleClipSelection,selectedClip))
                throw new OperationCanceledException(ct);
        }
        Verify(token);
        var models=nativeModels??throw new InvalidOperationException("The model loader is unavailable.");
        var options=new FbxGeometryExportOptions(Overwrite:true,MediaPackaging:FbxMediaPackaging.Embedded);
        // The active playback owns a full clip, per-vertex frame buffers and the viewport's
        // converted geometry/textures. Export needs its own source-qualified clip and atlas scratch.
        // Retain the immutable model snapshot, drain playback and release the viewport before opening
        // the export clip, rather than bypassing the configured shared session limit.
        double position=modelView.PauseAnimationForExport();
        bool restore=false;
        var restoreToken=navigationCancellation.Token;
        try
        {
            charactersView.SetStatus("Preparing animated FBX: temporarily releasing preview memory. The selected clip will be restored paused.");
            await modelView.UnloadAsync();
            restore=true;
            Verify(token);
            var named=selectedClip.Assignment;var authored=selectedClip.Authored;
            if(authored is not null){try{var revalidated=await Task.Run(()=>authored.RevalidateAsync(owner.Snapshot,preview.MemoryBudget,token),token);if(selectedClip.SegmentSpec is not null&&selectedClip.SegmentSpec!=revalidated)throw new InvalidDataException("Stored segment timing changed before export.");}catch(OperationCanceledException){throw;}catch{if(ReferenceEquals(compatibleClipSelection,selectedClip))ClearCompatibleClipSelection();throw;}}
            if(named is not null)
            {
                try {named=await Task.Run(()=>named.RevalidateAsync(owner.Snapshot,preview.MemoryBudget,token),token);}
                catch(OperationCanceledException){throw;}
                catch {if(ReferenceEquals(compatibleClipSelection,selectedClip))ClearCompatibleClipSelection();throw;}
            }
            Verify(token);
            using(var clip=await Task.Run(()=>CompatibleArchiveClipSession.OpenAsync(owner.Snapshot,binding,mesh,selectedClip.Selector,preview.MemoryBudget,token),token))
            {
                Verify(token);
                // Sampling can complete its async validations synchronously; keep CPU work off the dispatcher.
                using var animation=await RunCompatibleClipSamplingAsync(ct=>authored is not null?clip.CreateFbxInputsAsync(authored.ExportClipName,ct):named is null?clip.CreateFbxInputsAsync(ct):clip.CreateFbxInputsAsync(named.ExportClipName,ct),token);
                Verify(token);
                var selection=new NativeModelFbxExportSelection(mesh.Key,mesh.Identity,mesh.GroupIndex,detail.LodOrdinal,new(mesh.Identity,mesh.Key,detail.LodOrdinal,mesh.GroupIndex));
                var report=await new NativeModelFbxExportCoordinator().ExportAsync(preview,model.Revision,selection,
                    (sourceMesh,sharedBudget,ct)=>models.CreateFbxMaterialInputsAsync(clip.ModelContainer,binding.CatalogIdentity,
                        sourceMesh,preview.Materials,ct,options,bakeCache:new MaterialBakeCache(cache),preparationCache:new NativeModelExportPreparationCache(cache)),
                    ct=>{ct.ThrowIfCancellationRequested();if(!ReferenceEquals(compatibleClipSelection,selectedClip))throw new OperationCanceledException(ct);clip.EnsureUnchanged();return Task.CompletedTask;},
                    owner.Snapshot.SourceRoot,path,options,token,
                    (_,_,ct)=>{ct.ThrowIfCancellationRequested();return Task.FromResult(clip.Skin);},
                    (_,_,ct)=>{ct.ThrowIfCancellationRequested();return Task.FromResult(animation);});
                Verify(token);
                charactersView.SetExportDetails((authored is not null?$"{authored.ExportClipName} on exact authored catalog {authored.Role.StoredCharacterCatalog!.CatalogId}; isolated source-space export, runtime performer unverified.":named is null?"Compatible archive clip (original actor unverified).":$"{named.StoredGraphLabel} on {named.Model.ModelLabel}. {named.Model.EvidenceLabel} graph availability; offline selected clip, not in-game clip playback.")+Environment.NewLine+
                    string.Join(Environment.NewLine,report.Losses.Select(loss=>loss.Detail)));
                charactersView.SetStatus($"Animated FBX exported with {report.Losses.Count:N0} notices. See Advanced.");
            }
        }
        finally
        {
            // A cancelled export still restores the previous preview if the workspace, model and
            // detail remain current. A navigation/selection change must never resurrect it.
            if(restore&&ReferenceEquals(compatibleClipSelection,selectedClip)&&!restoreToken.IsCancellationRequested)
            {
                try
                {
                    Verify(restoreToken);
                    await modelView.LoadAsync(preview,restoreToken);
                    Verify(restoreToken);
                    modelView.SetBackLabel("Close preview");
                    modelView.SetDisplayName(charactersView.SelectedDisplayName);
                    await AttachCompatibleClipAsync(owner,navigation,model,binding,detail,selectedClip.Selector,preview,preview.MemoryBudget,restoreToken,selectedClip.Assignment,selectedClip.Authored,selectedClip.SegmentSpec);
                    await modelView.RestoreAnimationPlayheadAsync(position);
                    charactersView.SetStatus(selectedClip.Assignment is null&&selectedClip.Authored is null?"Selected compatible clip restored paused. See export status.":"Selected named clip restored paused. See export status.");
                    if(selectedClip.Assignment is not null||selectedClip.Authored is not null)modelView.SelectAnimationTab();
                }
                catch(OperationCanceledException) { }
                catch(Exception error)
                {
                    if(ReferenceEquals(compatibleClipSelection,selectedClip))ClearCompatibleClipSelection();
                    charactersView.SetExportDetails("Preview restore error: "+error.Message);
                    charactersView.SetStatus("The export finished or stopped, but the preview could not be restored. Load the compatible clip again.");
                }
            }
        }
    }

    private CompatibleArchiveClipSelector? PickCompatibleClip(ArchiveSnapshot archive,AssetMemoryBudget budget,CancellationToken token)
    {
        var dialog=new Window{Title="Compatible archive clip",Width=540,Height=390,ResizeMode=ResizeMode.CanResize,
            Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        ThemePalette.ApplyWindow(dialog);
        var panel=new StackPanel{Margin=new Thickness(18)};
        panel.Children.Add(new TextBlock{Text="Choose a clip from this archive. Matching joint keys permit a compatibility preview but do not prove the animation belongs to the selected character.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        panel.Children.Add(new TextBlock{Text="Archive container ordinal"});
        var ordinal=new TextBox{Margin=new Thickness(0,3,0,7)};panel.Children.Add(ordinal);
        var browse=new Button{Content="List clips in this one container",Margin=new Thickness(0,0,0,8)};panel.Children.Add(browse);
        var clips=new ComboBox{DisplayMemberPath="Label",Margin=new Thickness(0,0,0,8)};panel.Children.Add(clips);
        panel.Children.Add(new TextBlock{Text="Or enter the exact clip native ID (decimal)"});
        var nativeId=new TextBox{Margin=new Thickness(0,3,0,8)};panel.Children.Add(nativeId);
        var status=new TextBlock{Text="Only the specified container is inspected.",TextWrapping=TextWrapping.Wrap};panel.Children.Add(status);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        var load=new Button{Content="Load compatible clip",IsDefault=true,Margin=new Thickness(0,0,8,0)};
        var cancel=new Button{Content="Cancel",IsCancel=true};buttons.Children.Add(load);buttons.Children.Add(cancel);panel.Children.Add(buttons);
        dialog.Content=panel;
        CompatibleArchiveClipSelector? result=null;
        using var life=CancellationTokenSource.CreateLinkedTokenSource(token);
        bool closed=false; bool busy=false;
        dialog.Closed+=(_,_)=>{closed=true;life.Cancel();};
        ordinal.TextChanged+=(_,_)=>clips.ItemsSource=null;
        clips.SelectionChanged+=(_,_)=>{if(clips.SelectedItem is CompatibleArchiveClipChoice c)nativeId.Text=c.Selector.NativeId.ToString(System.Globalization.CultureInfo.InvariantCulture);};
        bool Ordinal(out long value)=>long.TryParse(ordinal.Text.Trim(),out value)&&value>=0&&value<archive.Records.Count;
        browse.Click+=async (_,_)=>{
            if(busy||!Ordinal(out long value)){status.Text="Enter a valid archive ordinal.";return;}
            busy=true;browse.IsEnabled=false;load.IsEnabled=false;status.Text="Reading native clip entries…";
            try{
                var found=await CompatibleArchiveClipSession.ListAsync(archive,value,budget,life.Token);
                if(!closed&&!life.IsCancellationRequested&&Ordinal(out var current)&&current==value){
                    clips.ItemsSource=found;status.Text=$"{found.Count:N0} clip entries. Compatibility is checked on load.";
                }
            }catch(OperationCanceledException){}catch(Exception error){if(!closed)status.Text=error.Message;}
            finally{busy=false;if(!closed){browse.IsEnabled=true;load.IsEnabled=true;}}
        };
        load.Click+=(_,_)=>{
            if(busy||!Ordinal(out var value)||!uint.TryParse(nativeId.Text.Trim(),out var id)){status.Text="Enter a valid container ordinal and native clip ID.";return;}
            var item=clips.SelectedItem as CompatibleArchiveClipChoice;
            result=item is not null&&item.Selector.ContainerOrdinal==value&&item.Selector.NativeId==id?item.Selector:new(value,id);
            dialog.DialogResult=true;
        };
        return dialog.ShowDialog()==true?result:null;
    }
}
