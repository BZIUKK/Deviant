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
    private EventRow? eventCallSource;
    private SceneSectionDocument? eventCallDocument;
    private IReadOnlyList<Lua51StoredEventCallMatch> eventCallMatches=[];
    private sealed record EventCallRow(Lua51StoredEventCallMatch Value)
    {public string Label=>$"{Value.Call.LiteralString} | arg[{Value.Call.ReceiverParameter}] (unbound) @ {Value.Call.Words.Offset} | {(Value.Target is null?"No unique same-frame match":"Stored event match")}";}
    private const int ComponentEventPageSize=64;
    private IReadOnlyList<SceneEventNodeLink> componentEventLinks=[];
    private int componentEventOffset;
    private sealed record ComponentEventLinkRow(SceneEventNodeLink Value)
    {
        public string Label=>$"{Value.Row.Event.Name}  ->  {Value.Target.Reference.Type}/{Value.Target.Reference.Id} (FX {Value.Row.Frame.NativeId})";
    }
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
            RefreshComponentEventLinks();
            SceneEventStatus.Text=$"{value.Events.Count} stored events in {value.Frames.Count} exact FX_EVNT v3 frames. {value.Diagnostics.Count} unqualified frames/findings. Event origin is nonspatial; select a target to navigate. Bytecode is not executed."+(value.Diagnostics.Count>0?"\n"+string.Join("\n",value.Diagnostics.Take(4)):"");
        }
        catch(OperationCanceledException){SceneEventStatus.Text="Scene event read cancelled.";}
        catch(Exception error){SceneEventStatus.Text=$"Scene events unavailable: {error.Message}";}
        finally{sceneEventsActive=false;UpdateEventButtons();UpdateLoadingProgress();RefreshComponentEventLinks();}
    }
    private async Task CancelSceneEventsAsync(){eventCancellation?.Cancel();try{await eventTask;}catch(OperationCanceledException){}}
    private void ClearSceneEvents()
    {
        ClearEventTargetOrigins();ClearEventCallMatches();eventCancellation?.Cancel();eventDocument=null;eventInspection=null;RefreshComponentEventLinks();if(SceneEventRows is null)return;
        SceneEventRows.ItemsSource=null;SceneEventTargets.ItemsSource=null;SceneEventDetails.Text=eventDetailsBase="";SceneEventStatus.Text="Load a scene to inspect its stored events.";UpdateEventButtons();
    }
    private void UpdateEventButtons()
    {
        if(ReadSceneEventsButton is null||OpenEventTargetButton is null)return;
        if(InspectEventBytecodeButton is not null)InspectEventBytecodeButton.IsEnabled=!sceneEventsActive&&SceneEventRows.SelectedItem is EventRow&&ReferenceEquals(section?.Result.Value,eventDocument);
        ReadSceneEventsButton.IsEnabled=section?.Result.Value is not null&&!sceneEventsActive&&eventInspection is null;
        CancelSceneEventsButton.IsEnabled=sceneEventsActive;OpenEventTargetButton.IsEnabled=SceneEventTargets.SelectedItem is EventTargetRow row&&CanOpenEventTarget(row.Value); RefreshEventTargetOrigins();
        UpdateComponentEventButtons();UpdateEventCallButton();
    }
    private bool ComponentEventsCurrent()=>componentNode is not null&&componentSource is not null&&
        ReferenceEquals(section?.Result.Value,componentSource)&&componentSource.Revision==session?.Revision;
    private bool ComponentEventIndexCurrent()=>ComponentEventsCurrent()&&eventInspection is not null&&
        ReferenceEquals(eventDocument,componentSource)&&eventInspection.Revision==componentSource!.Revision&&
        eventInspection.Container==componentSource.SourceContainer;
    private void ClearComponentEventLinks()
    {
        componentEventLinks=[];componentEventOffset=0;
        if(ComponentEventRows is null)return;
        ComponentEventRows.ItemsSource=null;ComponentEventRange.Text="";
        ComponentEventStatus.Text="Select an exact scene node.";
        UpdateComponentEventButtons();
    }
    private void RefreshComponentEventLinks()
    {
        if(ComponentEventRows is null)return;
        componentEventLinks=[];componentEventOffset=0;ComponentEventRows.ItemsSource=null;ComponentEventRange.Text="";
        if(!ComponentEventsCurrent())ComponentEventStatus.Text="Select an exact scene node.";
        else if(!ComponentEventIndexCurrent())ComponentEventStatus.Text=sceneEventsActive?
            "Reading stored events.": "Read this scene's stored events to see exact references to the selected object.";
        else
        {
            if(eventInspection!.NodeReferences.TryGetValue(componentNode!,out var links))componentEventLinks=links;
            ComponentEventStatus.Text=componentEventLinks.Count==0?
                "No exact stored event references to this node in qualified frames.":
                $"{componentEventLinks.Count:N0} exact stored event reference(s) to this node.";
            if(eventInspection.Diagnostics.Count>0)ComponentEventStatus.Text+=$" {eventInspection.Diagnostics.Count:N0} unqualified findings.";
            ShowComponentEventPage();
        }
        UpdateComponentEventButtons();
    }
    private void ShowComponentEventPage()
    {
        if(ComponentEventRows is null)return;
        ComponentEventRows.ItemsSource=componentEventLinks.Skip(componentEventOffset).Take(ComponentEventPageSize)
            .Select(link=>new ComponentEventLinkRow(link)).ToArray();
        ComponentEventRows.SelectedIndex=-1;
        ComponentEventRange.Text=componentEventLinks.Count==0?"":$"{componentEventOffset+1:N0}-{Math.Min(componentEventOffset+ComponentEventPageSize,componentEventLinks.Count):N0} / {componentEventLinks.Count:N0}";
        UpdateComponentEventButtons();
    }
    private bool CanOpenComponentEvent(SceneEventNodeLink link)=>ComponentEventIndexCurrent()&&!sceneEventsActive&&
        link.Target.Node==componentNode&&CanOpenEventTarget(link.Target)&&
        componentEventLinks.Any(candidate=>ReferenceEquals(candidate,link));
    private void UpdateComponentEventButtons()
    {
        if(ReadComponentEventsButton is null||OpenComponentEventButton is null)return;
        ReadComponentEventsButton.IsEnabled=ComponentEventsCurrent()&&!sceneEventsActive&&!ComponentEventIndexCurrent();
        CancelComponentEventsButton.IsEnabled=sceneEventsActive;
        ComponentEventPrevious.IsEnabled=ComponentEventIndexCurrent()&&componentEventOffset>0;
        ComponentEventNext.IsEnabled=ComponentEventIndexCurrent()&&componentEventOffset+ComponentEventPageSize<componentEventLinks.Count;
        OpenComponentEventButton.IsEnabled=ComponentEventRows.SelectedItem is ComponentEventLinkRow row&&CanOpenComponentEvent(row.Value);
    }
    private async void ReadComponentEvents_Click(object sender,RoutedEventArgs e)=>await ReadSceneEventsAsync();
    private void ComponentEventPrevious_Click(object sender,RoutedEventArgs e){if(ComponentEventPrevious.IsEnabled){componentEventOffset=Math.Max(0,componentEventOffset-ComponentEventPageSize);ShowComponentEventPage();}}
    private void ComponentEventNext_Click(object sender,RoutedEventArgs e){if(ComponentEventNext.IsEnabled){componentEventOffset+=ComponentEventPageSize;ShowComponentEventPage();}}
    private void ComponentEventSelection_Changed(object sender,SelectionChangedEventArgs e)=>UpdateComponentEventButtons();
    private void OpenComponentEvent_Click(object sender,RoutedEventArgs e)
    {
        if(ComponentEventRows.SelectedItem is not ComponentEventLinkRow row||!CanOpenComponentEvent(row.Value))return;
        var eventRow=SceneEventRows.Items.Cast<EventRow>().SingleOrDefault(item=>ReferenceEquals(item.Value,row.Value.Row));
        if(eventRow is null)return;
        SceneInspectorTabs.SelectedItem=SceneEventsTab;
        SceneEventRows.SelectedItem=eventRow;SceneEventRows.ScrollIntoView(eventRow);
        var targetRow=SceneEventTargets.Items.Cast<EventTargetRow>().SingleOrDefault(item=>ReferenceEquals(item.Value,row.Value.Target));
        if(targetRow is not null){SceneEventTargets.SelectedItem=targetRow;SceneEventTargets.ScrollIntoView(targetRow);}
    }
    private bool CanOpenEventTarget(SceneEventTarget target)=>target.Node is {} node&&target.NodeResolution.Status==ReferenceStatus.Unique&&eventDocument is not null&&ReferenceEquals(section?.Result.Value,eventDocument)&&eventDocument.Revision==session?.Revision&&eventDocument.Hierarchy.Nodes.Any(n=>n.Identity==node);
    private async void ReadSceneEvents_Click(object sender,RoutedEventArgs e)=>await ReadSceneEventsAsync();
    private void CancelSceneEvents_Click(object sender,RoutedEventArgs e)=>eventCancellation?.Cancel();
    private void SceneEventSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(SceneEventDetails is null)return;ClearEventCallMatches();SceneEventTargets.ItemsSource=null;SceneEventDetails.Text=eventDetailsBase="";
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
    private void ClearEventCallMatches()
    {
        eventCallSource=null;eventCallDocument=null;eventCallMatches=[];
        if(EventCallPanel is null)return;
        EventCallRows.ItemsSource=null;EventCallStatus.Text="";OpenEventCallMatchButton.IsEnabled=false;EventCallPanel.Visibility=Visibility.Collapsed;
    }
    private bool CurrentEventCalls()=>!sceneEventsActive&&eventCallSource is {} row&&eventCallDocument is {} doc&&
        ReferenceEquals(SceneEventRows.SelectedItem,row)&&ReferenceEquals(section?.Result.Value,doc)&&ReferenceEquals(eventDocument,doc)&&
        doc.Revision==session?.Revision&&eventInspection is {} current&&current.Revision==doc.Revision&&current.Container==doc.SourceContainer&&
        current.Events.Any(e=>ReferenceEquals(e,row.Value));
    private EventRow? ExactEventCallTarget(EventCallRow row)
    {
        if(!CurrentEventCalls()||row.Value.Target is not {} target||!eventCallMatches.Any(x=>ReferenceEquals(x,row.Value)))return null;
        var matching=SceneEventRows.Items.Cast<EventRow>().Where(r=>ReferenceEquals(r.Value.Frame,eventCallSource!.Value.Frame)&&ReferenceEquals(r.Value.Event,target)).Take(2).ToArray();
        return matching is [var exact]?exact:null;
    }
    private void UpdateEventCallButton(){if(OpenEventCallMatchButton is not null)OpenEventCallMatchButton.IsEnabled=EventCallRows.SelectedItem is EventCallRow row&&ExactEventCallTarget(row) is not null;}
    private void EventCallSelection_Changed(object sender,SelectionChangedEventArgs e)=>UpdateEventCallButton();
    private void OpenEventCallMatch_Click(object sender,RoutedEventArgs e)
    {
        if(EventCallRows.SelectedItem is EventCallRow row&&ExactEventCallTarget(row) is {} target)
        {SceneEventRows.SelectedItem=target;SceneEventRows.ScrollIntoView(target);}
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
        ClearEventCallMatches();sceneEventsActive=true;UpdateEventButtons();UpdateLoadingProgress();
        try
        {
            var selected=await Task.Run(()=>Lua51EventChunkReader.ReadSelectedEvent(row.Value.Frame,row.Value.Event,own.Token),own.Token);own.Token.ThrowIfCancellationRequested();
            var chunk=selected.Chunk;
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
            eventCallSource=row;eventCallDocument=doc;eventCallMatches=selected.Calls;
            EventCallPanel.Visibility=Visibility.Visible;
            EventCallStatus.Text=!selected.SourceBound?"No exact event-function binding; stored call matches unavailable.":selected.Calls.Count==0?"No qualified literal InvokeFXEventNow call patterns.":
                $"{selected.Calls.Count:N0} stored literal call pattern(s), {selected.Calls.Count(c=>c.Target is not null):N0} exact same-frame name/binding matches.";
            if(selected.Truncated)EventCallStatus.Text+=" Display limit reached; additional patterns not listed.";
            EventCallRows.ItemsSource=selected.Calls.Select(c=>new EventCallRow(c)).ToArray();
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(ReferenceEquals(SceneEventRows.SelectedItem,row)&&ReferenceEquals(section?.Result.Value,doc))SceneEventDetails.Text=eventDetailsBase+"\n\nBytecode unavailable (opaque preserved): "+error.Message;}
        finally{sceneEventsActive=false;UpdateEventButtons();UpdateLoadingProgress();}
    }
}
