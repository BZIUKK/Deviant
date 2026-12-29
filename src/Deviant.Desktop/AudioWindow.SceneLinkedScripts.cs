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
}
