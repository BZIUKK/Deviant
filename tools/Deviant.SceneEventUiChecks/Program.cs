using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.IO;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Desktop;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;
internal static class Program
{
    [STAThread] private static int Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>{
            SceneView? view=null;
            try
            {
                int passed=0;void Check(bool valid,string name){if(!valid)throw new InvalidOperationException(name);Console.WriteLine("PASS "+name);passed++;}
                void Reject(Action action,string name){try{action();}catch(InvalidDataException){Check(true,name);return;}catch(ArgumentException){Check(true,name);return;}throw new InvalidOperationException(name);}
                var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var token=timeout.Token;
                var cyclo=await ReadSection(snapshot,64905,token);var outside=await ReadSection(snapshot,61016,token);
                var independent=await ReadSection(snapshot,2343,token);var doc=cyclo.Result.Value!;
                var result=SceneEventInspector.Read(doc,token);var frame=result.Frames.Single(f=>f.NativeId==2638);var source=doc.Objects.Single(f=>f.Identity==frame.Identity);
                Check(frame.PayloadSha256=="a4dc24eab31feb47f53b217f9e06d897f81436cb52876880694dbf0ad87e7c36"&&frame.Events.Count==5&&frame.UnknownBytes.Length==0,"actual complete FX_EVNT frame and exact endpoint");
                Check(frame.EmbeddedChunkExtent.Offset==849774&&frame.EmbeddedChunk.Length==1751&&frame.EmbeddedChunkSha256=="08cc10c1f14337d2c39b67491621a9892748d22999607498f7f3d75fc2e66f9c","embedded LuaQ retained opaque with exact hash");
                var lua=Lua51EventChunkReader.Read(frame,token);Check(lua.Root.Source.Text=="@FXEvent"&&lua.Root.Children.Count==5&&lua.Root.Words.Count+lua.Root.Children.Sum(p=>p.Words.Count)==73&&lua.Bindings.Count==5,"actual LuaQ exact profile six prototypes 73 words five bindings");
                Check(lua.Bindings.Select(b=>b.Name).SequenceEqual(frame.Events.Select(e=>e.Name))&&lua.Bindings.Select(b=>b.Prototype.Path).SequenceEqual(new[]{"0.0","0.1","0.2","0.3","0.4"}),"actual explicit straight-line QDR.FX closure bindings");
                var off=lua.Bindings.Single(b=>b.Name=="Evt_SNOW_CAM_CYCLO_OFF").Prototype;var on=lua.Bindings.Single(b=>b.Name=="Evt_SNOW_CAM_CYCLO_ON").Prototype;
                Check(off.Words.Count==16&&on.Words.Count==10&&off.Constants.Select(c=>c.String?.Text).SequenceEqual(new[]{"SetActive","Clear"})&&off.Words.Where(w=>w.Kind=="LOADBOOL").All(w=>w.B==0)&&on.Words.Where(w=>w.Kind=="LOADBOOL").All(w=>w.B==1),"actual CYCLO stored distinct false/true instruction words and method constants");
                Check(on.Locals.Select(l=>l.Name.Text).Contains("PRT_GROUND_SMOKE_CYCLOShape")&&lua.Bindings[^1].Prototype.Constants.Select(c=>c.String?.Text).SequenceEqual(new[]{"InvokeFXEventNow","Evt_SNOW_CAM_CLASSIC_OFF","Evt_SNOW_CAM_CYCLO_ON"}),"actual stored local/event-call names, no argument-native association");
                var offCalls=Lua51EventChunkReader.ReadDirectCalls(off);var onCalls=Lua51EventChunkReader.ReadDirectCalls(on);Check(offCalls.Count==6&&offCalls.Take(3).All(c=>c.Method=="SetActive"&&c.LiteralArgument=="false")&&offCalls.Skip(3).All(c=>c.Method=="Clear"&&c.LiteralArgument is null)&&onCalls.Count==3&&onCalls.All(c=>c.LiteralArgument=="true"),"qualified complete direct call pattern summaries");
                var registerCalls=Lua51EventChunkReader.ReadDirectCalls(lua.Bindings[^1].Prototype);Check(registerCalls.Select(c=>c.LiteralArgument).SequenceEqual(new[]{"string: Evt_SNOW_CAM_CLASSIC_OFF","string: Evt_SNOW_CAM_CYCLO_ON"}),"qualified literal event invocation strings, no runtime action");
                SceneEventFrame Chunk(byte[] b)=>frame with{EmbeddedChunk=b,EmbeddedChunkExtent=frame.EmbeddedChunkExtent with{Length=b.Length},EmbeddedChunkSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant()};
                var registered=lua.Bindings.Single(b=>b.Event.Name.EndsWith("onRegister",StringComparison.Ordinal));
                var matched=Lua51EventChunkReader.ReadSelectedEvent(frame,registered.Event,token);
                Check(matched.SourceBound&&!matched.Truncated&&matched.Calls.Count==2&&matched.Calls.Select(c=>c.Call.LiteralString).SequenceEqual(new[]{"Evt_SNOW_CAM_CLASSIC_OFF","Evt_SNOW_CAM_CYCLO_ON"})&&
                    matched.Calls.All(c=>c.Target is not null&&ReferenceEquals(c.Target,frame.Events.Single(e=>e.Name==c.Call.LiteralString)))&&matched.Calls[0].Call.Words.Offset<matched.Calls[1].Call.Words.Offset,
                    "actual same-frame literal stored call matches in instruction order (receiver unbound)");
                Check(Lua51EventChunkReader.ReadSelectedEvent(frame,lua.Bindings.First(b=>!ReferenceEquals(b.Event,registered.Event)).Event,token).Calls.Count==0,"unrelated event does not acquire call matches");
                var literal=registered.Prototype.Constants.Single(c=>c.String?.Text=="Evt_SNOW_CAM_CLASSIC_OFF").String!;
                byte[] missingCall=frame.EmbeddedChunk.ToArray();int literalAt=checked((int)(literal.Extent.Offset-frame.EmbeddedChunkExtent.Offset+4));
                missingCall[literalAt]=(byte)'Z';var missingResult=Lua51EventChunkReader.ReadSelectedEvent(Chunk(missingCall),registered.Event,token);
                Check(missingResult.SourceBound&&missingResult.Calls.Count==2&&missingResult.Calls[0].Target is null&&missingResult.Calls[1].Target?.Name=="Evt_SNOW_CAM_CYCLO_ON","missing literal target remains unlinked while valid same-frame match survives");
                var dupe=frame with{Events=[..frame.Events,frame.Events.Single(x=>x.Name=="Evt_SNOW_CAM_CLASSIC_OFF")]};
                Check(!Lua51EventChunkReader.ReadSelectedEvent(dupe,registered.Event,token).SourceBound,"duplicate target name invalidates static binding; no inferred link");
                var altered=frame with{Events=frame.Events.Select(x=>x.Name=="Evt_SNOW_CAM_CLASSIC_OFF"?x with{NameExtent=x.NameExtent with{Offset=0}}:x).ToArray()};
                var badExtent=Lua51EventChunkReader.ReadSelectedEvent(altered,registered.Event,token);
                Check(badExtent.SourceBound&&badExtent.Calls[0].Target is null&&badExtent.Calls[1].Target is not null,"foreign target extent cannot navigate, unrelated matching event preserved");
                Reject(()=>Lua51EventChunkReader.ReadSelectedEvent(frame,registered.Event with{},token),"stale copied event is not exact frame member");
                Reject(()=>Lua51EventChunkReader.ReadSelectedEvent(frame with{Identity=frame.Identity with{Ordinal=frame.Identity.Ordinal+1}},registered.Event,token),"foreign frame cannot attach same literal name");
                Reject(()=>Lua51EventChunkReader.ReadSelectedEvent(Chunk(frame.EmbeddedChunk[..^1].ToArray()),registered.Event,token),"truncated call source cannot publish links");
                Reject(()=>Lua51EventChunkReader.ReadSelectedEvent(frame with{EmbeddedChunkSha256=new string('0',64)},registered.Event,token),"unverified chunk SHA refuses call matches");
                try{Lua51EventChunkReader.ReadSelectedEvent(frame,registered.Event,new CancellationToken(true));throw new InvalidOperationException("Cancellation not honored");}catch(OperationCanceledException){Check(true,"literal call match cancellation");}
                var changed=frame.EmbeddedChunk.ToArray();changed[6]=0;Reject(()=>Lua51EventChunkReader.Read(Chunk(changed)),"unsupported byte order remains opaque");
                Reject(()=>Lua51EventChunkReader.Read(Chunk(frame.EmbeddedChunk[..^1].ToArray())),"truncated Lua debug endpoint rejected");
                Reject(()=>Lua51EventChunkReader.Read(Chunk([..frame.EmbeddedChunk.ToArray(),0])),"unexpected Lua trailing data rejected");
                changed=frame.EmbeddedChunk.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(37),uint.MaxValue);Reject(()=>Lua51EventChunkReader.Read(Chunk(changed)),"oversize instruction count rejected");
                changed=frame.EmbeddedChunk.ToArray();changed[41]=(byte)((changed[41]&0xC0)|63);var unknown=Lua51EventChunkReader.Read(Chunk(changed));Check(unknown.Root.Words[0].Kind=="Unknown opcode"&&unknown.Bindings.Count==0,"unknown opcode preserved raw and blocks static binding");
                Check(Lua51EventChunkReader.Read(frame with{Events=[frame.Events[0] with{Name="unqualified-event"},..frame.Events.Skip(1)]}).Bindings.Count==0,"changed event name does not guess linkage");
                Reject(()=>Lua51EventChunkReader.Read(frame with{EmbeddedChunkSha256=new string('0',64)}),"source hash mismatch rejected");
                using(var stop=new CancellationTokenSource()){stop.Cancel();try{Lua51EventChunkReader.Read(frame,stop.Token);throw new Exception("cancel failed");}catch(OperationCanceledException){Check(true,"Lua reader cancellation");}}
                var snow=result.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).ToArray();var classic=result.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CLASSIC")).ToArray();
                Check(snow.Length==2&&snow.All(r=>r.Targets.Select(t=>t.Reference.Id).SequenceEqual(new uint[]{8574,8575,8576})&&r.Targets.Select(t=>doc.Hierarchy.Nodes.Single(n=>n.Identity==t.Node).Record.NativeId).SequenceEqual(new uint[]{486569,486570,486571})),"actual CYCLO ON/OFF exact entity and NODE targets");
                Check(classic.Length==2&&classic.All(r=>r.Targets.Single().Reference.Id==8571&&doc.Hierarchy.Nodes.Single(n=>n.Identity==r.Targets.Single().Node).Record.NativeId==486525),"actual CLASSIC ON/OFF exact target");
                Check(result.Events.Single(e=>e.Event.Name.EndsWith("onRegister")).Targets.Count==0,"onRegister has no stored target");
                var selectedNode=doc.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486569).Identity;
                Check(result.NodeReferences.Count==4&&result.NodeReferences.Values.Sum(v=>v.Count)==8&&
                    result.NodeReferences[selectedNode].Select(link=>link.Row.Event.Name).SequenceEqual(snow.Select(r=>r.Event.Name))&&
                    result.NodeReferences[selectedNode].All(link=>link.Target.Reference.Type==2019&&link.Target.Reference.Id==8574&&link.Target.Node==selectedNode),
                    "actual reverse index preserves two events referencing one exact native entity/NODE");
                var otherSections=new[]{outside,independent}.Select(section=>(Section:section,Events:SceneEventInspector.Read(section.Result.Value!,token))).ToArray();
                foreach(var entry in otherSections)
                {
                    var expected=entry.Events.Events.SelectMany(row=>row.Targets.Where(t=>t.Node is not null&&t.Entity is not null&&
                        t.Resolution.Status==ReferenceStatus.Unique&&t.NodeResolution.Status==ReferenceStatus.Unique).Select(t=>(Row:row,Target:t))).ToArray();
                    var indexed=entry.Events.NodeReferences.SelectMany(pair=>pair.Value.Select(link=>(Node:pair.Key,Link:link))).ToArray();
                    Check(indexed.Length==expected.Length&&indexed.All(item=>item.Node==item.Link.Target.Node&&
                        item.Node.Ordinal==entry.Section.Result.Value!.SourceContainer.Ordinal&&
                        expected.Any(e=>ReferenceEquals(e.Row,item.Link.Row)&&ReferenceEquals(e.Target,item.Link.Target))),
                        $"independent scene {entry.Section.Result.Value!.SourceContainer.Ordinal} reverse references exactly match forward typed rows");
                    Console.WriteLine($"SCENE-REVERSE {entry.Section.Result.Value!.SourceContainer.Ordinal} nodes={entry.Events.NodeReferences.Count} links={indexed.Length}");
                }
                Check(otherSections.Any(entry=>entry.Events.NodeReferences.Count>0),"at least one independent scene has qualified event targets");
                NativeObjectFrame Changed(byte[] bytes)=>source with{RawPayload=bytes,PayloadExtent=source.PayloadExtent with{Length=bytes.Length}};
                var extra=new byte[source.RawPayload.Length+3];source.RawPayload.Span.CopyTo(extra);extra[^1]=99;
                Check(SceneEventReader.Read(Changed(extra),doc.Revision).UnknownBytes.Span.SequenceEqual(new byte[]{0,0,99}),"harmless trailing unknown bytes preserved");
                var second=new byte[source.RawPayload.Length+12];source.RawPayload.Span.CopyTo(second);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(source.RawPayload.Length-4),1);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(source.RawPayload.Length),2);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(source.RawPayload.Length+4),0xDEADBEEFu);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(second.AsSpan(source.RawPayload.Length+8),42);
                Check(SceneEventReader.Read(Changed(second),doc.Revision).Events[^1].SecondaryLists.Single().Words.SequenceEqual(new uint[]{0xDEADBEEF,42}),"native counted secondary raw list preserved, not interpreted as references");
                Reject(()=>SceneEventReader.Read(Changed(second[..^1]),doc.Revision),"truncated secondary list rejected");
                Reject(()=>SceneEventReader.Read(Changed(source.RawPayload[..^1].ToArray()),doc.Revision),"truncated required frame rejected");
                Reject(()=>SceneEventReader.Read(source,new("foreign","stamp")),"foreign frame revision rejected");
                Reject(()=>SceneEventInspector.Read(doc with{Revision=new("foreign","stamp")}),"foreign scene revision rejected");
                var entity=doc.Objects.Single(f=>f.NativeType==2019&&f.NativeId==8574);var missing=SceneEventInspector.Read(doc with{Objects=doc.Objects.Where(f=>f!=entity).ToArray()});
                Check(missing.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).All(e=>e.Targets[0].Resolution.Status==ReferenceStatus.Missing&&e.Targets[0].Node is null),"missing exact typed reference remains unresolved");
                Check(!missing.NodeReferences.ContainsKey(selectedNode),"missing source entity contributes no reverse link");
                var foreignMember=entity with{Identity=new("foreign",entity.Identity.Ordinal,"foreign-member")};
                Reject(()=>SceneEventInspector.Read(doc with{Objects=[..doc.Objects,foreignMember]}),"foreign directory member cannot establish local context");
                var duplicate=entity with{Identity=entity.Identity with{MemberPath="duplicate-fixture"}};var ambiguous=SceneEventInspector.Read(doc with{Objects=[..doc.Objects,duplicate]});
                Check(ambiguous.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).All(e=>e.Targets[0].Resolution.Status==ReferenceStatus.Ambiguous&&e.Targets[0].Node is null),"duplicate exact native pair cannot navigate");
                Check(!ambiguous.NodeReferences.ContainsKey(selectedNode),"ambiguous entity gives no reverse reference");
                var node=doc.Objects.Single(f=>f.NativeType==2002&&f.NativeId==486569);var ambNode=SceneEventInspector.Read(doc with{Objects=[..doc.Objects,node with{Identity=node.Identity with{MemberPath="duplicate-node-fixture"}}]});
                Check(ambNode.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).All(e=>e.Targets[0].Resolution.Status==ReferenceStatus.Unique&&e.Targets[0].NodeResolution.Status==ReferenceStatus.Ambiguous&&e.Targets[0].Node is null),"ambiguous NODE remains unresolved");
                Check(!ambNode.NodeReferences.ContainsKey(selectedNode),"ambiguous NODE contributes no reverse link");
                using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{SceneEventInspector.Read(doc,cancel.Token);throw new Exception("cancel failed");}catch(OperationCanceledException){Check(true,"reader cancellation");}}
                using var catalog=new ActualSectionFixture(snapshot,[cyclo,outside,independent]);view=new SceneView();T Control<T>(string n) where T:FrameworkElement=>(T)view.FindName(n);
                var events=Control<ListBox>("SceneEventRows");var targets=Control<ListBox>("SceneEventTargets");var open=Control<Button>("OpenEventTargetButton");var details=Control<TextBox>("SceneEventDetails");
                var reverse=Control<ListBox>("ComponentEventRows");var openReverse=Control<Button>("OpenComponentEventButton");
                var readReverse=Control<Button>("ReadComponentEventsButton");var reverseStatus=Control<TextBlock>("ComponentEventStatus");
                var inspectorTabs=Control<TabControl>("SceneInspectorTabs");var eventTab=Control<TabItem>("SceneEventsTab");
                var callPanel=Control<FrameworkElement>("EventCallPanel");var callRows=Control<ListBox>("EventCallRows");var callStatus=Control<TextBlock>("EventCallStatus");var callOpen=Control<Button>("OpenEventCallMatchButton");
                await view.LoadAsync(catalog,token);await view.SelectResourceAsync(doc.Hierarchy.Nodes.First().Identity,token);
                Check(events.Items.Count==0&&view.CurrentEvents is null&&reverse.Items.Count==0&&readReverse.IsEnabled&&!openReverse.IsEnabled,"event and reverse inspection on demand");using(var cancel=new CancellationTokenSource()){cancel.Cancel();await view.ReadSceneEventsAsync(cancel.Token);Check(view.CurrentEvents is null,"pre-cancel no state published");}
                bool active=false;view.ActivityProgressChanged+=(_,p)=>active|=p.IsActive&&p.Stage=="Reading scene events";await view.ReadSceneEventsAsync(token);
                Check(active&&!view.ActivityProgress.IsActive&&events.Items.Count==5,"actual UI events and processing settles");
                object EventItem(string name)=>events.Items.Cast<object>().Single(x=>x.GetType().GetProperty("Label")!.GetValue(x)!.ToString()!.StartsWith(name,StringComparison.Ordinal));
                events.SelectedItem=EventItem(registered.Event.Name);
                using(var stopped=new CancellationTokenSource()){stopped.Cancel();await view.InspectSelectedEventBytecodeAsync(stopped.Token);Check(callPanel.Visibility==Visibility.Collapsed&&callRows.Items.Count==0&&!callOpen.IsEnabled,"pre-cancel literal call inspection no publication");}
                await view.InspectSelectedEventBytecodeAsync(token);
                Check(callPanel.Visibility==Visibility.Visible&&callRows.Items.Count==2&&callStatus.Text.Contains("2 exact same-frame")&&!callOpen.IsEnabled&&targets.Items.Count==0,"actual onRegister displays exact stored literal call matches independently of typed targets");
                callRows.SelectedIndex=1;Check(callOpen.IsEnabled&&callRows.SelectedItem.GetType().GetProperty("Label")!.GetValue(callRows.SelectedItem)!.ToString()!.Contains("unbound"),"same-frame call match selection, explicit unbound receiver");
                callOpen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(ReferenceEquals(events.SelectedItem,EventItem("Evt_SNOW_CAM_CYCLO_ON"))&&targets.Items.Count==3&&callRows.Items.Count==0&&!callOpen.IsEnabled&&callPanel.Visibility==Visibility.Collapsed,"open matching stored event and existing typed targets; old calls retired");
                events.SelectedIndex=2;Check(targets.Items.Count==3&&details.Text.Contains("FX_EVNT v3")&&details.Text.Contains("opaque"),"actual event provenance and exact target list");targets.SelectedIndex=0;
                await view.InspectSelectedEventBytecodeAsync(token);Check(details.Text.Contains("prototype 0.2")&&details.Text.Contains("Stored constants")&&details.Text.Contains("SetActive")&&details.Text.Contains("LOADBOOL")&&details.Text.Contains("No argument-to-native-target mapping"),"actual Events bytecode view reveals qualified prototype and instruction table");
                Check(open.IsEnabled,"exact target selection enabled");open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(view.SelectedIdentity==selectedNode,"actual event selects exact local NODE");
                Check(reverse.Items.Count==2&&!readReverse.IsEnabled&&!openReverse.IsEnabled&&reverseStatus.Text.Contains("2 exact stored"),"selected exact node displays both reverse event references");
                reverse.SelectedIndex=1;Check(openReverse.IsEnabled,"qualified reverse reference opens exact source event");
                openReverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(ReferenceEquals(inspectorTabs.SelectedItem,eventTab)&&details.Text.Contains(snow[1].Event.Name)&&targets.SelectedIndex==0&&open.IsEnabled,
                    "reverse inspector opens exact event and exact typed target");
                var noMatch=doc.Hierarchy.Nodes.First(n=>!result.NodeReferences.ContainsKey(n.Identity)).Identity;
                await view.SelectResourceAsync(noMatch,token);
                Check(reverse.Items.Count==0&&!openReverse.IsEnabled&&reverseStatus.Text.Contains("No exact stored"),"node with no qualified stored refs shows honest empty result");
                await view.SelectResourceAsync(outside.Result.Value!.Hierarchy.Nodes.First().Identity,token);Check(view.CurrentEvents is null&&events.Items.Count==0&&!open.IsEnabled&&reverse.Items.Count==0&&!openReverse.IsEnabled&&callRows.Items.Count==0&&!callOpen.IsEnabled,"scene switch clears stale event, literal calls and reverse selection");
                var secondScene=otherSections.First(entry=>entry.Events.NodeReferences.Count>0);
                var secondNode=secondScene.Events.NodeReferences.First();
                await view.SelectResourceAsync(secondNode.Key,token);await view.ReadSceneEventsAsync(token);
                Check(reverse.Items.Count==Math.Min(64,secondNode.Value.Count)&&reverseStatus.Text.Contains("exact stored"),"independent actual scene selected-node reverse list");
                reverse.SelectedIndex=0;openReverse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(details.Text.Contains(secondNode.Value[0].Row.Event.Name)&&open.IsEnabled&&ReferenceEquals(inspectorTabs.SelectedItem,eventTab),"independent actual scene reverse navigation selects same event target");
                await view.UnloadAsync();Check(view.CurrentEvents is null&&targets.Items.Count==0&&reverse.Items.Count==0&&!openReverse.IsEnabled&&callRows.Items.Count==0&&!callOpen.IsEnabled,"unload clears event, literal calls and reverse data");
                Console.WriteLine($"Scene event checks: {passed}");exit=0;
            }catch(Exception e){Console.Error.WriteLine(e);}finally{if(view is not null)await view.DisposeAsync();app.Shutdown(exit);}
        });app.Run();return exit;
    }
    private static async Task<SceneLoadedSection> ReadSection(ArchiveSnapshot snapshot,int ordinal,CancellationToken token)
    {
        var raw=await new SegsContainerReader().ReadAsync(snapshot,snapshot.Records[ordinal],new(16*1024*1024,64*1024*1024),token);
        var directory=new NativeObjectDirectoryLoader().Read(raw,token);
        var result=new SceneSectionReader().Read(directory,token);
        var section=result.Value ?? throw new InvalidDataException("Actual scene unavailable");
        var resolver=new NativeReferenceResolver(directory.Value!);
        var associations=new Dictionary<ResourceIdentity,List<SceneEntityRecord>>();
        foreach(var e in section.Entities)
        {
            if(e.Node is null || resolver.Resolve(e.Node) is not { Status:ReferenceStatus.Unique,Candidates.Count:1 } r)continue;
            if(!associations.TryGetValue(r.Candidates[0],out var list))associations.Add(r.Candidates[0],list=[]);
            list.Add(e);
        }
        var descriptor=new AssetDescriptor(section.Identity,section.Revision,SceneCatalogSession.AssetFamily,ordinal switch{64905=>"FUN_FAIR_CYCLO",61016=>"FUN_FAIR_OUTSIDE",_=>$"Scene {ordinal}"},null,
            AssetAvailability.Available,AssetCompleteness.Partial,AssetCapabilities.Json,[],result.Extents);
        return new(descriptor,result,new Dictionary<ResourceIdentity,IReadOnlyList<NameEvidence>>(),
            associations.ToDictionary(kv=>kv.Key,kv=>(IReadOnlyList<SceneEntityRecord>)kv.Value.AsReadOnly()),
            new Dictionary<ResourceIdentity,IReadOnlyList<AssetRelationship>>());
    }

    private sealed class ActualSectionFixture(ArchiveSnapshot snapshot,IReadOnlyList<SceneLoadedSection> sections):ISceneCatalogSession,IDisposable
    {
        public ArchiveSnapshot Snapshot=>snapshot;
        public SourceRevision Revision=>sections[0].Result.Revision;
        public SceneDiscoveryProgress Progress=>new(false,sections.Count,sections.Count,sections.Count,false);
        public event EventHandler? Updated{add{} remove{}}
        public Task DiscoverMoreAsync(CancellationToken token=default)=>Task.CompletedTask;
        public Task<SceneCatalogPage> QueryAsync(string? search=null,long offset=0,int limit=100,CancellationToken token=default)=>Task.FromResult(new SceneCatalogPage(sections.Select(s=>s.Descriptor).ToArray(),sections.Count,0));
        public Task<SceneLoadedSection> LoadAsync(ResourceIdentity identity,CancellationToken token=default){token.ThrowIfCancellationRequested();return Task.FromResult(sections.Single(s=>s.Result.Value!.SourceContainer.Ordinal==identity.Ordinal));}
        public Task RevalidateAsync(SceneLoadedSection value,CancellationToken token=default)=>Task.CompletedTask;
        public Task ExportMetadataAsync(SceneLoadedSection value,string destination,CancellationToken token=default)=>throw new NotSupportedException();
        public void CancelDiscovery(){}public void Dispose(){}public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
