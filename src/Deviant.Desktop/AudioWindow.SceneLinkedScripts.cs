using Deviant.Browser;
using Deviant.Assets;
namespace Deviant.Desktop;
public partial class AudioWindow
{
    private async Task OpenSceneLinkedScriptAsync(SceneScriptGameObjectLink link,CancellationToken token)
    {
        if(!RequireWorkspaceNavigation()||session is not {} owner||link.Revision!=new SourceRevision(owner.Snapshot.IndexContentId,owner.Snapshot.PhysicalSourceStamp))return;
        var navigation=BeginNavigation();using var linked=CancellationTokenSource.CreateLinkedTokenSource(navigation.Token,token);
        SelectExplorerView("animation");await ShowAnimationAsync(linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        if(navigation.Generation!=navigationGeneration||!ReferenceEquals(owner,session)||currentView!="animation")return;
        await animationView.OpenScriptRolesAsync(link.Script,link.Revision,linked.Token);
    }
    private async Task<string?> OpenSceneLinkedCutsceneAsync(CinematicCutsceneLocator locator,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!IsWorkspaceValidated||session is not {} owner||currentView!="scenes"||locator.Revision!=new SourceRevision(owner.Snapshot.IndexContentId,owner.Snapshot.PhysicalSourceStamp)||!sceneView.IsCurrentLinkedCutscene(locator))
            return "The selected scene or archive changed. Select the cutscene again.";
        if(sceneView.CurrentRenderSnapshot is {} resident&&!sceneView.CanRetainScene(resident,requireIdle:false))
            return "Finish loading the scene before opening its animations so the scene can remain loaded.";
        if(animationLoadedRevision!=locator.Revision||animationView.LoadedRevision!=locator.Revision)
            return "Open Animations and select Find animations for this archive first, then return to the cutscene.";
        // Prepare the exact in-memory destination first; refusal does not navigate/history/reload.
        var refusal=animationView.PrepareExactCutscene(locator,token);if(refusal is not null)return refusal;
        try
        {
            token.ThrowIfCancellationRequested();
            if(!sceneView.IsCurrentLinkedCutscene(locator)){animationView.ClearLinkedCutsceneContext(locator);return "The selected scene or cutscene changed. Select it again.";}
            var navigation=BeginNavigation();using var linked=CancellationTokenSource.CreateLinkedTokenSource(navigation.Token,token);
            SelectExplorerView("animation");await ShowAnimationAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if(navigation.Generation!=navigationGeneration||!ReferenceEquals(owner,session)||currentView!="animation")throw new OperationCanceledException(linked.Token);
            return null;
        }
        catch{animationView.ClearLinkedCutsceneContext(locator);throw;}
    }
}
