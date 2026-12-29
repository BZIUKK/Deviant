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
                var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=timeout.Token;
                var cyclo=await ReadSection(snapshot,64905,token);var outside=await ReadSection(snapshot,61016,token);var other=await ReadSection(snapshot,1626,token);
                var doc=cyclo.Result.Value!;var emitter=doc.Objects.First(f=>f.NativeType==2220);var payload=emitter.RawPayload.ToArray();
                async Task<SceneNativeSchemaProfile> Profile(byte[] bytes,uint type=2220)=>await SceneNativeSchemaRegistry.ReadPrefixAsync(type,0,bytes.Length,(at,len,ct)=>{ct.ThrowIfCancellationRequested();return Task.FromResult(bytes.AsSpan((int)at,len).ToArray());},token);
                var exact=await Profile(payload);Check(exact.Capability==SceneSchemaCapability.TypedFields&&exact.Key.Chain=="COM_CONT:6/LOADCONT:2/ENTITY  :7/PEMITINS:1"&&!exact.Key.HasUnknownDeeperClasses,"actual typed profile exact numeric type + class chain");
                Check(SceneNativeSchemaRegistry.ComponentDecoder(2220,"PEMITINS",1,4)==SceneComponentFieldDecoder.ParticleEmitter&&SceneNativeSchemaRegistry.ComponentDecoder(2220,"PEMITINS",1,5)==SceneComponentFieldDecoder.None,"selected component dispatch uses exact shared versioned class registry");
                Check((await Profile(payload,9999)).Capability==SceneSchemaCapability.GenericPrefix,"same tag under unqualified numeric type is not dedicated reader");
                Check((await Profile([..payload,0xFF])).Key==exact.Key,"harmless opaque bytes preserve class profile");
                var version=(byte[])payload.Clone();var tag=System.Text.Encoding.ASCII.GetBytes("PEMITINS");int at=version.AsSpan().IndexOf(tag);version[at+8]=2;Check((await Profile(version)).Capability==SceneSchemaCapability.GenericPrefix,"unsupported subclass version stays raw behind base");
                var deeper=(byte[])payload.Clone();deeper[0]=5;var deeperProfile=await Profile(deeper);Check(deeperProfile.Key.HasUnknownDeeperClasses&&deeperProfile.Capability==SceneSchemaCapability.GenericPrefix,"unknown additional class layer retained as unqualified");
                Check((await Profile(payload[..10])).Capability==SceneSchemaCapability.RawMetadata,"truncated header cannot produce typed profile");
                using(var stop=new CancellationTokenSource()){stop.Cancel();try{await SceneNativeSchemaRegistry.ReadPrefixAsync(2220,0,payload.Length,(o,n,ct)=>Task.FromResult(payload.AsSpan((int)o,n).ToArray()),stop.Token);throw new InvalidOperationException("cancellation missed");}catch(OperationCanceledException){Check(true,"prefix cancellation");}}
                using var catalog=new ActualSectionFixture(snapshot,[cyclo,outside,other]);var budget=new AssetMemoryBudget(512L*1024*1024);view=new SceneView{LinkedScriptBudgetProvider=()=>budget};T Control<T>(string n) where T:FrameworkElement=>(T)view.FindName(n);
                var list=Control<ListBox>("SceneSchemaRows");var search=Control<TextBox>("SceneSchemaSearch");var details=Control<TextBox>("SceneSchemaDetails");var button=Control<Button>("IndexSceneSchemaButton");var status=Control<TextBlock>("SceneSchemaStatus");
                await view.LoadAsync(catalog,token);await view.SelectResourceAsync(doc.Hierarchy.Nodes.First().Identity,token);Check(view.CurrentSchemaIndex is null&&list.Items.Count==0&&button.IsEnabled,"global schema opt in only");
                using(var stop=new CancellationTokenSource()){stop.Cancel();await view.ReadGlobalSceneSchemaAsync(stop.Token);Check(view.CurrentSchemaIndex is null&&budget.UsedBytes==0,"pre-cancel retains no index");}
                using(var stop=new CancellationTokenSource()){EventHandler<SceneActivityProgress> cancel=(_,p)=>{if(p.IsActive&&p.Stage=="Indexing scene schema"&&p.Completed>=4)stop.Cancel();};view.ActivityProgressChanged+=cancel;try{await view.ReadGlobalSceneSchemaAsync(stop.Token);}finally{view.ActivityProgressChanged-=cancel;}Check(view.CurrentSchemaIndex is null&&budget.UsedBytes==0&&status.Text.Contains("cancelled"),"mid-census cancellation discards partial summaries");}
                bool active=false;view.ActivityProgressChanged+=(_,p)=>active|=p.IsActive&&p.Stage=="Indexing scene schema";await view.ReadGlobalSceneSchemaAsync(token);var index=view.CurrentSchemaIndex??throw new InvalidOperationException(status.Text);
                Console.WriteLine($"CENSUS {index.QualifiedSections}/{index.Candidates} frames {index.Frames} profiles {index.Rows.Count} physical {index.PhysicalBytesRead} held {budget.UsedBytes}; diagnostics {string.Join(";",index.Diagnostics)}");
                Check(index.QualifiedSections==67&&index.Candidates==67&&index.Frames==80145&&index.Rows.Count==37&&index.Diagnostics.Count==0,"all exact current DEP root candidates independently verified");
                Console.WriteLine("CAPABILITIES "+string.Join(", ",index.Rows.GroupBy(r=>r.Profile.Capability).Select(g=>$"{g.Key}={g.Count()} profiles/{g.Sum(r=>r.Instances)} instances")));
                try{index.EnsureCurrent(snapshot with{PhysicalSourceStamp="foreign"});throw new InvalidOperationException("Foreign index accepted");}catch(ArchiveException e) when(e.Code=="SourceChanged"){Check(true,"foreign archive revision rejected");}
                Check(index.PhysicalBytesRead<64*1024*1024&&index.PhysicalBytesRead<SceneNativeSchemaIndex.MaximumPhysicalReadBytes&&active&&!view.ActivityProgress.IsActive,"bounded metadata input and activity settled");
                Check(index.Rows.Single(r=>r.Profile.Key.NativeType==2220) is {Instances:23331,Scenes:39}&&index.Rows.Single(r=>r.Profile.Key.NativeType==2193) is {Instances:67,Scenes:67},"global typed class counts match independent census");
                Check(index.Rows.Where(r=>r.Profile.Key.HasUnknownDeeperClasses).Any()&&index.Rows.All(r=>!r.Profile.Key.HasUnknownDeeperClasses||r.Profile.Capability!=SceneSchemaCapability.TypedFields),"unknown deeper class never appears fully typed");
                foreach(var scene in new[]{cyclo,outside,other}){var actual=scene.Result.Value!;var receipt=index.Sections.Single(r=>r.Scene==actual.SourceContainer);Check(receipt.Frames==actual.Objects.Count,"streamed profile census frame count agrees with independent full scene "+actual.SourceContainer.Ordinal);}
                search.Text="PEMITINS";Check(list.Items.Count==1,"filter exact global class profile");list.SelectedIndex=0;Check(details.Text.Contains("23,331")&&details.Text.Contains("TypedFields")&&details.Text.Contains("Representative source identities"),"UI capability and provenance displayed");
                search.Text="LIGHTABC";Check(list.Items.Count==4,"distinct numeric classes under same observed tag preserved");list.SelectedIndex=0;Check(details.Text.Contains("unknown deeper: False")&&details.Text.Contains("TypedFields"),"UI exact fifth light class and typed profile");
                var used=budget.UsedBytes;await view.SelectResourceAsync(outside.Result.Value!.Hierarchy.Nodes.First().Identity,token);Check(ReferenceEquals(view.CurrentSchemaIndex,index)&&budget.UsedBytes==used,"same archive scene switch reuses revision-bound index");
                search.Text="not-a-native-profile";Check(list.Items.Count==0,"unknown query returns no fabricated profiles");
                await view.UnloadAsync();Check(view.CurrentSchemaIndex is null&&budget.UsedBytes==0&&list.Items.Count==0,"workspace unload releases retained schema budget");
                Console.WriteLine($"Scene schema checks: {passed}");exit=0;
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
        var descriptor=new AssetDescriptor(section.Identity,section.Revision,SceneCatalogSession.AssetFamily,ordinal==64905?"FUN_FAIR_CYCLO":ordinal==61016?"FUN_FAIR_OUTSIDE":$"Scene {ordinal}",null,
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
