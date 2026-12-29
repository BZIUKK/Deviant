using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Reflection;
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
    [STAThread]
    private static int Main(string[] args)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>{
            SceneView? view=null;
            try
            {
                var snapshot=await new ArchiveReader().OpenAsync(args[0]);
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));var token=timeout.Token;
                var cyclo=await ReadSection(snapshot,64905,token);var outside=await ReadSection(snapshot,61016,token);
                using var catalog=new ActualSectionFixture(snapshot,[cyclo,outside]);var budget=new AssetMemoryBudget(512L*1024*1024);
                SceneScriptGameObjectLink? navigated=null;
                view=new SceneView{LinkedScriptBudgetProvider=()=>budget,OpenLinkedScriptProvider=(link,ct)=>{ct.ThrowIfCancellationRequested();navigated=link;return Task.CompletedTask;}};
                int passed=0;void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);Console.WriteLine("PASS "+label);passed++;}
                T Control<T>(string name) where T:FrameworkElement=>view.FindName(name) as T??throw new InvalidOperationException("Missing control "+name);
                var list=Control<ListBox>("LinkedScriptRowsList");var status=Control<TextBlock>("LinkedScriptStatus");var search=Control<TextBox>("LinkedScriptSearch");var details=Control<TextBox>("LinkedScriptDetails");var open=Control<Button>("OpenLinkedScriptButton");var indexButton=Control<Button>("IndexLinkedScriptsButton");
                Check(!view.HasLinkedScriptIndex&&list.Items.Count==0&&!indexButton.IsEnabled,"no eager linked index");
                await view.LoadAsync(catalog,token);
                await view.SelectResourceAsync(cyclo.Result.Value!.Hierarchy.Nodes.First().Identity,token);
                Check(indexButton.IsEnabled&&budget.UsedBytes==0&&!view.HasLinkedScriptIndex,"exact loaded scene permits opt-in indexing only");
                using(var cancelled=new CancellationTokenSource())
                {cancelled.Cancel();await view.IndexSceneLinkedScriptsAsync(cancelled.Token);Check(!view.HasLinkedScriptIndex&&budget.UsedBytes==0,"pre-cancel does not start or retain index");}
                using(var cancelled=new CancellationTokenSource())
                {var work=view.IndexSceneLinkedScriptsAsync(cancelled.Token);await Task.Delay(80,token);cancelled.Cancel();await work;Check(!view.HasLinkedScriptIndex&&budget.UsedBytes==0&&status.Text.Contains("cancelled"),"mid-scan cancellation releases partial registry");}
                bool active=false;view.ActivityProgressChanged+=(_,p)=>active|=p.IsActive&&p.Stage.Contains("Indexing");
                await view.IndexSceneLinkedScriptsAsync(token);
                Check(view.HasLinkedScriptIndex&&active&&!view.ActivityProgress.IsActive&&view.LinkedScriptRows.Count>0,"actual bounded index finished and activity settled");
                Check(view.LinkedScriptRows.All(l=>l.Root?.Scene.Ordinal==64905&&l.NodeIdentity is null),"CYCLO scene only; NODE identities not fabricated");
                search.Text="FunFairCycloA";Check(list.Items.Count>0&&list.Items.Count<=50,"real child alias search and bounded page");list.SelectedIndex=0;
                Check(details.Text.Contains("Child path:")&&details.Text.Contains("NODE unresolved")&&details.Text.Contains("ObjectId")&&details.Text.Contains("Context"),"exact child path, object GUID and explicit context shown");
                Check(open.IsEnabled,"exact script navigation enabled");open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Background);
                Check(navigated is {IsChildPath:true}&&navigated.Root?.Scene.Ordinal==64905&&view.LinkedScriptRows.Contains(navigated),"navigation passes exact selected child script identity");
                search.Text="232170";var rows=list.Items.Cast<object>().Select((r,i)=>(Row:r,Index:i)).ToArray();var root=rows.Single(r=>r.Row.ToString()!.Contains("FUN_FAIR_CYCLO - Alias"));list.SelectedIndex=root.Index;
                Check(details.Text.Contains("Root GameObject")&&details.Text.Contains("674236051278EB15")&&details.Text.Contains("Script SHA-256"),"actual exact CYCLO root and provenance displayed");
                                // Exercise the production destination's exact-resource navigation as well as the panel callback.
                var animation=new AnimationRecordView();
                try
                {
                    await animation.LoadAsync(snapshot,token,budget);
                    await animation.OpenScriptRolesAsync(new(snapshot.IndexContentId,232170),catalog.Revision,token);
                    Check(animation.ScriptRoles.StatusText.Contains("Explicit bounded scope: 1 scripts.")&&animation.ScriptRoles.VisibleRows.All(r=>r.ScriptOrdinal==232170),"production destination opens exact source script-role scope");
                    try{await animation.OpenScriptRolesAsync(new(snapshot.IndexContentId,232170),new("foreign","stamp"),token);throw new Exception("foreign navigation accepted");}catch(InvalidOperationException){Check(true,"foreign navigation refused");}
                }
                finally{await animation.DisposeAsync();}
                var held=budget.UsedBytes;search.Text="";
                await view.SelectResourceAsync(outside.Result.Value!.Hierarchy.Nodes.First().Identity,token);
                Check(view.HasLinkedScriptIndex&&budget.UsedBytes==held&&view.LinkedScriptRows.Any(l=>l.Script.Ordinal==232613)&&view.LinkedScriptRows.All(l=>l.Root?.Scene.Ordinal==61016),"OUTSIDE reuses exact cached index with no CYCLO stale rows");
                Check(details.Text==""&&!open.IsEnabled,"scene change clears previous selected alias details/navigation");
                search.Text="this_is_not_a_stored_alias";Check(list.Items.Count==0&&!open.IsEnabled,"unknown alias does not fabricate results");
                await view.UnloadAsync();Check(!view.HasLinkedScriptIndex&&budget.UsedBytes==0&&list.Items.Count==0,"unload releases index budget and UI rows");
                Console.WriteLine($"Scene linked script UI checks: {passed}");exit=0;
            }
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{if(view is not null)await view.DisposeAsync();app.Shutdown(exit);}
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
