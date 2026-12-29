using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class GameplayAnimationGraphView
{
    private Func<AssignedGameplayClipRequest,bool,CancellationToken,Task>? assignedClipProvider;
    private CancellationTokenSource? assignedActionCancellation;
    private bool updatingActionModel;
    private readonly Dictionary<(ResourceIdentity Catalog,ResourceIdentity Rig,ResourceIdentity Clip),string> unsupportedActions=[];
    public Func<AssignedGameplayClipRequest,bool,CancellationToken,Task>? AssignedClipProvider
    {
        get=>assignedClipProvider;
        set { if(ReferenceEquals(assignedClipProvider,value))return;CancelAssignedAction();assignedClipProvider=value;RefreshAssignedActionState(); }
    }
    public bool IsAssignedActionRunning=>assignedActionCancellation is not null;
    public string AssignedClipStatus => ClipActionStatus.Text;
    public AssignedGameplayClipRequest? CurrentAssignedClipRequest => BuildAssignedRequest(out _);
    private void ClearAssignedActionChoices()
    {
        CancelAssignedAction();unsupportedActions.Clear();
        if(ClipActionModel is null)return;
        updatingActionModel=true;
        try {ClipActionModel.ItemsSource=Array.Empty<GameplayAssignedModel>();ClipActionModel.SelectedIndex=-1;}
        finally {updatingActionModel=false;}
        RefreshAssignedActionState();
    }
    private void RefreshAssignedActionChoices()
    {
        if(ClipActionModel is null)return;
        CancelAssignedAction();
        var previous=ClipActionModel.SelectedItem as GameplayAssignedModel;
        var choices=GraphRows.SelectedItem is Row row&&GetRowGraph(row) is {} graph
            ? FilteredAssignments.Where(a=>a.Graph==graph.Source&&
                string.Equals(a.GraphSha256,graph.GraphSha256,StringComparison.OrdinalIgnoreCase)).DistinctBy(a=>(a.Catalog,a.SourceRig,a.Database)).ToArray()
            : [];
        var explicitFilter=AssignmentModels.SelectedItems.Cast<AssignmentModelChoice>().ToArray();
        var selected=previous is not null?choices.SingleOrDefault(a=>a.Catalog==previous.Catalog&&a.SourceRig==previous.SourceRig&&a.Database==previous.Database):null;
        if(selected is null&&explicitFilter.Length==1)
            selected=choices.Where(a=>a.Catalog==explicitFilter[0].Catalog&&a.SourceRig==explicitFilter[0].Identity).Take(2).ToArray() is {Length:1} explicitMatches?explicitMatches[0]:null;
        if(selected is null&&choices.Length==1)selected=choices[0];
        updatingActionModel=true;
        try {ClipActionModel.ItemsSource=choices;ClipActionModel.SelectedItem=selected;}
        finally {updatingActionModel=false;}
        RefreshAssignedActionState();
    }
    private AssignedGameplayClipRequest? BuildAssignedRequest(out string reason)
    {
        reason="Choose an animation.";
        // Bulk list contains exact named/member identities but defers timing. The
        // existing provider revalidates the exact graph row and full timing before loading.
        if(GraphRows.SelectedItem is not Row row||GetRowGraph(row) is not {} graph||!rows.Any(r=>ReferenceEquals(r,row)))return null;
        if((!bulkMode&&!AssignedGameplayClipRequest.CanAttemptPlayback(row.Evidence))||row.Evidence.ClipIdentity is not {} clip||row.Evidence.Selector is not {ExactMemberPath:not null} selector)
        {reason="This clip has missing, ambiguous or unsupported timing/track evidence.";return null;}
        if(ClipActionModel.ItemsSource is not GameplayAssignedModel[] choices||choices.Length==0)
        {reason="No verified source model is associated with this animation. Try another animation, or use the Characters compatibility preview.";return null;}
        if(ClipActionModel.SelectedItem is not GameplayAssignedModel selected||!choices.Any(a=>ReferenceEquals(a,selected)))
        {reason="Choose the model to use for this animation.";return null;}
        if(unsupportedActions.TryGetValue((selected.Catalog,selected.SourceRig,clip),out var failure))
        {reason=failure;return null;}
        reason="The selected model and animation are checked before preview or export.";
        return new(graph.Revision,selected,row.Evidence.Label.GraphRowIndex,row.Evidence.Label.StoredName,clip,selector);
    }
    private void RefreshAssignedActionState(string? overrideStatus=null)
    {
        if(PreviewAssignedClip is null||ClipActionStatus is null)return;
        var request=BuildAssignedRequest(out var reason);
        bool running=assignedActionCancellation is not null;
        PreviewAssignedClip.IsEnabled=ExportAssignedClip.IsEnabled=!running&&assignedClipProvider is not null&&request is not null;
        CancelAssignedClip.IsEnabled=running;
        if(overrideStatus is not null)ClipActionStatus.Text=overrideStatus;
        else if(running)ClipActionStatus.Text="Preparing the exact selected clip and source model.";
        else ClipActionStatus.Text=request is not null&&assignedClipProvider is null?"Preview/export requires an open workspace.":reason;
    }
    private void ClipActionModelChanged(object sender,SelectionChangedEventArgs e)
    {if(updatingActionModel)return;CancelAssignedAction();RefreshAssignedActionState();}
    internal void CancelAssignedAction()
    {assignedActionCancellation?.Cancel();}
    private void CancelAssignedClip_Click(object sender,RoutedEventArgs e)
    {CancelAssignedAction();RefreshAssignedActionState("Cancelling selected clip operation.");}
    private async void PreviewAssignedClip_Click(object sender,RoutedEventArgs e)=>await RunAssignedClipAsync(false);
    private async void ExportAssignedClip_Click(object sender,RoutedEventArgs e)=>await RunAssignedClipAsync(true);
    public Task RunAssignedClipAsync(bool export,CancellationToken token=default)
    {
        var task=RunAssignedClipCoreAsync(export,token);
        activeReads.Add(task);_=ObserveAssignedActionAsync(task);return task;
    }
    private async Task ObserveAssignedActionAsync(Task task)
    {try{await task;}finally{activeReads.Remove(task);}}
    private async Task RunAssignedClipCoreAsync(bool export,CancellationToken token)
    {
        if(assignedActionCancellation is not null||assignedClipProvider is not {} provider||BuildAssignedRequest(out _) is not {} request)return;
        var own=CancellationTokenSource.CreateLinkedTokenSource(token);
        assignedActionCancellation=own;RefreshAssignedActionState(export?"Preparing selected animated FBX.":"Preparing selected clip preview.");
        string status;
        try
        {
            await provider(request,export,own.Token);own.Token.ThrowIfCancellationRequested();
            status=export?"Animated FBX export complete.":"Selected named clip opened in Characters.";
        }
        catch(OperationCanceledException){status="Selected clip operation cancelled.";}
        catch(Exception error)
        {
            status=error.Message;
            if(!own.IsCancellationRequested&&status.Contains("unsupported",StringComparison.OrdinalIgnoreCase))
                unsupportedActions[(request.Model.Catalog,request.Model.SourceRig,request.Clip)]=status;
        }
        finally
        {
            if(ReferenceEquals(assignedActionCancellation,own))assignedActionCancellation=null;
            own.Dispose();
        }
        // Never publish status from an old row or model into a new selection.
        var current=BuildAssignedRequest(out var reason);
        RefreshAssignedActionState(current is not null&&current==request?status:reason);
    }
}
