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

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--event-targets") return RunEventTargetMarkers(args[1],args[2]);
        if (args.Length == 3 && args[0] == "--retention") return RunRetention(args[1],args[2]);
        if (args.Length == 3 && args[0] == "--transforms") return RunTransformPreview(args[1],args[2]);
        if (args.Length == 3 && args[0] == "--group-transform-frame") return RunGroupTransformFrame(args[1],args[2]);
        if (args.Length == 3 && args[0] == "--group-recipe-frame") return RunGroupTransformFrame(args[1],args[2],true);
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
                var incoming=Control<ListBox>("ComponentIncomingRows");var incomingStatus=Control<TextBlock>("ComponentIncomingStatus");
                var incomingOpen=Control<Button>("OpenComponentIncoming");
                Check(cards.Items.Count==0 && details.Text=="" && !open.IsEnabled&&incoming.Items.Count==0&&!incomingOpen.IsEnabled,"initial component controls empty");
                await view.LoadAsync(catalog,token);
                var section=source.Result.Value!;
                ResourceIdentity Node(uint id)=>section.Hierarchy.Nodes.Single(n=>n.Record.NativeId==id).Identity;
                var emitter=Node(486573);
                await view.SelectResourceAsync(emitter,token);
                Check(cards.Items.Count==1 && cards.Items[0].ToString()!.Contains("PEMITINS") &&
                    details.Text.Contains("PEMITINS") && details.Text.Contains("2220/40038") &&
                    details.Text.Contains("Unknown subclass bytes"),"actual selected node shows typed native component and extent");
                Check(status.Text.Contains(emitter.Key) && !details.Text.Contains("CHASE_CARS"),"exact selected node identity; no unlinked script names");
                var toggle=Control<CheckBox>("ShowComponentArrows");
                var arrowStatus=Control<TextBlock>("ComponentArrowStatus");
                Check(toggle.IsChecked==false,"debug arrows default off");
                toggle.IsChecked=true;
                Check(arrowStatus.Text.Contains("Load the scene"),"structure-only viewport does not fabricate visible arrows");
                toggle.IsChecked=false;
                var localInspector=new SceneComponentInspector(section);
                var sourceCard=localInspector.ReadNode(emitter).Single();
                var particleEdge=sourceCard.References.Single(x=>x.Field=="Particle");
                var targetEmitter=particleEdge.Resolution.Candidates.Single();
                var targetNode=source.EntitiesByNode.Single(p=>p.Value.Any(x=>x.Identity==targetEmitter)).Key;
                var incomingPage=localInspector.ReadIncoming(targetNode,targetEmitter);
                var exactIncoming=incomingPage.Rows.Single(x=>x.Source==sourceCard.Identity&&x.Field=="Particle"&&x.Target==targetEmitter);
                Check(incomingPage.Complete&&exactIncoming.SourceNode==emitter&&exactIncoming.Extent==particleEdge.Extent&&exactIncoming.SourceType==2220&&exactIncoming.SourceId==40038,"actual particle reverse edge exact source, target, NODE and field extent");
                await view.SelectResourceAsync(targetEmitter,token);
                Check(incomingStatus.Text.Contains("exact stored references")&&incoming.Items.Count>0&&!incomingOpen.IsEnabled,"actual selected emitter shows compact reverse links");
                object FindIncoming(SceneIncomingComponentReference reference)=>incoming.Items.Cast<object>().Single(x=>x.GetType().GetProperty("Reference")!.GetValue(x)!.Equals(reference));
                incoming.SelectedItem=FindIncoming(exactIncoming);
                Check(incomingOpen.IsEnabled&&incoming.SelectedItem.GetType().GetProperty("Label")!.GetValue(incoming.SelectedItem)!.ToString()!.Contains("2220/40038"),"exact reverse source is navigable");
                incomingOpen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check((view.SelectedIdentity==sourceCard.Identity||view.SelectedIdentity==emitter)&&details.Text.Contains("2220/40038")&&view.CurrentRenderSnapshot is null,"reverse navigation opens exact referencing component without geometry");
                // Independent base reference from a different actual selected component, not a guessed subclass or alias.
                var baseSource=localInspector.ReadNode(Node(486572)).Single();
                var baseEdge=baseSource.References.FirstOrDefault(x=>x.Field.StartsWith("Reference",StringComparison.Ordinal)&&x.Resolution is {Status:ReferenceStatus.Unique,Candidates.Count:1}&&x.Resolution.Candidates[0]!=baseSource.Identity);
                if(baseEdge is not null)
                {
                    var target=baseEdge.Resolution.Candidates[0];
                    var nodeTarget=section.Hierarchy.Nodes.FirstOrDefault(n=>n.Identity==target)?.Identity??source.EntitiesByNode.FirstOrDefault(p=>p.Value.Any(e=>e.Identity==target)).Key;
                    if(nodeTarget is not null)
                    {
                        var basePage=localInspector.ReadIncoming(nodeTarget,nodeTarget==target?null:target);
                        Check(basePage.Rows.Any(r=>r.Source==baseSource.Identity&&r.Target==target&&r.Field==baseEdge.Field&&r.Extent==baseEdge.Extent),"independent actual TRANSFOR exact base reference inverse");
                        Console.WriteLine($"BASE REFERENCE {baseSource.NativeType}/{baseSource.NativeId} {baseEdge.Field} {target.Key}");
                    }
                    else Console.WriteLine("No exact navigable target NODE for independent TRANSFOR base reference.");
                }
                else Console.WriteLine("No independent exact TRANSFOR base reference in this section.");
                var cap=new SceneComponentInspector(section,token,0);
                Check(!cap.ReadIncoming(targetNode,targetEmitter).Complete&&cap.ReadIncoming(targetNode,targetEmitter).Total==0&&cap.ReadNode(emitter).Count==1,"reverse index cap explicit partial; existing components preserved");
                var f=section.Objects.Single(x=>x.Identity==sourceCard.Identity);
                var duplicate= f with{Identity=f.Identity with{MemberPath="reverse-duplicate-source-test"}};
                var duplicateSource=new SceneComponentInspector(section with{Objects=[..section.Objects,duplicate]});
                Check(!duplicateSource.ReadIncoming(targetNode,targetEmitter).Rows.Any(r=>r.Source==sourceCard.Identity),"ambiguous source pair not published as inverse edge");
                var targetFrame=section.Objects.Single(x=>x.Identity==targetEmitter);
                var duplicateTarget=new SceneComponentInspector(section with{Objects=[..section.Objects,targetFrame with{Identity=targetFrame.Identity with{MemberPath="reverse-duplicate-target-test"}}]});
                try{duplicateTarget.ReadIncoming(targetNode,targetEmitter);throw new InvalidOperationException("Ambiguous target accepted");}catch(ArgumentException){Check(true,"ambiguous selected target refused");}
                try{localInspector.ReadIncoming(targetNode with{Ordinal=61016},targetEmitter);throw new InvalidOperationException("Foreign target accepted");}catch(ArgumentException){Check(true,"foreign target rejected");}
                try{localInspector.ReadIncoming(targetNode,targetEmitter,token:new CancellationToken(true));throw new InvalidOperationException("Cancellation not honored");}catch(OperationCanceledException){Check(true,"incoming query cancellation publishes nothing");}
                Check(localInspector.ReadIncoming(targetNode,targetEmitter,incomingPage.Total).Rows.Count==0&&incomingPage.Rows.Count<=SceneComponentInspector.MaximumIncomingPage,"bounded page end no duplicate rows");
                await view.SelectResourceAsync(emitter,token);
                var sourceArrows=SceneComponentSpatialProjection.Build(section,localInspector,emitter).Edges;
                var camera=new HelixToolkit.Wpf.SharpDX.PerspectiveCamera
                {
                    Position=new(-15,500,-105),LookDirection=new(0,-500,0),UpDirection=new(0,0,-1),
                    NearPlaneDistance=.1,FarPlaneDistance=10000,FieldOfView=45
                };
                var size=new Size(800,600);
                var matrix=HelixToolkit.Wpf.SharpDX.CameraExtensions.GetViewProjectionMatrix3D(camera,size.Width/size.Height);
                var projected=SceneReferenceArrowOverlay.Project(sourceArrows,matrix,size);
                Check(projected.Count==3 && projected.All(a=>a.From!=a.To && a.Tip==a.To) &&
                    projected.Select(a=>a.Color).Distinct().Count()==3,"real CYCLO references project to directed, labeled and differently colored arrows");
                camera.Position=new(-30,500,-105);
                var moved=SceneReferenceArrowOverlay.Project(sourceArrows,HelixToolkit.Wpf.SharpDX.CameraExtensions.GetViewProjectionMatrix3D(camera,size.Width/size.Height),size);
                Check(moved.Count==3 && moved[0].From!=projected[0].From,"camera change projects arrows again");
                Check(SceneReferenceArrowOverlay.Project([..sourceArrows,sourceArrows[0]],matrix,size).Count==3,"duplicate exact source edge draws once");
                camera.LookDirection=new(0,500,0);
                Check(SceneReferenceArrowOverlay.Project(sourceArrows,HelixToolkit.Wpf.SharpDX.CameraExtensions.GetViewProjectionMatrix3D(camera,size.Width/size.Height),size).Count==0,"behind-camera arrows omitted");
                camera.Position=new(10000,500,-105);camera.LookDirection=new(0,-500,0);
                Check(SceneReferenceArrowOverlay.Project(sourceArrows,HelixToolkit.Wpf.SharpDX.CameraExtensions.GetViewProjectionMatrix3D(camera,size.Width/size.Height),size).Count==0,"offscreen endpoints omitted");
                var overlay=new SceneReferenceArrowOverlay();
                overlay.Update(sourceArrows,matrix,size);
                overlay.Measure(size);overlay.Arrange(new Rect(size));overlay.UpdateLayout();
                await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
                var raster=new RenderTargetBitmap(800,600,96,96,PixelFormats.Pbgra32);raster.Render(overlay);
                Check(overlay.ProjectedCount==3 && !overlay.IsHitTestVisible,"real projected debug visual is non-hit-testable");
                var rasterBytes=new byte[800*600*4];raster.CopyPixels(rasterBytes,800*4,0);
                Check(Enumerable.Range(0,800*600).Count(i=>rasterBytes[i*4+3]>0)>100,"directed arrow visual actually rasterizes");
                if(args.Length>1)
                {
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(raster));
                    using var file=File.Open(Path.Combine(args[1],"Reference-Arrows-Projection.png"),FileMode.CreateNew);
                    encoder.Save(file);
                }
                overlay.Clear();Check(overlay.ProjectedCount==0,"overlay clear removes all arrows");
                // Keep actual section and reference data; only the preview-admission state is synthetic.
                // This exercises real SceneView/AssetViewport toggle and clear paths without starting DX.
                var viewport=Control<AssetViewport>("SceneViewport");
                var layer=(SceneReferenceArrowOverlay)viewport.FindName("ReferenceArrowLayer");
                var arrowField=typeof(AssetViewport).GetField("referenceArrows",BindingFlags.NonPublic|BindingFlags.Instance)!;
                IReadOnlyList<SceneReferenceArrow> LayerEdges()=>(IReadOnlyList<SceneReferenceArrow>)arrowField.GetValue(viewport)!;
                var renderField=typeof(SceneView).GetField("renderSnapshot",BindingFlags.NonPublic|BindingFlags.Instance)!;
                var admission=new RenderAssetSnapshot(section.Revision,new Dictionary<string,RenderMesh>(),[],
                    new Dictionary<ResourceIdentity,RenderMaterial>(),new(System.Numerics.Vector3.Zero,System.Numerics.Vector3.One),
                    [],[],new(0,0,0,0,0,0),source.Result.Extents,new AssetMemoryBudget());
                renderField.SetValue(view,admission);
                toggle.IsChecked=true;
                Check(layer.Visibility==Visibility.Visible && LayerEdges().Count==3 && LayerEdges().All(e=>e.SourceNode==emitter),"real view toggle admits only exact selected-source arrows");
                toggle.IsChecked=false;
                Check(layer.Visibility==Visibility.Collapsed && LayerEdges().Count==0,"turning toggle off clears viewport layer");
                toggle.IsChecked=true;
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
                Check(LayerEdges().Count>0 && LayerEdges().All(e=>e.SourceNode==transform),"selection replaces prior arrow endpoints with the new source only");
                try {await view.SelectResourceAsync(emitter,new CancellationToken(true));throw new InvalidOperationException("Cancellation not honored");}
                catch(OperationCanceledException){Check(view.SelectedIdentity==transform && details.Text.Contains("TRANSFOR"),"cancelled selection does not publish stale cards");}
                var unbound=section.Hierarchy.Nodes.Single(n=>!source.EntitiesByNode.ContainsKey(n.Identity)).Identity;
                await view.SelectResourceAsync(unbound,token);
                Check(cards.Items.Count==0 && resolved.Items.Count==0 && unresolved.Items.Count==0 && details.Text=="" &&
                    status.Text.Contains("No associated native entities"),"unbound node clears previous inspector");
                Check(LayerEdges().Count==0 && layer.Visibility==Visibility.Collapsed,"unbound selection clears viewport arrows");
                await view.SelectResourceAsync(emitter,token);
                Check(LayerEdges().Count==3,"reselected exact source shows arrows");
                typeof(SceneView).GetMethod("Cancel_Click",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,new object[]{view,new RoutedEventArgs()});
                Check(LayerEdges().Count==0 && layer.Visibility==Visibility.Collapsed,"cancel clears viewport arrows immediately");
                toggle.IsChecked=false;toggle.IsChecked=true;
                Check(LayerEdges().Count==3,"explicit toggle restores only the selected source");
                await view.UnloadAsync();
                Check(LayerEdges().Count==0 && layer.Visibility==Visibility.Collapsed,"workspace unload clears viewport arrow data");
                Check(cards.Items.Count==0 && details.Text=="" && !open.IsEnabled&&incoming.Items.Count==0&&!incomingOpen.IsEnabled,"workspace unload releases selected inspector and reverse links");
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