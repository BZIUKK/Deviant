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
                var cyclo=await ReadSection(snapshot,64905,token);var outside=await ReadSection(snapshot,61016,token);var doc=cyclo.Result.Value!;
                var result=SceneEventInspector.Read(doc,token);var frame=result.Frames.Single(f=>f.NativeId==2638);var source=doc.Objects.Single(f=>f.Identity==frame.Identity);
                Check(frame.PayloadSha256=="a4dc24eab31feb47f53b217f9e06d897f81436cb52876880694dbf0ad87e7c36"&&frame.Events.Count==5&&frame.UnknownBytes.Length==0,"actual complete FX_EVNT frame and exact endpoint");
                Check(frame.EmbeddedChunkExtent.Offset==849774&&frame.EmbeddedChunk.Length==1751&&frame.EmbeddedChunkSha256=="08cc10c1f14337d2c39b67491621a9892748d22999607498f7f3d75fc2e66f9c","embedded LuaQ retained opaque with exact hash");
                var snow=result.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).ToArray();var classic=result.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CLASSIC")).ToArray();
                Check(snow.Length==2&&snow.All(r=>r.Targets.Select(t=>t.Reference.Id).SequenceEqual(new uint[]{8574,8575,8576})&&r.Targets.Select(t=>doc.Hierarchy.Nodes.Single(n=>n.Identity==t.Node).Record.NativeId).SequenceEqual(new uint[]{486569,486570,486571})),"actual CYCLO ON/OFF exact entity and NODE targets");
                Check(classic.Length==2&&classic.All(r=>r.Targets.Single().Reference.Id==8571&&doc.Hierarchy.Nodes.Single(n=>n.Identity==r.Targets.Single().Node).Record.NativeId==486525),"actual CLASSIC ON/OFF exact target");
                Check(result.Events.Single(e=>e.Event.Name.EndsWith("onRegister")).Targets.Count==0,"onRegister has no stored target");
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
                var foreignMember=entity with{Identity=new("foreign",entity.Identity.Ordinal,"foreign-member")};
                Reject(()=>SceneEventInspector.Read(doc with{Objects=[..doc.Objects,foreignMember]}),"foreign directory member cannot establish local context");
                var duplicate=entity with{Identity=entity.Identity with{MemberPath="duplicate-fixture"}};var ambiguous=SceneEventInspector.Read(doc with{Objects=[..doc.Objects,duplicate]});
                Check(ambiguous.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).All(e=>e.Targets[0].Resolution.Status==ReferenceStatus.Ambiguous&&e.Targets[0].Node is null),"duplicate exact native pair cannot navigate");
                var node=doc.Objects.Single(f=>f.NativeType==2002&&f.NativeId==486569);var ambNode=SceneEventInspector.Read(doc with{Objects=[..doc.Objects,node with{Identity=node.Identity with{MemberPath="duplicate-node-fixture"}}]});
                Check(ambNode.Events.Where(e=>e.Event.Name.StartsWith("Evt_SNOW_CAM_CYCLO")).All(e=>e.Targets[0].Resolution.Status==ReferenceStatus.Unique&&e.Targets[0].NodeResolution.Status==ReferenceStatus.Ambiguous&&e.Targets[0].Node is null),"ambiguous NODE remains unresolved");
                using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{SceneEventInspector.Read(doc,cancel.Token);throw new Exception("cancel failed");}catch(OperationCanceledException){Check(true,"reader cancellation");}}
                using var catalog=new ActualSectionFixture(snapshot,[cyclo,outside]);view=new SceneView();T Control<T>(string n) where T:FrameworkElement=>(T)view.FindName(n);
                var events=Control<ListBox>("SceneEventRows");var targets=Control<ListBox>("SceneEventTargets");var open=Control<Button>("OpenEventTargetButton");var details=Control<TextBox>("SceneEventDetails");
                await view.LoadAsync(catalog,token);await view.SelectResourceAsync(doc.Hierarchy.Nodes.First().Identity,token);
                Check(events.Items.Count==0&&view.CurrentEvents is null,"event inspection on demand");using(var cancel=new CancellationTokenSource()){cancel.Cancel();await view.ReadSceneEventsAsync(cancel.Token);Check(view.CurrentEvents is null,"pre-cancel no state published");}
                bool active=false;view.ActivityProgressChanged+=(_,p)=>active|=p.IsActive&&p.Stage=="Reading scene events";await view.ReadSceneEventsAsync(token);
                Check(active&&!view.ActivityProgress.IsActive&&events.Items.Count==5,"actual UI events and processing settles");
                events.SelectedIndex=2;Check(targets.Items.Count==3&&details.Text.Contains("FX_EVNT v3")&&details.Text.Contains("opaque"),"actual event provenance and exact target list");targets.SelectedIndex=0;
                Check(open.IsEnabled,"exact target selection enabled");open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(view.SelectedIdentity==doc.Hierarchy.Nodes.Single(n=>n.Record.NativeId==486569).Identity,"actual event selects exact local NODE");
                await view.SelectResourceAsync(outside.Result.Value!.Hierarchy.Nodes.First().Identity,token);Check(view.CurrentEvents is null&&events.Items.Count==0&&!open.IsEnabled,"scene switch clears stale event and selection");await view.UnloadAsync();Check(view.CurrentEvents is null&&targets.Items.Count==0,"unload clears event data");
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
        var descriptor=new AssetDescriptor(section.Identity,section.Revision,SceneCatalogSession.AssetFamily,ordinal==64905?"FUN_FAIR_CYCLO":"FUN_FAIR_OUTSIDE",null,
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
