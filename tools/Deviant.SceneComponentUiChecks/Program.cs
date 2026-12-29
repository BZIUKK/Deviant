using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml") });
        int exit = 1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            SceneView? view=null;
            try
            {
                var snapshot=await new ArchiveReader().OpenAsync(args[0]);
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var token=timeout.Token;
                var source=await ReadSection(snapshot,64905,token);
                using var catalog=new ActualSectionFixture(snapshot,source);
                view=new SceneView();
                int passed=0;
                void Check(bool condition,string message) {if(!condition)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);passed++;}
                T Control<T>(string name) where T:FrameworkElement => view.FindName(name) as T ?? throw new InvalidOperationException("Missing control "+name);
                var cards=Control<ListBox>("ComponentCards");
                var details=Control<TextBox>("ComponentDetails");
                var status=Control<TextBlock>("ComponentSelectionStatus");
                var resolved=Control<ListBox>("ComponentResolvedReferences");
                var unresolved=Control<ListBox>("ComponentUnresolvedReferences");
                var open=Control<Button>("OpenComponentTarget");
                Check(cards.Items.Count==0 && details.Text=="" && !open.IsEnabled,"initial component controls empty");
                await view.LoadAsync(catalog,token);
                var section=source.Result.Value!;
                ResourceIdentity Node(uint id)=>section.Hierarchy.Nodes.Single(n=>n.Record.NativeId==id).Identity;
                var emitter=Node(486573);
                await view.SelectResourceAsync(emitter,token);
                Check(cards.Items.Count==1 && cards.Items[0].ToString()!.Contains("PEMITINS") &&
                    details.Text.Contains("PEMITINS") && details.Text.Contains("2220/40038") &&
                    details.Text.Contains("Unknown subclass bytes"),"actual selected node shows typed native component and extent");
                Check(status.Text.Contains(emitter.Key) && !details.Text.Contains("CHASE_CARS"),"exact selected node identity; no unlinked script names");
                var particle=resolved.Items.Cast<object>().Single(r=>r.ToString()!.Contains("Particle"));
                Check(particle.ToString()!.Contains("2019/8571") && particle.ToString()!.Contains("Unique"),"actual resolved particle edge shown");
                Check(unresolved.Items.Cast<object>().Any(r=>r.ToString()!.Contains("No reference stored")),"unresolved/absent refs remain separate");
                if(args.Length>1)
                {
                    var panel=Control<DockPanel>("SceneInspector");
                    var tabs=panel.Children.OfType<TabControl>().Single();
                    tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(tab=>(string)tab.Header=="Components");
                    var palette=typeof(AudioWindow).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
                    var init=palette.GetMethod("Initialize",BindingFlags.Public|BindingFlags.Static)!;
                    var dispose=palette.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!;
                    init.Invoke(null,new object[]{app,true});
                    // Only a detached inspector panel, not a theme/sidebar rendering acceptance test.
                    panel.SetResourceReference(Panel.BackgroundProperty,"WindowBackground");
                    panel.Measure(new Size(520,900));panel.Arrange(new Rect(0,0,520,900));panel.UpdateLayout();
                    await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
                    var image=new RenderTargetBitmap(520,900,96,96,PixelFormats.Pbgra32);image.Render(panel);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                    using(var file=File.Open(Path.Combine(args[1],"Components-Panel.png"),FileMode.CreateNew))encoder.Save(file);
                    dispose.Invoke(null,null);
                }
                resolved.SelectedItem=resolved.Items.Cast<object>().Single(r=>r.ToString()!.StartsWith("Node "));
                Check(open.IsEnabled,"exact local target can navigate");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(view.SelectedIdentity==emitter,"exact target navigation stays in same source");
                var transform=Node(486572);
                await view.SelectResourceAsync(transform,token);
                Check(details.Text.Contains("TRANSFOR") && details.Text.Contains("Raw transform flag") &&
                    details.Text.StartsWith("TRANSFOR v2  (2064/15386)",StringComparison.Ordinal) && cards.Items.Count==1 && !resolved.Items.Cast<object>().Any(r=>r.ToString()!.Contains("Particle")),"selection replaces all prior component details");
                try {await view.SelectResourceAsync(emitter,new CancellationToken(true));throw new InvalidOperationException("Cancellation not honored");}
                catch(OperationCanceledException){Check(view.SelectedIdentity==transform && details.Text.Contains("TRANSFOR"),"cancelled selection does not publish stale cards");}
                var unbound=section.Hierarchy.Nodes.Single(n=>!source.EntitiesByNode.ContainsKey(n.Identity)).Identity;
                await view.SelectResourceAsync(unbound,token);
                Check(cards.Items.Count==0 && resolved.Items.Count==0 && unresolved.Items.Count==0 && details.Text=="" &&
                    status.Text.Contains("No associated native entities"),"unbound node clears previous inspector");
                await view.SelectResourceAsync(emitter,token);
                await view.UnloadAsync();
                Check(cards.Items.Count==0 && details.Text=="" && !open.IsEnabled,"workspace unload releases selected inspector");
                Console.WriteLine($"Scene component UI checks: {passed}");
                exit=0;
            }
            catch(Exception e){Console.Error.WriteLine(e);}
            finally {if(view is not null)await view.DisposeAsync();app.Shutdown(exit);}
        });
        app.Run();
        return exit;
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
        var descriptor=new AssetDescriptor(section.Identity,section.Revision,SceneCatalogSession.AssetFamily,"FUN_FAIR_CYCLO",null,
            AssetAvailability.Available,AssetCompleteness.Partial,AssetCapabilities.Json,[],result.Extents);
        return new(descriptor,result,new Dictionary<ResourceIdentity,IReadOnlyList<NameEvidence>>(),
            associations.ToDictionary(kv=>kv.Key,kv=>(IReadOnlyList<SceneEntityRecord>)kv.Value.AsReadOnly()),
            new Dictionary<ResourceIdentity,IReadOnlyList<AssetRelationship>>());
    }

    // Real bounded scene decode, lightweight catalog adapter: no scratch database, render or game launch.
    private sealed class ActualSectionFixture(ArchiveSnapshot snapshot,SceneLoadedSection section):ISceneCatalogSession,IDisposable
    {
        public ArchiveSnapshot Snapshot=>snapshot;
        public SourceRevision Revision=>section.Result.Revision;
        public SceneDiscoveryProgress Progress=>new(false,1,1,1,false);
        public event EventHandler? Updated { add{} remove{} }
        public Task DiscoverMoreAsync(CancellationToken token=default)=>Task.CompletedTask;
        public Task<SceneCatalogPage> QueryAsync(string? search=null,long offset=0,int limit=100,CancellationToken token=default)
            =>Task.FromResult(new SceneCatalogPage([section.Descriptor],1,0));
        public Task<SceneLoadedSection> LoadAsync(ResourceIdentity identity,CancellationToken token=default)
        {token.ThrowIfCancellationRequested();return Task.FromResult(section);}
        public Task RevalidateAsync(SceneLoadedSection value,CancellationToken token=default)=>Task.CompletedTask;
        public Task ExportMetadataAsync(SceneLoadedSection value,string destination,CancellationToken token=default)=>throw new NotSupportedException();
        public void CancelDiscovery(){}
        public void Dispose(){}
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}