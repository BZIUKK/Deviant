using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Formats.Scenes;
namespace Deviant.Desktop;
public partial class SceneView
{
    private SceneEventInspection? eventInspection;
    private SceneSectionDocument? eventDocument;
    private CancellationTokenSource? eventCancellation;
    private Task eventTask=Task.CompletedTask;
    private bool sceneEventsActive;
    public SceneEventInspection? CurrentEvents=>eventInspection;
    private sealed record EventRow(SceneEventInspectionRow Value){public string Label=>$"{Value.Event.Name} · {Value.Targets.Count} refs · {Value.Frame.NativeId}";}
    private sealed record EventTargetRow(SceneEventTarget Value){public string Label=>$"{Value.Reference.Type}/{Value.Reference.Id}: {Value.Resolution.Status}; NODE {Value.NodeResolution.Status}";}
    public async Task ReadSceneEventsAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||section?.Result.Value is not {} doc||doc.Revision!=session?.Revision)return;
        if(!eventTask.IsCompleted){await eventTask;return;}
        if(ReferenceEquals(doc,eventDocument)&&eventInspection is not null)return;
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);eventCancellation=own;
        eventTask=ReadCoreAsync(doc,own);try{await eventTask;}finally{if(ReferenceEquals(eventCancellation,own))eventCancellation=null;eventTask=Task.CompletedTask;}
    }
    private async Task ReadCoreAsync(SceneSectionDocument doc,CancellationTokenSource own)
    {
        sceneEventsActive=true;UpdateEventButtons();UpdateLoadingProgress();SceneEventStatus.Text="Reading local scene events…";
        try
        {
            var value=await Task.Run(()=>SceneEventInspector.Read(doc,own.Token),own.Token);own.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(section?.Result.Value,doc)||doc.Revision!=session?.Revision)return;
            eventInspection=value;eventDocument=doc;SceneEventRows.ItemsSource=value.Events.Select(e=>new EventRow(e)).ToArray();
            SceneEventStatus.Text=$"{value.Events.Count} stored events in {value.Frames.Count} exact FX_EVNT v3 frames. {value.Diagnostics.Count} unqualified frames/findings. Event origin is nonspatial; select a target to navigate. Bytecode is not executed."+(value.Diagnostics.Count>0?"\n"+string.Join("\n",value.Diagnostics.Take(4)):"");
        }
        catch(OperationCanceledException){SceneEventStatus.Text="Scene event read cancelled.";}
        catch(Exception error){SceneEventStatus.Text=$"Scene events unavailable: {error.Message}";}
        finally{sceneEventsActive=false;UpdateEventButtons();UpdateLoadingProgress();}
    }
    private async Task CancelSceneEventsAsync(){eventCancellation?.Cancel();try{await eventTask;}catch(OperationCanceledException){}}
    private void ClearSceneEvents()
    {
        eventCancellation?.Cancel();eventDocument=null;eventInspection=null;if(SceneEventRows is null)return;
        SceneEventRows.ItemsSource=null;SceneEventTargets.ItemsSource=null;SceneEventDetails.Text="";SceneEventStatus.Text="Load a scene to inspect its stored events.";UpdateEventButtons();
    }
    private void UpdateEventButtons()
    {
        if(ReadSceneEventsButton is null||OpenEventTargetButton is null)return;
        ReadSceneEventsButton.IsEnabled=section?.Result.Value is not null&&!sceneEventsActive&&eventInspection is null;
        CancelSceneEventsButton.IsEnabled=sceneEventsActive;OpenEventTargetButton.IsEnabled=SceneEventTargets.SelectedItem is EventTargetRow row&&CanOpenEventTarget(row.Value);
    }
    private bool CanOpenEventTarget(SceneEventTarget target)=>target.Node is {} node&&target.NodeResolution.Status==ReferenceStatus.Unique&&eventDocument is not null&&ReferenceEquals(section?.Result.Value,eventDocument)&&eventDocument.Revision==session?.Revision&&eventDocument.Hierarchy.Nodes.Any(n=>n.Identity==node);
    private async void ReadSceneEvents_Click(object sender,RoutedEventArgs e)=>await ReadSceneEventsAsync();
    private void CancelSceneEvents_Click(object sender,RoutedEventArgs e)=>eventCancellation?.Cancel();
    private void SceneEventSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(SceneEventDetails is null)return;SceneEventTargets.ItemsSource=null;SceneEventDetails.Text="";
        if(SceneEventRows.SelectedItem is EventRow row&&ReferenceEquals(section?.Result.Value,eventDocument))
        {
            var f=row.Value.Frame;var ev=row.Value.Event;
            SceneEventDetails.Text=$"{f.Name} · FX_EVNT v3 · {f.Identity.Key}\n{ev.Name} @ {ev.NameExtent.Offset}+{ev.NameExtent.Length}; flags 0x{ev.Flag1:X2}/0x{ev.Flag2:X2} (raw)\nPayload {f.PayloadExtent.Offset}+{f.PayloadExtent.Length}; SHA-256 {f.PayloadSha256}\nEmbedded {f.EmbeddedChunkKind}, {f.EmbeddedChunkExtent.Offset}+{f.EmbeddedChunkExtent.Length}; SHA-256 {f.EmbeddedChunkSha256}\nSecondary opaque lists: {ev.SecondaryLists.Count}; trailing unknown bytes {f.UnknownExtent.Offset}+{f.UnknownExtent.Length}\nStored references only; no script activation or spatial event origin inferred.";
            SceneEventTargets.ItemsSource=row.Value.Targets.Select(t=>new EventTargetRow(t)).ToArray();
        }
        UpdateEventButtons();
    }
    private void SceneEventTarget_Changed(object sender,SelectionChangedEventArgs e){if(OpenEventTargetButton is not null)UpdateEventButtons();}
    private void OpenEventTarget_Click(object sender,RoutedEventArgs e)
    {
        if(SceneEventTargets.SelectedItem is EventTargetRow row&&CanOpenEventTarget(row.Value)&&row.Value.Node is {} node&&section is {} current)TrySelectIdentity(current,node);
    }
}
