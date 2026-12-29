using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using Deviant.Browser;
using Deviant.Core;
using Microsoft.Win32;

namespace Deviant.Desktop;

public partial class SceneView
{
    private const string PreviewRecipeExtension=".deviant-preview.json";
    private sealed record AppliedLeafRecipeInput(RenderAssetSnapshot Source,long Generation,string Key,Vector3 Position,Vector3 Rotation,Vector3 Scale);
    private sealed record StagedPreviewRecipe(RenderAssetSnapshot Source,long Generation,ScenePreviewTransformRecipe Recipe);
    private AppliedLeafRecipeInput? appliedLeafRecipe;
    private StagedPreviewRecipe? stagedPreviewRecipe;

    private bool RecipeSourceCurrent(RenderAssetSnapshot source,long generation,SceneRenderRequest request)=>
        generation==renderGeneration&&ReferenceEquals(renderSnapshot,source)&&ReferenceEquals(lastSuccessfulSceneRenderRequest,request)&&
        !renderLoadingActive&&!sectionLoadingActive&&!scenePipelineActive&&!regionsLoadingActive&&!exportActive&&
        source.Revision==session?.Revision&&ReferenceEquals(request.Section,section)&&CanRetainScene(source,false);

    private bool RecipeSourceAvailable()=>renderSnapshot is {} source&&lastSuccessfulSceneRenderRequest is {} request&&
        ResidentVerifier is not null&&RecipeSourceCurrent(source,renderGeneration,request);

