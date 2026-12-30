using System.Threading;
namespace Deviant.Desktop;

public partial class AudioWindow
{
    private readonly FlowchartView flowchartView=new();
    public async Task ShowFlowchartsAsync(CancellationToken token=default)
    {
        if(!RequireWorkspaceNavigation()||session is not { } current)return;
        flowchartView.PrepareSource(current.Snapshot);ShowBrowse("flowcharts");
        await flowchartView.LoadAsync(current.Snapshot,()=>stringsView.CurrentSession,token);
        RefreshActivity();
    }
}
