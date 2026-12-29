using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;
public partial class AudioWindow
{
    private Task OpenAuthoredCinematicClipAsync(AuthoredCinematicClipRequest request,bool export,CancellationToken token)=>
        TrackLibraryTask(OpenAuthoredCinematicClipCoreAsync(request,export,token));
    private async Task OpenAuthoredCinematicClipCoreAsync(AuthoredCinematicClipRequest request,bool export,CancellationToken token)
    {
        var owner=session??throw new InvalidOperationException("Open a workspace first.");
        if(!IsWorkspaceValidated||currentView!="animation"||characterCatalogProviderConfigured)throw new InvalidOperationException("The authored cinematic source workspace is unavailable.");
        var budget=renderMemoryBudget??throw new InvalidOperationException("The asset session is unavailable.");
        var navigation=BeginNavigation();using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,navigation.Token);token=linked.Token;
        Verify("animation");var segment=await Task.Run(()=>request.RevalidateAsync(owner.Snapshot,budget,token),token);Verify("animation");
        // Validate actual direct ANIMDATA and stream before requesting geometry. Authored key match alone is not an authorization.
        CompatibleArchiveClipSelector selector;
        using(var inline=await Task.Run(()=>NativeInlineAnimationClipSession.OpenAsync(owner.Snapshot,request.Clip,request.Action.RawClip.Id,budget,token:token),token))
            selector=request.Selector with{InlineSha256=inline.Extent.PayloadSha256};
        Verify("animation");
        var catalog=EnsureProductionCharacters(owner);
        using(var discovered=await Task.Run(()=>catalog.DiscoverModelsForCatalogAsync(request.Catalog,token:token),token))
        {
            Verify("animation");
            var match=discovered.Models.Where(m=>m.Descriptor.Identity==request.SourceRig).Take(2).ToArray();
            if(match.Length!=1||!match[0].Bindings.Any(b=>b.CatalogIdentity==request.Catalog&&b.SelectedIdentity==request.SourceRig&&b.Diagnostic is null))
                throw new InvalidOperationException("Exact authored source model cannot be loaded.");
        }
        try
        {
        charactersView.SetSearchQuery("",notify:false);
        await ShowCharactersCoreAsync(token,navigation,requestedIdentity:request.SourceRig);
        Verify("characters");charactersView.SelectExactAssignedSource(request.SourceRig);
        await Task.WhenAll(characterBindingTasks.ToArray()).WaitAsync(token);Verify("characters");
        charactersView.SelectExactAssignedModelContext(request.Catalog,request.SourceRig);
        var model=charactersView.SelectedDescriptor??throw new InvalidOperationException("Exact authored model unavailable.");
        var binding=charactersView.ModelBinding??throw new InvalidOperationException("Exact authored model details unavailable.");
        var detail=charactersView.SelectedModelLod??throw new InvalidOperationException("Exact authored model detail unavailable.");
        VerifyCharacterPoseSelection(owner,navigation.Generation,model,binding,detail,token);
            Exception? previewFailure=null;
            await charactersView.PreviewAssignedClipAsync(async (selected,ct)=>{
                if(!ReferenceEquals(selected,model))throw new OperationCanceledException(ct);
                try{await LoadExactCompatibleClipAsync(model,binding,detail,selector,null,ct,request,segment);}catch(Exception error){previewFailure=error;throw;}
            },token);
            Verify("characters");VerifyCharacterPoseSelection(owner,navigation.Generation,model,binding,detail,token);
            if(!HasCompatibleClipSelection(model,binding,detail)||!ReferenceEquals(compatibleClipSelection?.Authored,request))
                throw new InvalidOperationException(previewFailure?.Message??charactersView.AssignedPreviewStatus??"The authored preview did not qualify.");
            modelView.SelectAnimationTab();if(!export)return;
            await charactersView.ExportAssignedClipAsync(token);Verify("characters");
            if(charactersView.AssignedExportStatus=="Export cancelled.")throw new OperationCanceledException(token);
            if(charactersView.AssignedExportStatus!="Export complete.")throw new InvalidOperationException(charactersView.LastExportFailure??charactersView.AssignedExportStatus??"Animated FBX export did not qualify.");
        }
        catch(Exception error)when(error is not OperationCanceledException)
        {
            if(navigationGeneration==navigation.Generation&&ReferenceEquals(owner,session)&&currentView=="characters")
                charactersView.SetStatus("Authored clip operation unavailable: "+error.Message);
            throw;
        }
        void Verify(string view){token.ThrowIfCancellationRequested();if(!IsWorkspaceValidated||!ReferenceEquals(owner,session)||navigationGeneration!=navigation.Generation||currentView!=view)throw new OperationCanceledException(token);}
    }
}
