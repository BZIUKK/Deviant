using Deviant.Browser;
namespace Deviant.Desktop;

public partial class AudioWindow
{
    private readonly FlowchartView flowchartView=new();
    public async Task ShowFlowchartsAsync(CancellationToken token=default)
    {
        if(!RequireWorkspaceNavigation()||session is not { } current)return;
        flowchartView.PrepareSource(current.Snapshot);ShowBrowse("flowcharts");
        await flowchartView.LoadAsync(current.Snapshot,()=>stringsView.CurrentSession,
            ct=>LoadFlowchartLocalizationAsync(current,ct),stringsView.CancelActivity,token);
        RefreshActivity();
    }
    private async Task<LocalizationSession?> LoadFlowchartLocalizationAsync(AudioExplorerSession owner,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(session,owner)||closingInProgress)return null;
        // This is called only by the explicit Load localized labels action. Reuse the
        // existing Strings owner rather than silently opening a second store/session.
        if(!ReferenceEquals(stringsView.CurrentSession?.Snapshot,owner.Snapshot))
            await stringsView.LoadAsync(owner.Snapshot,cache.Location,token);
        else await stringsView.RetryIndexingAsync(token);
        token.ThrowIfCancellationRequested();
        return ReferenceEquals(session,owner)&&ReferenceEquals(stringsView.CurrentSession?.Snapshot,owner.Snapshot)
            ?stringsView.CurrentSession:null;
    }
}
