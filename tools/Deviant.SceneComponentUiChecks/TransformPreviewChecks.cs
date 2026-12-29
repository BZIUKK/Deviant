using System.IO;
using System.Numerics;
using System.Reflection;
using System.Collections;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using SharpDX.Direct3D11;
using Matrix=System.Numerics.Matrix4x4;
using D3DBuffer=SharpDX.Direct3D11.Buffer;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Desktop;

internal static partial class Program
{
    private static int RunTransformPreview(string index,string root)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>
        {
            try
            {
                SQLitePCL.Batteries_V2.Init();
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));var token=timeout.Token;
                var archive=await new ArchiveReader().OpenAsync(index,cancellationToken:token);
                if(archive.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")throw new InvalidOperationException("Unexpected archive source");
                var budget=new AssetMemoryBudget(2L*1024*1024*1024);
                using var service=new AssetViewportService();service.SetGpuMaximum(512L*1024*1024);
                using var cache=new CacheManager(Path.Combine(root,"settings"),new CacheSettings(Path.Combine(root,"cache"),256L*1024*1024));
                var aliases=new AliasStore(Path.Combine(root,"library"));
                await using var shared=new CatalogReferenceProvider(archive,budget);
                await using var catalogs=new TextureCatalogSession(archive,new(archive.IndexContentId,archive.PhysicalSourceStamp),referenceProvider:shared);
                using var pause=catalogs.PauseBackgroundDiscovery();
                await using var textures=new NativeTextureSession(catalogs);
                await using var scenes=await SceneCatalogSession.OpenAsync(archive,cache,aliases,token:token);
                var models=new NativeModelSession(textures,budget);
                await using var renderer=new SceneRenderSession(archive,models,budget,null);
                const BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
                var policy=typeof(SceneView).Assembly.GetType("Deviant.Desktop.SceneOccurrencePreview",true)!;
                var find=policy.GetMethod("FindLeaf",BindingFlags.Static|BindingFlags.NonPublic)!;
                var transform=policy.GetMethod("Transform",BindingFlags.Static|BindingFlags.NonPublic)!;
                int count=0;
                void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);count++;}
                RenderOccurrence? Leaf(RenderAssetSnapshot s,string key)=>(RenderOccurrence?)find.Invoke(null,[s,key]);
                RenderOccurrence Changed(RenderOccurrence original,Vector3 p,Vector3 rot,Vector3 scale)=>(RenderOccurrence)transform.Invoke(null,[original,p,rot,scale])!;
                async Task Change(SceneView view,bool reset)=>await (Task)typeof(SceneView).GetMethod("ChangeTransformPreviewAsync",F)!.Invoke(view,[reset])!;
                RenderOccurrence? Active(AssetViewport view)=>(RenderOccurrence?)typeof(AssetViewport).GetProperty("PreviewOccurrence",F)!.GetValue(view);
                var fixtureView=new SceneView();
                await using var view=fixtureView;
                await view.LoadAsync(scenes,token);view.Viewport.SetService(service);
                int loads=0;
                view.RenderProvider=(request,progress,ct)=>throw new InvalidOperationException("Expected ordinary streaming scene path");
                view.StreamingRenderProvider=(request,progress,publish,ct)=>{loads++;return renderer.LoadAsync(request with {AllowLargeData=true,MaximumPreviewDimension=64},progress,ct,publish);};
                T Named<T>(string n) where T:FrameworkElement =>(T)view.FindName(n);
                RenderTreeRow GroupRow(RenderAssetSnapshot source,int ordinal)
                {
                    string key=ordinal==136772?source.Hierarchy.Single(n=>n.Node.Ordinal==136776&&n.Node.MemberPath=="dc-object/551/2002/519159"&&n.Key.Contains(":136774:dc-object/4/2207/44681>",StringComparison.Ordinal)).Key:
                        source.Hierarchy.Single(n=>n.Node.Ordinal==2859&&n.Node.MemberPath=="dc-object/56/2002/353591"&&n.Key.Contains(":2345:dc-object/20/2207/25380>",StringComparison.Ordinal)).Key;
                    var rows=(Dictionary<string,RenderTreeRow>)typeof(SceneView).GetField("renderRows",F)!.GetValue(view)!;
                    return rows[key];
                }
                void SelectGroup(RenderTreeRow row)
                {
                    Named<TabItem>("RenderedTab").IsSelected=true;
                    Named<TreeView>("RenderHierarchy").RaiseEvent(new RoutedPropertyChangedEventArgs<object>(null!,row,TreeView.SelectedItemChangedEvent));
                }
                async Task GroupControls(RenderAssetSnapshot source,int ordinal)
                {
                    var group=GroupRow(source,ordinal);
                    var plan=SceneSubtreePreviewPlanner.Create(source,source.Revision,group.Node.Key,new(1,0,0),Vector3.Zero,Vector3.One,token);
                    Check(plan.Entries.Length==(ordinal==136772?6:3),"exact actual selected parent plan count");
                    int before=loads;SelectGroup(group);
                    var status=Named<TextBlock>("TransformPreviewStatus");var apply=Named<Button>("TransformPreviewApply");
                    Check(apply.IsEnabled&&status.Text.Contains("Selected group:")&&view.Viewport.SelectedMeshes.Count==0,"actual routed parent selection offers existing group preview panel");
                    var original=Named<TextBox>("WorldMatrix").Text;
                    Named<TextBox>("TransformPreviewPosition").Text="1 0 0";Named<TextBox>("TransformPreviewScale").Text="0 1 1";
                    await Change(view,false);
                    Check(status.Text.Contains("positive scales")&&!Named<Button>("TransformPreviewReset").IsEnabled&&loads==before,"group invalid scale rejected without publication or reload");
                    Named<TextBox>("TransformPreviewPosition").Text="1 0 0";await Change(view,false);
                    Console.WriteLine("HIDDEN GROUP REFUSAL "+status.Text);
                    Check((status.Text.Contains("host",StringComparison.OrdinalIgnoreCase)||status.Text.Contains("current subtree",StringComparison.OrdinalIgnoreCase))&&
                        !(bool)typeof(AssetViewport).GetProperty("HasTemporaryPreview",F)!.GetValue(view.Viewport)!&&
                        Named<TextBox>("WorldMatrix").Text==original&&ReferenceEquals(view.CurrentRenderSnapshot,source)&&loads==before,
                        "hidden host cannot publish group; original source, selection and renderer retained");
                    var leaf=source.Occurrences.First(row=>row.SourceVisible&&Leaf(source,row.Key) is not null);
                    view.SelectMeshes([new RenderMeshSelection(leaf.Key)]);
                    Check(apply.IsEnabled&&!status.Text.Contains("Selected group:"),"viewport leaf selection clears group candidate");
                    SelectGroup(group);Check(apply.IsEnabled,"exact group selection remains available without reloading");
                }
                foreach(int ordinal in new[]{64905,136772})
                {
                    var section=await scenes.LoadAsync(new(archive.IndexContentId,ordinal),token);
                    await (Task)typeof(SceneView).GetMethod("LoadSceneStructureAsync",F)!.Invoke(view,[section.Descriptor.Identity,token])!;
                    await view.LoadRegionAsync(token,SceneRenderScope.Scene,64);
                    var source=view.CurrentRenderSnapshot??throw new InvalidOperationException("No rendered snapshot");
                    if(ordinal==136772)await GroupControls(source,ordinal);
                    var eligible=source.Occurrences.Where(row=>row.SourceVisible&&Leaf(source,row.Key) is not null).ToArray();
                    Console.WriteLine($"SCENE {ordinal} {section.Descriptor.Label} {source.Occurrences.Count} occurrences; {eligible.Length} exact eligible leaves");
                    // Prefer an actual same-source NODE/mesh instantiation, then any same geometry sibling.
                    var original=eligible.FirstOrDefault(row=>source.Occurrences.Any(other=>other.Key!=row.Key&&other.Node==row.Node&&other.GeometryKey==row.GeometryKey))??
                        eligible.FirstOrDefault(row=>source.Occurrences.Any(other=>other.Key!=row.Key&&other.GeometryKey==row.GeometryKey))??eligible.First();
                    var sibling=source.Occurrences.FirstOrDefault(row=>row.Key!=original.Key&&row.Node==original.Node&&row.GeometryKey==original.GeometryKey)??
                        source.Occurrences.FirstOrDefault(row=>row.Key!=original.Key&&row.GeometryKey==original.GeometryKey)??source.Occurrences.First(row=>row.Key!=original.Key);
                    var occurrences=(Dictionary<string,RenderOccurrence>)typeof(AssetViewport).GetField("occurrences",F)!.GetValue(view.Viewport)!;
                    var partList=(System.Collections.IList)typeof(AssetViewport).GetField("parts",F)!.GetValue(view.Viewport)!;
                    object PartFor(string key)=>partList.Cast<object>().First(part=>((IReadOnlyList<RenderOccurrence>)part.GetType().GetProperty("Occurrences")!.GetValue(part)!).Any(row=>row.Key==key));
                    object Model(object part)=>part.GetType().GetProperty("Model")!.GetValue(part)!;
                    var partModel=Model(PartFor(original.Key));var siblingOriginal=occurrences[sibling.Key];var mesh=source.Meshes[original.GeometryKey];
                    view.SelectMeshes([new RenderMeshSelection(original.Key)]);
                    Check(Named<Button>("TransformPreviewApply").IsEnabled&&!Named<Expander>("TransformPreviewPanel").IsExpanded,"exact real leaf offered opt-in preview");
                    var originalText=Named<TextBox>("WorldMatrix").Text;
                    var p=new Vector3(1,2,3);var rotation=new Vector3(0,0,90);var scale=new Vector3(2,1,.5f);
                    var expected=Changed(original,p,rotation,scale);
                    Check(Vector3.Distance(expected.World.Translation,original.World.Translation+p)<1e-3f && expected.WorldBounds!=original.WorldBounds,"exact row-vector origin and conservative transformed bounds");
                    Named<TextBox>("TransformPreviewPosition").Text="1 2 3";Named<TextBox>("TransformPreviewRotation").Text="0 0 90";Named<TextBox>("TransformPreviewScale").Text="2 1 0.5";
                    int before=loads;await Change(view,false);
                    Console.WriteLine("PREVIEW " + Named<TextBlock>("TransformPreviewStatus").Text);
                    Check(Active(view.Viewport)?.World==expected.World && occurrences[original.Key].WorldBounds==expected.WorldBounds,"actual instance reconciliation changes precise world and bounds");
                    Check(occurrences[sibling.Key]==siblingOriginal&&ReferenceEquals(source.Meshes[original.GeometryKey],mesh)&&source.Occurrences.Single(row=>row.Key==original.Key)==original,"source and sibling unchanged");
                    var updatedPart=PartFor(original.Key);var updatedRows=(IReadOnlyList<RenderOccurrence>)updatedPart.GetType().GetProperty("Occurrences")!.GetValue(updatedPart)!;
                    Check(updatedRows.Single(row=>row.Key==original.Key).World==expected.World&&ReferenceEquals(Model(updatedPart),partModel)&&ReferenceEquals(view.CurrentRenderSnapshot,source)&&loads==before,"same GPU model, exact part row and source/no decode reload");
                    var ids=(IReadOnlyList<Guid>)updatedPart.GetType().GetProperty("Identifiers")!.GetValue(updatedPart)!;
                    var selectedId=ids[Array.FindIndex(updatedRows.ToArray(),row=>row.Key==original.Key)];
                    var visibleIds=((IEnumerable<Guid>)partModel.GetType().GetProperty("InstanceIdentifiers")!.GetValue(partModel)!).ToArray();
                    var gpuMatrices=((IEnumerable<Matrix4x4>)partModel.GetType().GetProperty("Instances")!.GetValue(partModel)!).ToArray();
                    int instanceIndex=Array.IndexOf(visibleIds,selectedId);
                    Check(instanceIndex>=0&&gpuMatrices[instanceIndex]==expected.World,"actual GPU model instance matrix and exact GUID readback");
                    Console.WriteLine($"TARGET {original.Key}; sibling {sibling.Key}; same mesh={sibling.GeometryKey==original.GeometryKey}; same native node={sibling.Node==original.Node}");
                    Check(Named<TextBox>("WorldMatrix").Text==originalText&&Named<TextBox>("TransformPreviewMatrix").Text.Length>0&&view.Viewport.SelectedMeshes.SequenceEqual(new[]{new RenderMeshSelection(original.Key)})&&!Named<Button>("ExportSelectionButton").IsEnabled,"original inspector, selection retained and export disabled");
                    if(ordinal==136772)
                    {
                        SelectGroup(GroupRow(source,ordinal));
                        Check(!Named<Button>("TransformPreviewApply").IsEnabled&&Named<Button>("TransformPreviewReset").IsEnabled&&!Named<FrameworkElement>("ExportPanel").IsEnabled,"active leaf prevents switching to group, reset stays available and export blocked");
                        view.SelectMeshes([new RenderMeshSelection(original.Key)]);
                    }
                    Named<TextBox>("TransformPreviewScale").Text="0 1 1";await Change(view,false);
                    Check(Active(view.Viewport)?.World==expected.World&&Named<TextBlock>("TransformPreviewStatus").Text.Contains("positive scales"),"invalid scale rejected without changing preview");
                    view.SelectMeshes([new RenderMeshSelection(original.Key),new RenderMeshSelection(sibling.Key)]);
                    Check(!Named<Button>("TransformPreviewApply").IsEnabled&&Named<Button>("TransformPreviewReset").IsEnabled,"multi-selection cannot modify the one active preview");
                    await Change(view,true);
                    Check(Active(view.Viewport) is null&&occurrences[original.Key]==original&&ReferenceEquals(Model(PartFor(original.Key)),partModel)&&loads==before,"reset restores exact original/no reload");
                    var rejected=source.Occurrences.FirstOrDefault(row=>Leaf(source,row.Key) is null);
                    if(rejected is not null){view.SelectMeshes([new RenderMeshSelection(rejected.Key)]);Check(!Named<Button>("TransformPreviewApply").IsEnabled,"actual ambiguous or non-leaf selection not offered preview");}
                    view.SelectMeshes([new RenderMeshSelection(original.Key)]);Named<TextBox>("TransformPreviewPosition").Text="1 0 0";await Change(view,false);
                    Check(Active(view.Viewport) is not null,"second active preview before scene release");
                    await view.ClearRenderingAsync();
                    Check(Active(view.Viewport) is null&&view.CurrentRenderSnapshot is null&&!Named<Button>("TransformPreviewReset").IsEnabled,"scene release retires temporary preview");
                }
                var bridge=await scenes.LoadAsync(new(archive.IndexContentId,2343),token);
                await (Task)typeof(SceneView).GetMethod("LoadSceneStructureAsync",F)!.Invoke(view,[bridge.Descriptor.Identity,token])!;
                await view.LoadRegionAsync(token,SceneRenderScope.Scene,64);
                var bridgeSource=view.CurrentRenderSnapshot??throw new InvalidOperationException("No bridge source");
                await GroupControls(bridgeSource,2343);
                var staleGroup=GroupRow(bridgeSource,2343);
                await view.ClearRenderingAsync();SelectGroup(staleGroup);
                Check(!Named<Button>("TransformPreviewApply").IsEnabled&&!Named<Button>("TransformPreviewReset").IsEnabled&&view.CurrentRenderSnapshot is null,"released/foreign parent event cannot reapply stale group");
                Console.WriteLine($"Actual hidden transform checks: {count}; loads={loads}; peak asset bytes={budget.PeakBytes}");exit=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally{app.Shutdown(exit);}
        });app.Run();return exit;
    }
    private const BindingFlags GroupFlags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    [StructLayout(LayoutKind.Sequential)] private struct GroupRect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd,out GroupRect rect);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr hwnd,out GroupRect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref GroupRect rect,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hwnd,int command);
    private static void GroupOffscreen(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero||GetForegroundWindow()==hwnd||!GetWindowRect(hwnd,out var rect)||MonitorFromRect(ref rect,0)!=IntPtr.Zero||
            !GetClientRect(hwnd,out var client)||client.Right-client.Left!=256||client.Bottom-client.Top!=256)
            throw new InvalidOperationException("Test-owned group host is not exactly nonforeground/offscreen 256x256.");
    }
    private static object GroupProperty(object o,string name)=>o.GetType().GetProperty(name,GroupFlags)!.GetValue(o)!;
    private static IDisposable GroupGpu(AssetViewportService service,long bytes)=>(IDisposable)typeof(AssetViewportService).GetMethod("ReserveGpu",GroupFlags)!.Invoke(service,[bytes,"fixture GPU matrix readback"])!;
    private static object GroupField(object o,string name)=>o.GetType().GetField(name,GroupFlags)!.GetValue(o)!;
    private static bool GroupReady(AssetViewport v)=>!(bool)GroupField(v,"materialResidencyRunning")&&
        (int)GroupField(v,"materialResidencyDirty")==0&&(int)GroupField(v,"materialFramesPending")==0&&
        !((DispatcherTimer)GroupField(v,"cameraPriorityTimer")).IsEnabled;

    private static int RunGroupTransformFrame(string index,string root)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>
        {
            HwndSource? own=null;
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=timeout.Token;
                SQLitePCL.Batteries_V2.Init();var archive=await new ArchiveReader().OpenAsync(index,cancellationToken:token);
                if(archive.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")throw new InvalidOperationException("Unexpected archive source");
                var budget=new AssetMemoryBudget(2L*1024*1024*1024);
                using var service=new AssetViewportService();service.SetGpuMaximum(512L*1024*1024);
                using var cache=new CacheManager(Path.Combine(root,"settings"),new CacheSettings(Path.Combine(root,"cache"),256L*1024*1024));
                var aliases=new AliasStore(Path.Combine(root,"library"));
                await using var shared=new CatalogReferenceProvider(archive,budget);
                await using var catalogs=new TextureCatalogSession(archive,new(archive.IndexContentId,archive.PhysicalSourceStamp),referenceProvider:shared);
                using var pause=catalogs.PauseBackgroundDiscovery();await using var textures=new NativeTextureSession(catalogs);
                await using var scenes=await SceneCatalogSession.OpenAsync(archive,cache,aliases,token:token);
                var models=new NativeModelSession(textures,budget);await using var renderer=new SceneRenderSession(archive,models,budget,null);
                await using var view=new SceneView();var viewport=view.Viewport;viewport.SetService(service);
                await view.LoadAsync(scenes,token);
                int checks=0,loads=0;void Check(bool ok,string name){if(!ok)throw new InvalidOperationException(name);Console.WriteLine("PASS "+name);checks++;}
                T Named<T>(string name) where T:FrameworkElement=>(T)view.FindName(name);
                void Click(string name){var button=Named<Button>(name);if(!button.IsEnabled)throw new InvalidOperationException(name+" disabled");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));}
                view.RenderProvider=(request,progress,ct)=>throw new InvalidOperationException("Unexpected nonstreamed load");
                view.StreamingRenderProvider=(request,progress,publish,ct)=>{loads++;return renderer.LoadAsync(request with{AllowLargeData=true,MaximumPreviewDimension=64},progress,ct,publish);};
                int x=checked(GetSystemMetrics(76)+GetSystemMetrics(78)+512),y=checked(GetSystemMetrics(77)+GetSystemMetrics(79)+512);
                if(GetSystemMetrics(78)<=0||GetSystemMetrics(79)<=0)throw new InvalidOperationException("Physical virtual screen unavailable.");
                own=new HwndSource(new HwndSourceParameters("Deviant offscreen group transform click fixture",256,256){PositionX=x,PositionY=y,
                    WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000000|0x80});
                GroupOffscreen(own.Handle);own.RootVisual=view;_=ShowWindow(own.Handle,4);GroupOffscreen(own.Handle);
                var section=await scenes.LoadAsync(new(archive.IndexContentId,136772),token);
                await (Task)typeof(SceneView).GetMethod("LoadSceneStructureAsync",GroupFlags)!.Invoke(view,[section.Descriptor.Identity,token])!;
                await view.LoadRegionAsync(token,SceneRenderScope.Scene,64);
                var source=view.CurrentRenderSnapshot??throw new InvalidOperationException("No exact actual Gallery snapshot.");
                string key=source.Hierarchy.Single(n=>n.Node.Ordinal==136776&&n.Node.MemberPath=="dc-object/551/2002/519159"&&n.Key.Contains(":136774:dc-object/4/2207/44681>",StringComparison.Ordinal)).Key;
                var row=((Dictionary<string,RenderTreeRow>)GroupField(view,"renderRows"))[key];
                var plan=SceneSubtreePreviewPlanner.Create(source,source.Revision,key,new(.5f,.2f,-.3f),new(3,-5,11),new(1.02f,.99f,1.01f),token);
                Check(plan.Entries.Length==6&&plan.Entries.Select(e=>e.GeometryKey).Distinct().Count()==6&&source.Occurrences.Count==335,"exact Gallery six-group source plan");
                Named<TabItem>("RenderedTab").IsSelected=true;
                Named<TreeView>("RenderHierarchy").RaiseEvent(new RoutedPropertyChangedEventArgs<object>(null!,row,TreeView.SelectedItemChangedEvent));
                if(!Named<FrameworkElement>("SceneInspector").IsVisible)Click("InspectorToggle");
                Named<Expander>("TransformPreviewPanel").IsExpanded=true;
                Check(Named<Button>("TransformPreviewApply").IsEnabled&&Named<TextBlock>("TransformPreviewStatus").Text.Contains("Selected group:"),"actual parent event, existing group controls");
                var originalMatrix=Named<TextBox>("WorldMatrix").Text;
                var windowViewport=viewport.Viewport;
                windowViewport.EnableRenderFrustum=false; // test-owned view: exact selected buffers, not pixel visibility claim.
                var lo=plan.Entries.Select(e=>e.BeforeBounds.Minimum).Aggregate(Vector3.Min);var hi=plan.Entries.Select(e=>e.BeforeBounds.Maximum).Aggregate(Vector3.Max);
                var center=(lo+hi)*.5f;float span=Math.Max(2,Math.Max(hi.X-lo.X,Math.Max(hi.Y-lo.Y,hi.Z-lo.Z)))*3;
                windowViewport.Camera=new OrthographicCamera{Position=new(center.X,center.Y,center.Z+span),LookDirection=new(0,0,-span),UpDirection=new(0,1,0),Width=span,NearPlaneDistance=.01,FarPlaneDistance=span*100};
                var host=windowViewport.RenderHost??throw new InvalidOperationException("No actual SceneView render host.");
                if(!windowViewport.IsLoaded||!windowViewport.IsVisible||!host.IsRendering||windowViewport.EnableSwapChainRendering||PresentationSource.FromVisual(windowViewport)!=own)
                    throw new InvalidOperationException("Actual exact SceneView DPFCanvas host unavailable.");
                int generation=(int)GroupProperty(service,"DeviceGeneration");
                SceneSubtreePreviewPlan? Active()=>(SceneSubtreePreviewPlan?)GroupProperty(viewport,"ActiveSubtreePreview");
                bool Busy()=>(bool)GroupField(view,"transformPreviewBusy");
                async Task WaitIdle(Func<bool> ready)
                {
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    while(!ready()){if(elapsed.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException("SceneView control/material readiness: "+Named<TextBlock>("TransformPreviewStatus").Text);token.ThrowIfCancellationRequested();windowViewport.InvalidateRender();await Task.Delay(30,token);}
                }
                async Task<(TimeSpan Stamp,int Count)> Witness(bool changed,Func<bool> state,bool settle=false)
                {
                    var previous=host.RenderContext?.TimeStamp??TimeSpan.Zero;int consecutive=0;
                    var done=new TaskCompletionSource<(TimeSpan,int)>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Frame(object? _,EventArgs __)
                    {
                        if(done.Task.IsCompleted||!state())return;
                        try
                        {
                            if(!view.Dispatcher.CheckAccess()||!ReferenceEquals(windowViewport.RenderHost,host)||(int)GroupProperty(service,"DeviceGeneration")!=generation||host.RenderContext is not {} context||context.TimeStamp<=previous)
                                throw new InvalidOperationException("No exact newer owning rendered frame.");
                            previous=context.TimeStamp;
                            if(settle&&!GroupReady(viewport)){consecutive=0;return;}
                            int parts=GroupFrameBuffers(viewport,host,service,source,plan,changed);
                            Console.WriteLine($"GROUP GPU frame={previous.Ticks}; parts={parts}; changed={changed}; settle={settle}");
                            if(settle&&++consecutive<2)return;
                            done.TrySetResult((previous,parts));
                        }
                        catch(Exception error){done.TrySetException(error);}
                    }
                    windowViewport.OnRendered+=Frame;
                    try
                    {
                        var elapsed=System.Diagnostics.Stopwatch.StartNew();windowViewport.InvalidateRender();
                        while(!done.Task.IsCompleted){if(elapsed.Elapsed>TimeSpan.FromSeconds(6))throw new TimeoutException("No first qualified rendered group frame: "+Named<TextBlock>("TransformPreviewStatus").Text);await Task.Delay(30,token);windowViewport.InvalidateRender();}
                        return await done.Task;
                    }
                    finally{windowViewport.OnRendered-=Frame;}
                }
                await WaitIdle(()=>GroupReady(viewport));var baseline=await Witness(false,()=>true,true);Check(baseline.Count==7,"all seven actual baseline primitive buffers");
                Named<TextBox>("TransformPreviewPosition").Text="0.5 0.2 -0.3";Named<TextBox>("TransformPreviewRotation").Text="3 -5 11";Named<TextBox>("TransformPreviewScale").Text="1.02 0.99 1.01";
                var first=Witness(true,()=>Active() is not null);Click("TransformPreviewApply");var applied=await first;
                await WaitIdle(()=>!Busy());
                Check(applied.Count==7&&applied.Stamp>baseline.Stamp&&Active() is {} active&&active.SelectedKey==key&&active.Entries.Length==plan.Entries.Length&&active.Entries.Zip(plan.Entries).All(pair=>pair.First.Key==pair.Second.Key&&pair.First.GeometryKey==pair.Second.GeometryKey&&pair.First.Entity==pair.Second.Entity&&pair.First.Node==pair.Second.Node&&pair.First.InstancePath.SequenceEqual(pair.Second.InstancePath)&&pair.First.BeforeWorld==pair.Second.BeforeWorld&&pair.First.AfterWorld==pair.Second.AfterWorld&&pair.First.BeforeBounds==pair.Second.BeforeBounds&&pair.First.AfterBounds==pair.Second.AfterBounds)&&
                    Named<TextBlock>("TransformPreviewStatus").Text.Contains("6 exact rendered objects")&&Named<Button>("TransformPreviewReset").IsEnabled&&!Named<Button>("TransformPreviewApply").IsEnabled&&
                    !Named<FrameworkElement>("ExportPanel").IsEnabled&&Named<TextBox>("WorldMatrix").Text==originalMatrix&&loads==1&&ReferenceEquals(view.CurrentRenderSnapshot,source),"actual routed Apply first GPU frame, exact plan, source inspector, export lock and no reload");
                var leaf=source.Occurrences.First(x=>x.SourceVisible);view.SelectMeshes([new RenderMeshSelection(leaf.Key)]);
                Check(Active() is not null&&!Named<Button>("TransformPreviewApply").IsEnabled&&Named<Button>("TransformPreviewReset").IsEnabled&&!Named<Button>("ExportSelectionButton").IsEnabled,"leaf selection cannot replace active group; reset/export guards");
                await WaitIdle(()=>GroupReady(viewport));var reset=Witness(false,()=>Active() is null);Click("TransformPreviewReset");var restored=await reset;
                await WaitIdle(()=>!Busy());
                Check(restored.Count==7&&restored.Stamp>applied.Stamp&&Active() is null&&!Named<Button>("TransformPreviewReset").IsEnabled&&Named<FrameworkElement>("ExportPanel").IsEnabled&&loads==1&&
                    SceneSubtreePreviewPlanner.IsCurrent(plan,source,source.Revision,token),"actual routed Reset first GPU frame, exact original and no source reload");
                GroupOffscreen(own.Handle);await view.ClearRenderingAsync();Check(Active() is null&&view.CurrentRenderSnapshot is null,"clear retires group and source");
                Console.WriteLine($"GROUP UI FRAME checks={checks}; peak={budget.PeakBytes}; offscreen one host");exit=0;
            }
            catch(Exception error){Console.Error.WriteLine("Group UI frame not qualified: "+error);}
            finally{try{own?.Dispose();}catch(Exception error){Console.Error.WriteLine(error);exit=1;}app.Shutdown(exit);}
        });app.Run();return exit;
    }

    private static int GroupFrameBuffers(AssetViewport view,IRenderHost host,AssetViewportService service,RenderAssetSnapshot source,SceneSubtreePreviewPlan plan,bool changed)
    {
        var selected=plan.Entries.ToDictionary(e=>e.Key);var geometry=plan.Entries.Select(e=>e.GeometryKey).ToHashSet(StringComparer.Ordinal);
        var parts=(IList)typeof(AssetViewport).GetField("parts",GroupFlags)!.GetValue(view)!;
        var keys=(Dictionary<Guid,string>)typeof(AssetViewport).GetField("instanceKeys",GroupFlags)!.GetValue(view)!;
        var actualRows=source.Occurrences.ToDictionary(r=>r.Key);
        var device=host.Device??throw new InvalidOperationException("No actual render device.");var dc=device.ImmediateContext;
        int checkedParts=0;long total=0;var witnessed=new HashSet<string>(StringComparer.Ordinal);
        foreach(object part in parts)
        {
            if(!geometry.Contains((string?)GroupProperty(part,"GeometryKey")??""))continue;
            var model=(InstancingMeshGeometryModel3D)GroupProperty(part,"Model");
            var material=GroupProperty(part,"MaterialLease");
            if(model.Visibility!=Visibility.Visible||!model.IsHitTestVisible||(bool)GroupProperty(material,"SuppressCoverage")||(bool)GroupProperty(material,"IsUnavailable"))
                throw new InvalidOperationException("Actual selected part material is suppressed, hidden or unavailable.");
            if(model.SceneNode is not HelixToolkit.SharpDX.Model.Scene.GeometryNode node||node.InstanceBuffer is not ElementsBufferModel<Matrix> elements||
                node.RenderCore is not IGeometryRenderCore core||!ReferenceEquals(core.InstanceBuffer,elements)||
                elements.Buffer is not {} proxy||proxy.Buffer is not D3DBuffer buffer||proxy.StructureSize!=64)
                throw new InvalidOperationException("Exact actual instance vertex buffer unavailable.");
            var ids=model.InstanceIdentifiers!.ToArray();
            if(ids.Length==0||elements.ElementCount!=ids.Length||proxy.ElementCount!=ids.Length||
                proxy.Offset<0||buffer.Description.SizeInBytes>1024*1024||proxy.Offset+ids.Length*64L>buffer.Description.SizeInBytes)
                throw new InvalidOperationException("Actual instance-buffer extent/count/stride unqualified.");
            total+=buffer.Description.SizeInBytes;if(total>16L*1024*1024)throw new InvalidOperationException("GPU readback cap.");
            var matrices=ids.Select(id=>
            {
                if(!keys.TryGetValue(id,out var key)||!actualRows.TryGetValue(key,out var original))throw new InvalidOperationException("Actual visible GUID/source row unqualified.");
                if(selected.TryGetValue(key,out var entry)){witnessed.Add(key);return changed?entry.AfterWorld:entry.BeforeWorld;}
                return original.World;
            }).ToArray();
            using var cpu=source.MemoryBudget.Reserve(buffer.Description.SizeInBytes+ids.Length*64L,"bounded actual instance readback");
            using var gpu=GroupGpu(service,buffer.Description.SizeInBytes);
            var desc=new BufferDescription{SizeInBytes=buffer.Description.SizeInBytes,Usage=ResourceUsage.Staging,CpuAccessFlags=CpuAccessFlags.Read,
                BindFlags=BindFlags.None,OptionFlags=ResourceOptionFlags.None,StructureByteStride=0};
            using var staging=new D3DBuffer(device,desc);dc.CopyResource(buffer,staging);
            var data=dc.MapSubresource(staging,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
            var bytes=new byte[ids.Length*64];
            try{if(data.DataPointer==IntPtr.Zero)throw new InvalidOperationException("Actual instance map unavailable.");Marshal.Copy(IntPtr.Add(data.DataPointer,proxy.Offset),bytes,0,bytes.Length);}
            finally{dc.UnmapSubresource(staging,0);}
            if(!bytes.AsSpan().SequenceEqual(MemoryMarshal.AsBytes(matrices.AsSpan())))
                throw new InvalidOperationException("Actual GPU vertex buffer matrix bytes differ from exact source/GUID expectation.");
            checkedParts++;
        }
        if(witnessed.Count!=plan.Entries.Length||checkedParts==0)throw new InvalidOperationException("Not every selected exact occurrence has a real GPU buffer witness.");
        return checkedParts;
    }
}
