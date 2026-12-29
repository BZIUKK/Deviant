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
    private string eventDetailsBase="";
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
        SceneEventRows.ItemsSource=null;SceneEventTargets.ItemsSource=null;SceneEventDetails.Text=eventDetailsBase="";SceneEventStatus.Text="Load a scene to inspect its stored events.";UpdateEventButtons();
    }
    private void UpdateEventButtons()
    {
        if(ReadSceneEventsButton is null||OpenEventTargetButton is null)return;
        if(InspectEventBytecodeButton is not null)InspectEventBytecodeButton.IsEnabled=!sceneEventsActive&&SceneEventRows.SelectedItem is EventRow&&ReferenceEquals(section?.Result.Value,eventDocument);
        ReadSceneEventsButton.IsEnabled=section?.Result.Value is not null&&!sceneEventsActive&&eventInspection is null;
        CancelSceneEventsButton.IsEnabled=sceneEventsActive;OpenEventTargetButton.IsEnabled=SceneEventTargets.SelectedItem is EventTargetRow row&&CanOpenEventTarget(row.Value);
    }
    private bool CanOpenEventTarget(SceneEventTarget target)=>target.Node is {} node&&target.NodeResolution.Status==ReferenceStatus.Unique&&eventDocument is not null&&ReferenceEquals(section?.Result.Value,eventDocument)&&eventDocument.Revision==session?.Revision&&eventDocument.Hierarchy.Nodes.Any(n=>n.Identity==node);
    private async void ReadSceneEvents_Click(object sender,RoutedEventArgs e)=>await ReadSceneEventsAsync();
    private void CancelSceneEvents_Click(object sender,RoutedEventArgs e)=>eventCancellation?.Cancel();
    private void SceneEventSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(SceneEventDetails is null)return;SceneEventTargets.ItemsSource=null;SceneEventDetails.Text=eventDetailsBase="";
        if(SceneEventRows.SelectedItem is EventRow row&&ReferenceEquals(section?.Result.Value,eventDocument))
        {
            var f=row.Value.Frame;var ev=row.Value.Event;
            SceneEventDetails.Text=eventDetailsBase=$"{f.Name} · FX_EVNT v3 · {f.Identity.Key}\n{ev.Name} @ {ev.NameExtent.Offset}+{ev.NameExtent.Length}; flags 0x{ev.Flag1:X2}/0x{ev.Flag2:X2} (raw)\nPayload {f.PayloadExtent.Offset}+{f.PayloadExtent.Length}; SHA-256 {f.PayloadSha256}\nEmbedded {f.EmbeddedChunkKind}, {f.EmbeddedChunkExtent.Offset}+{f.EmbeddedChunkExtent.Length}; SHA-256 {f.EmbeddedChunkSha256}\nSecondary opaque lists: {ev.SecondaryLists.Count}; trailing unknown bytes {f.UnknownExtent.Offset}+{f.UnknownExtent.Length}\nStored references only; no script activation or spatial event origin inferred.";
            SceneEventTargets.ItemsSource=row.Value.Targets.Select(t=>new EventTargetRow(t)).ToArray();
        }
        UpdateEventButtons();
    }
    private void SceneEventTarget_Changed(object sender,SelectionChangedEventArgs e){if(OpenEventTargetButton is not null)UpdateEventButtons();}
    private void OpenEventTarget_Click(object sender,RoutedEventArgs e)
    {
        if(SceneEventTargets.SelectedItem is EventTargetRow row&&CanOpenEventTarget(row.Value)&&row.Value.Node is {} node&&section is {} current)TrySelectIdentity(current,node);
    }
    private async void InspectEventBytecode_Click(object sender,RoutedEventArgs e)=>await InspectSelectedEventBytecodeAsync();
    public async Task InspectSelectedEventBytecodeAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||!eventTask.IsCompleted||SceneEventRows.SelectedItem is not EventRow row||eventDocument is not {} doc||!ReferenceEquals(section?.Result.Value,doc)||doc.Revision!=session?.Revision)return;
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);eventCancellation=own;
        eventTask=InspectEventBytecodeCoreAsync(row,doc,own);
        try{await eventTask;}finally{if(ReferenceEquals(eventCancellation,own))eventCancellation=null;eventTask=Task.CompletedTask;}
    }
    private async Task InspectEventBytecodeCoreAsync(EventRow row,SceneSectionDocument doc,CancellationTokenSource own)
    {
        sceneEventsActive=true;UpdateEventButtons();UpdateLoadingProgress();
        try
        {
            var chunk=await Task.Run(()=>Lua51EventChunkReader.Read(row.Value.Frame,own.Token),own.Token);own.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(section?.Result.Value,doc)||!ReferenceEquals(SceneEventRows.SelectedItem,row))return;
            var binding=chunk.Bindings.SingleOrDefault(b=>ReferenceEquals(b.Event,row.Value.Event));var b= new System.Text.StringBuilder(eventDetailsBase);
            b.AppendLine().AppendLine().AppendLine("Read-only LuaQ metadata (no execution or source reconstruction)");
            b.AppendLine($"Root: {chunk.Root.Source.Text}; direct static bindings {chunk.Bindings.Count}; SHA-256 {chunk.Sha256}");
            if(binding is null){b.AppendLine("No exact event-function binding. Root prototype metadata only.");}
            var p=binding?.Prototype??chunk.Root;
            if(binding is not null)b.AppendLine($"Binding: {binding.Table}[{binding.Name}] -> prototype {p.Path}; words @ {binding.BindingWords.Offset}+{binding.BindingWords.Length}");
            b.AppendLine($"Prototype {p.Path}; lines {p.FirstLine}–{p.LastLine}; params {p.Parameters}, upvalues {p.Upvalues}; {p.Words.Count} words");
            static string Preview(string? value)=>value is null?"<unqualified>":value.Length>100?value[..100]+"…":value;
            var calls=Lua51EventChunkReader.ReadDirectCalls(p,own.Token);if(calls.Count>0){b.AppendLine("Exact straight-line stored call patterns (receiver parameter, not native entity; first 128):");foreach(var call in calls.Take(128))b.AppendLine($"arg[{call.ReceiverParameter}] {Preview(call.Method)}({Preview(call.LiteralArgument)}) @ {call.Words.Offset}");}
            b.AppendLine("Stored constants (first 128):");int ci=0;foreach(var c in p.Constants.Take(128))b.AppendLine($"K{ci++}: {c.Type switch{0=>"nil",1=>$"boolean raw {c.RawBoolean}",3=>$"float bits 0x{c.RawNumberBits:X8}",4=>Preview(c.String?.Text),_=>"unknown"}} @ {c.Extent.Offset}");
            b.AppendLine("Debug locals (first 128):");foreach(var l in p.Locals.Take(128))b.AppendLine($"{Preview(l.Name.Text)} [{l.StartPc},{l.EndPc})");
            b.AppendLine("Stored instruction words (first 256):");foreach(var w in p.Words.Take(256))b.AppendLine($"{w.Pc:D3}: {w.Raw:X8} {w.Kind} A={w.A} B={w.B} C={w.C} Bx={w.Bx} @ {w.Extent.Offset}");
            b.AppendLine("No argument-to-native-target mapping or runtime calls inferred.");SceneEventDetails.Text=b.ToString();
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(ReferenceEquals(SceneEventRows.SelectedItem,row)&&ReferenceEquals(section?.Result.Value,doc))SceneEventDetails.Text=eventDetailsBase+"\n\nBytecode unavailable (opaque preserved): "+error.Message;}
        finally{sceneEventsActive=false;UpdateEventButtons();UpdateLoadingProgress();}
    }
}
