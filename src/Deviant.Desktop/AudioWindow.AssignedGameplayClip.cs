using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public partial class AudioWindow
{
    private Task OpenAssignedGameplayClipAsync(AssignedGameplayClipRequest request,bool export,CancellationToken token)=>
        TrackLibraryTask(OpenAssignedGameplayClipCoreAsync(request,export,token));

    private async Task OpenAssignedGameplayClipCoreAsync(AssignedGameplayClipRequest request,bool export,CancellationToken token)
    {
        var owner=session??throw new InvalidOperationException("Open a workspace first.");
        if(!IsWorkspaceValidated||currentView!="animation"||characterCatalogProviderConfigured)
            throw new InvalidOperationException("The named clip source workspace is unavailable.");
        var budget=renderMemoryBudget??throw new InvalidOperationException("The asset session is unavailable.");
        var navigation=BeginNavigation();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,navigation.Token);
        token=linked.Token;
        Verify("animation");
        var exact=await Task.Run(()=>request.RevalidateAsync(owner.Snapshot,budget,token),token);
        Verify("animation");
        // Read only the exact observed source catalog before the model browser queries its cached exact identity.
        var catalog=EnsureProductionCharacters(owner);
        using(var discovered=await Task.Run(()=>catalog.DiscoverModelsForCatalogAsync(exact.Model.Catalog,token:token),token))
        {
            Verify("animation");
            var match=discovered.Models.Where(m=>m.Descriptor.Identity==exact.Model.SourceRig).Take(2).ToArray();
            if(match.Length!=1||!match[0].Bindings.Any(b=>b.CatalogIdentity==exact.Model.Catalog&&
                b.SelectedIdentity==exact.Model.SourceRig&&b.Diagnostic is null))
                throw new InvalidOperationException("The exact assigned source model cannot be loaded.");
        }
        charactersView.SetSearchQuery("",notify:false);
        await ShowCharactersCoreAsync(token,navigation,requestedIdentity:exact.Model.SourceRig);
        Verify("characters");
        charactersView.SelectExactAssignedSource(exact.Model.SourceRig);
        await Task.WhenAll(characterBindingTasks.ToArray()).WaitAsync(token);
        Verify("characters");
        charactersView.SelectExactAssignedModelContext(exact.Model.Catalog,exact.Model.SourceRig);
        var model=charactersView.SelectedDescriptor??throw new InvalidOperationException("The exact assigned model is unavailable.");
        var binding=charactersView.ModelBinding??throw new InvalidOperationException("The exact assigned model details are unavailable.");
        var detail=charactersView.SelectedModelLod??throw new InvalidOperationException("The exact assigned model detail is unavailable.");
        VerifyCharacterPoseSelection(owner,navigation.Generation,model,binding,detail,token);
        await charactersView.PreviewAssignedClipAsync((selected,ct)=>{
            if(!ReferenceEquals(selected,model))throw new OperationCanceledException(ct);
            return LoadExactCompatibleClipAsync(model,binding,detail,exact.Selector,exact,ct);
        },token);
        Verify("characters");
        VerifyCharacterPoseSelection(owner,navigation.Generation,model,binding,detail,token);
        if(!HasCompatibleClipSelection(model,binding,detail)||compatibleClipSelection?.Assignment!=exact)
        {
            if(string.IsNullOrWhiteSpace(charactersView.AssignedPreviewStatus))throw new OperationCanceledException(token);
            throw new InvalidOperationException(charactersView.AssignedPreviewStatus);
        }
        modelView.SelectAnimationTab();
        if(!export)return;
        await charactersView.ExportAssignedClipAsync(token);
        Verify("characters");
        if(charactersView.AssignedExportStatus=="Export cancelled.")throw new OperationCanceledException(token);
        if(charactersView.AssignedExportStatus!="Export complete.")throw new InvalidOperationException(
            "Animated FBX export failed or the exact selection changed. See Characters > Advanced for details.");

        void Verify(string view)
        {
            token.ThrowIfCancellationRequested();
            if(!IsWorkspaceValidated||!ReferenceEquals(owner,session)||navigationGeneration!=navigation.Generation||currentView!=view)
                throw new OperationCanceledException(token);
        }
    }
}