    private async Task VerifyRecipeSourceAsync(RenderAssetSnapshot source,long generation,SceneRenderRequest request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!RecipeSourceCurrent(source,generation,request)||ResidentVerifier is not {} verify||!await verify(source,token)||
            !RecipeSourceCurrent(source,generation,request))throw new InvalidDataException("Preview recipe requires the exact currently verified loaded scene and source extents.");
        token.ThrowIfCancellationRequested();
    }

    private AppliedLeafRecipeInput? CurrentAppliedLeafRecipe()
    {
        if(appliedLeafRecipe is not {} receipt||SceneViewport.PreviewOccurrence is not {} current||
            !ReferenceEquals(renderSnapshot,receipt.Source)||receipt.Generation!=renderGeneration||receipt.Key!=current.Key)
        {appliedLeafRecipe=null;return null;}
        var original=SceneOccurrencePreview.FindLeaf(receipt.Source,receipt.Key);
        if(original is null)return null;
        var expected=SceneOccurrencePreview.Transform(original,receipt.Position,receipt.Rotation,receipt.Scale);
        return current.World==expected.World&&current.WorldBounds==expected.WorldBounds?receipt:null;
    }
    private void RecordLeafRecipe(RenderAssetSnapshot source,long generation,string key,Vector3 p,Vector3 r,Vector3 s)
    {
        if(generation==renderGeneration&&ReferenceEquals(renderSnapshot,source)&&SceneViewport.PreviewOccurrenceKey==key)
            appliedLeafRecipe=new(source,generation,key,p,r,s);
        else appliedLeafRecipe=null;
    }
    private StagedPreviewRecipe? CurrentStagedRecipe()
    {
        if(stagedPreviewRecipe is not {} staged)return null;
        if(staged.Generation!=renderGeneration||!ReferenceEquals(staged.Source,renderSnapshot)||SceneViewport.HasTemporaryPreview||
            (staged.Recipe.Mode=="leaf"?PreviewSelection()?.Key:PreviewGroupSelection()?.Node.Key)!=staged.Recipe.SelectedKey)
        {stagedPreviewRecipe=null;return null;}
        return staged;
    }
    private static Vector3 RecipeVector(System.Collections.Immutable.ImmutableArray<uint> values)=>new(BitConverter.UInt32BitsToSingle(values[0]),BitConverter.UInt32BitsToSingle(values[1]),BitConverter.UInt32BitsToSingle(values[2]));
    private static string RecipeVectorText(System.Collections.Immutable.ImmutableArray<uint> values)=>string.Join(" ",values.Select(x=>BitConverter.UInt32BitsToSingle(x).ToString("R",CultureInfo.InvariantCulture)));
    private void ShowStagedRecipe(StagedPreviewRecipe staged)
    {
        TransformPreviewPosition.Text=RecipeVectorText(staged.Recipe.Position);TransformPreviewRotation.Text=RecipeVectorText(staged.Recipe.RotationDegrees);TransformPreviewScale.Text=RecipeVectorText(staged.Recipe.Scale);
        TransformPreviewStatus.Text=$"Loaded Deviant preview recipe ({staged.Recipe.Members.Length:N0} exact rendered object(s)). Not applied. Choose Apply preview or Reset to discard the stage. No source or game changes.";
        TransformPreviewMatrix.Text="";
    }

    internal static string ValidatePreviewRecipePath(string path,string archiveRoot)
    {
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(archiveRoot))throw new ArgumentException("Choose a Deviant preview recipe file.");
        var full=Path.GetFullPath(path);
        // No NTFS alternate data streams, device namespaces, or ambiguous trailing path syntax.
        if(full.StartsWith(@"\\.\",StringComparison.Ordinal)||full.StartsWith(@"\\?\",StringComparison.Ordinal)||
            Path.GetRelativePath(Path.GetPathRoot(full)!,full).Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Any(part=>part.Contains(':')||part.EndsWith(' ')||part.EndsWith('.')))
            throw new InvalidDataException("Choose an ordinary preview recipe filename, not a device or alternate data stream.");
        if(!full.EndsWith(PreviewRecipeExtension,StringComparison.OrdinalIgnoreCase)||Path.GetDirectoryName(full) is not {} directory||!Directory.Exists(directory))
            throw new InvalidDataException("Choose an existing folder and a .deviant-preview.json file.");
        if(DirectoryBoundary.IsWithin(full,archiveRoot)||DirectoryBoundary.IsWithin(directory,archiveRoot))
            throw new ArchiveException("UnsafeOutput","Preview recipes must be outside the game/archive directory.");
        return full;
    }

    private async void SavePreviewRecipe_Click(object sender,RoutedEventArgs e)
    {
        var picker=new SaveFileDialog{Title="Save Deviant-only preview recipe",Filter="Deviant preview recipe (*.deviant-preview.json)|*.deviant-preview.json",DefaultExt=PreviewRecipeExtension,AddExtension=true,OverwritePrompt=false,FileName="Scene"+PreviewRecipeExtension};
        if(picker.ShowDialog()!=true)return;
        try{await SavePreviewRecipeFileAsync(picker.FileName);}
        catch(OperationCanceledException){TransformPreviewStatus.Text="Preview recipe save cancelled.";}
        catch(Exception error){TransformPreviewStatus.Text="Preview recipe not saved: "+error.Message;}
    }
    private async void LoadPreviewRecipe_Click(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog{Title="Load Deviant-only preview recipe",Filter="Deviant preview recipe (*.deviant-preview.json)|*.deviant-preview.json",CheckFileExists=true,Multiselect=false};
        if(picker.ShowDialog()!=true)return;
        try{await LoadPreviewRecipeFileAsync(picker.FileName);}
        catch(OperationCanceledException){TransformPreviewStatus.Text="Preview recipe load cancelled.";}
        catch(Exception error){TransformPreviewStatus.Text="Preview recipe not loaded: "+error.Message;}
    }

    private async Task RecipeOperationAsync(Func<CancellationToken,Task> operation,CancellationToken token)
    {
        Dispatcher.VerifyAccess();token.ThrowIfCancellationRequested();
        if(transformPreviewBusy)throw new InvalidOperationException("Finish the current preview operation first.");
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        transformPreviewBusy=true;RefreshTransformPreview();
        try{await operation(own.Token);}
        finally{transformPreviewBusy=false;RefreshTransformPreview();}
    }
    internal async Task SavePreviewRecipeFileAsync(string path,CancellationToken token=default)
    {
        await RecipeOperationAsync(async ct=>
        {
            var source=renderSnapshot??throw new InvalidOperationException("Load a scene first.");
            var request=lastSuccessfulSceneRenderRequest??throw new InvalidOperationException("A verified rendered scene is required.");var generation=renderGeneration;
            var root=session?.Snapshot.SourceRoot??throw new InvalidOperationException("No current archive.");
            var safe=ValidatePreviewRecipePath(path,root);if(File.Exists(safe))throw new IOException("Choose a new filename; existing recipes are never overwritten.");
            var activeGroup=SceneViewport.ActiveSubtreePreview;var leaf=CurrentAppliedLeafRecipe();
            if(activeGroup is null&&leaf is null)throw new InvalidOperationException("Apply and settle an exact preview first.");
            using var hold=source.AcquireLease();await VerifyRecipeSourceAsync(source,generation,request,ct);
            var stage=await Task.Run(()=>activeGroup is not null?ScenePreviewTransformRecipeCodec.Create(source,request,"group",activeGroup.SelectedKey,activeGroup.Position,activeGroup.RotationDegrees,activeGroup.Scale,ct):
                ScenePreviewTransformRecipeCodec.Create(source,request,"leaf",leaf!.Key,leaf.Position,leaf.Rotation,leaf.Scale,ct),ct);
            var bytes=ScenePreviewTransformRecipeCodec.Serialize(stage.Recipe,ct);
            bool exact=activeGroup is not null?ReferenceEquals(SceneViewport.ActiveSubtreePreview,activeGroup)&&stage.Group is {} verified&&
                SceneSubtreePreviewPlanner.IsCurrent(activeGroup,source,source.Revision,ct)&&verified.Entries.Length==activeGroup.Entries.Length&&
                verified.Entries.Zip(activeGroup.Entries).All(pair=>pair.First.Key==pair.Second.Key&&pair.First.AfterWorld==pair.Second.AfterWorld&&pair.First.AfterBounds==pair.Second.AfterBounds):
                ReferenceEquals(CurrentAppliedLeafRecipe(),leaf)&&stage.LeafReplacement is {} expected&&SceneViewport.PreviewOccurrence is {} current&&current.World==expected.World&&current.WorldBounds==expected.WorldBounds;
            if(!exact||!RecipeSourceCurrent(source,generation,request)||session?.Snapshot.SourceRoot!=root)throw new InvalidDataException("Active preview or source changed before save.");
            ct.ThrowIfCancellationRequested();_=ValidatePreviewRecipePath(safe,root); // physical boundary recheck immediately before CreateNew
            // Complete bounded output is prepared before creating a new file. Never truncate/overwrite a user file.
            using var file=new FileStream(safe,FileMode.CreateNew,FileAccess.Write,FileShare.Read);file.Write(bytes);file.Flush(true);
        },token);
        TransformPreviewStatus.Text="Deviant-only preview recipe saved. Source/game files are unchanged.";
    }

    internal Task LoadPreviewRecipeFileAsync(string path,CancellationToken token=default)=>RecipeOperationAsync(async ct=>
    {
        if(SceneViewport.HasTemporaryPreview)throw new InvalidOperationException("Reset the active preview before loading another recipe.");
        var safe=ValidatePreviewRecipePath(path,session?.Snapshot.SourceRoot??throw new InvalidOperationException("No current archive."));
        byte[] bytes;
        await using(var file=new FileStream(safe,FileMode.Open,FileAccess.Read,FileShare.Read,4096,true))
        {
            if(file.Length is <2 or >ScenePreviewTransformRecipeCodec.MaximumBytes)throw new InvalidDataException("Preview recipe exceeds input bounds.");
            bytes=new byte[(int)file.Length];await file.ReadExactlyAsync(bytes,ct);
            if(file.Length!=bytes.Length||file.Position!=bytes.Length)throw new InvalidDataException("Preview recipe file changed while reading.");
        }
        await StagePreviewRecipeCoreAsync(bytes,ct);
    },token);
    internal Task StagePreviewRecipeBytesAsync(ReadOnlyMemory<byte> bytes,CancellationToken token=default)=>RecipeOperationAsync(ct=>StagePreviewRecipeCoreAsync(bytes,ct),token);
    private async Task StagePreviewRecipeCoreAsync(ReadOnlyMemory<byte> bytes,CancellationToken token)
    {
        if(SceneViewport.HasTemporaryPreview)throw new InvalidOperationException("Reset the active preview before loading another recipe.");
        var source=renderSnapshot??throw new InvalidOperationException("Load the matching scene first.");
        var request=lastSuccessfulSceneRenderRequest??throw new InvalidOperationException("Load a verified rendered scene first.");var generation=renderGeneration;
        using var hold=source.AcquireLease();
        var recipe=ScenePreviewTransformRecipeCodec.Parse(bytes,token);
        var stage=await Task.Run(()=>ScenePreviewTransformRecipeCodec.Stage(recipe,source,request,token),token);
        await VerifyRecipeSourceAsync(source,generation,request,token);
        if(SceneViewport.HasTemporaryPreview||!RecipeSourceCurrent(source,generation,request))throw new InvalidDataException("Scene or active preview changed before staging.");
        stagedPreviewRecipe=null;
        if(stage.LeafOriginal is {} leaf)SelectMeshes([new RenderMeshSelection(leaf.Key)]);
        else if(stage.Group is {} group&&renderRows.TryGetValue(group.SelectedKey,out var row)&&row.Children.Count>0)SelectPreviewGroupFromRecipe(row);
        else throw new InvalidDataException("Exact selected preview object is no longer available.");
        if((recipe.Mode=="leaf"?PreviewSelection()?.Key:PreviewGroupSelection()?.Node.Key)!=recipe.SelectedKey)
            throw new InvalidDataException("Exact recipe selection could not be staged.");
        stagedPreviewRecipe=new(source,generation,recipe);
    }

    private async Task ApplyStagedRecipeAsync(StagedPreviewRecipe staged,RenderAssetSnapshot source,long generation,CancellationToken token)
    {
        var request=lastSuccessfulSceneRenderRequest??throw new InvalidOperationException("Load the matching scene first.");
        using var hold=source.AcquireLease();await VerifyRecipeSourceAsync(source,generation,request,token);
        var derived=await Task.Run(()=>ScenePreviewTransformRecipeCodec.Stage(staged.Recipe,source,request,token),token);
        if(!ReferenceEquals(CurrentStagedRecipe(),staged)||!RecipeSourceCurrent(source,generation,request))throw new InvalidDataException("Preview recipe selection changed before Apply.");
        if(derived.Group is {} group)
        {RequireGroupPresentation();await SceneViewport.SetSubtreePreviewAsync(source,group,false,token);}
        else if(derived.LeafOriginal is {} leaf&&derived.LeafReplacement is {} replacement)
        {
            await SceneViewport.SetOccurrencePreviewAsync(source,leaf,replacement,token);
            RecordLeafRecipe(source,generation,leaf.Key,RecipeVector(staged.Recipe.Position),RecipeVector(staged.Recipe.RotationDegrees),RecipeVector(staged.Recipe.Scale));
        }
        else throw new InvalidDataException("Exact staged preview unavailable.");
        if(ReferenceEquals(stagedPreviewRecipe,staged))stagedPreviewRecipe=null;
    }
}
