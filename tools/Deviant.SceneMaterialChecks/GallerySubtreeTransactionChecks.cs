using System.Collections;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Desktop;
using HelixToolkit.SharpDX;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.SharpDX.Model.Scene;
using HelixToolkit.Wpf.SharpDX;
using SharpDX.Direct3D11;
using Matrix=System.Numerics.Matrix4x4;
using D3DBuffer=SharpDX.Direct3D11.Buffer;

internal static class GallerySubtreeTransactionChecks
{
    private const BindingFlags F=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hwnd,int command);
    private static void CheckOffscreen(IntPtr hwnd)=>typeof(RendererFenceChecks).GetMethod("CheckOffscreen",F)!.Invoke(null,[hwnd]);
    private static object Get(object o,string name)=>o.GetType().GetProperty(name,F)!.GetValue(o)!;
    private static int Generation(AssetViewportService service)=>(int)typeof(AssetViewportService).GetProperty("DeviceGeneration",F)!.GetValue(service)!;
    private static IDisposable Gpu(AssetViewportService service,long bytes)=>(IDisposable)typeof(AssetViewportService).GetMethod("ReserveGpu",F)!.Invoke(service,[bytes,"fixture GPU matrix readback"])!;
    private sealed class FakeLease(Action release):IDisposable{public void Dispose()=>release();}

    public static int Run(string idx,string scratch)
    {
        int exit=1;var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>
        {
            HwndSource? window=null;AssetViewport? view=null;AssetViewportService? service=null;
            try
            {
                int passes=0;void Check(bool value,string label){if(!value)throw new InvalidOperationException(label);Console.WriteLine("PASS "+label);passes++;}
                HelperChecks(Check);
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var token=timeout.Token;
                SQLitePCL.Batteries_V2.Init();
                var archive=await new ArchiveReader().OpenAsync(idx,cancellationToken:token);
                if(archive.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")
                    throw new InvalidOperationException("Unexpected actual archive revision.");
                var budget=new AssetMemoryBudget(2L*1024*1024*1024);
                using var cache=new CacheManager(Path.Combine(scratch,"settings"),new CacheSettings(Path.Combine(scratch,"cache"),256L*1024*1024));
                var aliases=new AliasStore(Path.Combine(scratch,"library"));
                await using var shared=new CatalogReferenceProvider(archive,budget);
                await using var catalogs=new TextureCatalogSession(archive,new(archive.IndexContentId,archive.PhysicalSourceStamp),referenceProvider:shared);
                using var pause=catalogs.PauseBackgroundDiscovery();
                await using var textures=new NativeTextureSession(catalogs);
                await using var scenes=await SceneCatalogSession.OpenAsync(archive,cache,aliases,token:token);
                var models=new NativeModelSession(textures,budget);
                await using var renderer=new SceneRenderSession(archive,models,budget,null);
                var section=await scenes.LoadAsync(new(archive.IndexContentId,136772),token);
                using var gallery=await renderer.LoadAsync(new(section,section.Result.Value!.CatalogInstances.First().Identity,
                    new(new(-1),new(1)),SceneRenderScope.Scene){AllowLargeData=true,MaximumPreviewDimension=64},token:token);
                await renderer.VerifyResidentAsync(gallery,token);
                var galleryKey=gallery.Hierarchy.Single(n=>n.Node.Ordinal==136776&&n.Node.MemberPath=="dc-object/551/2002/519159"&&
                    n.Key.Contains(":136774:dc-object/4/2207/44681>",StringComparison.Ordinal)).Key;
                var galleryPlan=SceneSubtreePreviewPlanner.Create(gallery,gallery.Revision,galleryKey,new(.5f,.2f,-.3f),new(3,-5,11),new(1.02f,.99f,1.01f),token);
                Check(galleryPlan.Entries.Length==6&&galleryPlan.Entries.Select(e=>e.GeometryKey).Distinct().Count()==6&&gallery.Occurrences.Count==335,"exact existing Gallery six-group plan, no alternate scene");
                int x=checked(GetSystemMetrics(76)+GetSystemMetrics(78)+512),y=checked(GetSystemMetrics(77)+GetSystemMetrics(79)+512);
                if(GetSystemMetrics(78)<=0||GetSystemMetrics(79)<=0)throw new InvalidOperationException("Physical virtual screen unavailable.");
                var param=new HwndSourceParameters("Deviant offscreen subtree transaction fixture",256,256)
                {PositionX=x,PositionY=y,WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000000|0x80};
                window=new HwndSource(param);CheckOffscreen(window.Handle);
                view=new AssetViewport();service=new AssetViewportService();service.SetGpuMaximum(512L*1024*1024);
                view.SetService(service);window.RootVisual=view;_=ShowWindow(window.Handle,4);CheckOffscreen(window.Handle);
                var method=typeof(AssetViewport).GetMethod("SetSubtreePreviewAsync",F)!;
                SceneSubtreePreviewPlan? Active()=>(SceneSubtreePreviewPlan?)typeof(AssetViewport).GetProperty("ActiveSubtreePreview",F)!.GetValue(view);
                Task Apply(RenderAssetSnapshot source,SceneSubtreePreviewPlan plan,bool reset,CancellationToken ct)=>(Task)method.Invoke(view,[source,plan,reset,ct])!;
                async Task Load(RenderAssetSnapshot source)
                {
                    await view.LoadSnapshotAsync(source,token);await view.CompleteSnapshotAsync(source,token);
                    var until=System.Diagnostics.Stopwatch.StartNew();
                    while(view.IsStreamingMaterials){if(until.Elapsed>TimeSpan.FromSeconds(15))throw new TimeoutException("Scene materials not idle.");await Task.Delay(60,token);}
                    CheckOffscreen(window.Handle);
                    if(!view.Viewport.IsLoaded||!view.Viewport.IsVisible||view.Viewport.RenderHost is not {IsRendering:true})
                        throw new InvalidOperationException("Actual offscreen render host unavailable.");
                }
                using(var synthetic=Synthetic())
                {
                    await Load(synthetic);
                    var camera=new OrthographicCamera{Position=new(0,0,10),LookDirection=new(0,0,-10),UpDirection=new(0,1,0),Width=8,NearPlaneDistance=.1,FarPlaneDistance=100};
                    view.Viewport.Camera=camera;if(view.FindName("InspectionMode") is ComboBox mode)mode.SelectedIndex=1;
                    var probes=new Vector3[]{new(-2,1,0),new(2,1,0),new(-2,-1,0),new(2,-1,0)};
                    var projection=CameraExtensions.GetViewProjectionMatrix3D(camera,1);
                    var centers=probes.Select(v=>{var q=projection.Transform(new System.Windows.Media.Media3D.Point3D(v.X,v.Y,v.Z));return new Point((q.X+1)*128,(1-q.Y)*128);}).ToArray();
                    var expected=new Point[]{new(64,96),new(192,96),new(64,160),new(192,160)};
                    Check(centers.Zip(expected).All(pair=>(pair.First-pair.Second).Length<.5),"exact projected synthetic ROI agrees with known control");
                    var plan=SceneSubtreePreviewPlanner.Create(synthetic,synthetic.Revision,synthetic.Hierarchy.Single(n=>n.ParentKey is null).Key,new(0,-2,0),Vector3.Zero,Vector3.One,token);
                    var baseline=await Witness(view,service,synthetic,plan,false,()=>true,centers,null,token,settle:true,probes:probes);
                    Check(baseline.Count>=2,"synthetic actual GPU buffer encoding and old pixel witness");
                    var beforeBytes=synthetic.MemoryBudget.UsedBytes;var beforeGpu=service.GpuBytes;
                    int OwnedLeases()=>((IList)typeof(AssetViewport).GetField("leases",F)!.GetValue(view)!).Count;
                    var beforeOwned=OwnedLeases();
                    using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{await Apply(synthetic,plan,false,cancel.Token);throw new Exception("Canceled apply accepted");}catch(OperationCanceledException){Check(Active() is null&&synthetic.MemoryBudget.UsedBytes==beforeBytes&&service.GpuBytes==beforeGpu,"actual pre-cancel leaves old viewport/ledger");}}
                    service.SetGpuMaximum(service.GpuBytes+1);
                    await WaitReady(view,token);
                    try{await Apply(synthetic,plan,false,token);throw new Exception("Late GPU pressure accepted");}
                    catch(Exception error) when(error is InvalidOperationException or ArchiveException)
                    {Check(Active() is null&&OwnedLeases()==beforeOwned&&synthetic.MemoryBudget.UsedBytes<=beforeBytes&&service.GpuBytes<=beforeGpu,"actual insufficient whole-group GPU admission leaves old viewport/owned ledger");}
                    finally{service.SetGpuMaximum(512L*1024*1024);}
                    await Witness(view,service,synthetic,plan,false,()=>true,centers,null,token,settle:true,probes:probes);
                    using(var afterCommitCancel=new CancellationTokenSource())
                    {
                        var first=Witness(view,service,synthetic,plan,true,()=>ReferenceEquals(Active(),plan),centers,afterCommitCancel,token,probes:probes);
                        await Apply(synthetic,plan,false,afterCommitCancel.Token);var committed=await first;
                        Check(afterCommitCancel.IsCancellationRequested&&ReferenceEquals(Active(),plan)&&committed.Stamp>baseline.Stamp,"actual post-publication cancel settles committed whole-group frame");
                    }
                    await WaitReady(view,token);
                    var back=Witness(view,service,synthetic,plan,false,()=>Active() is null,centers,null,token,probes:probes);
                    await Apply(synthetic,plan,true,token);await back;Check(Active() is null,"synthetic first reset actual matrices and pixels");
                    await view.UnloadAsync();
                }
                await Load(gallery);
                view.Viewport.EnableRenderFrustum=false; // test-owned host only: qualify actual selected buffers even if assets are occluded.
                var lo=galleryPlan.Entries.Select(e=>e.BeforeBounds.Minimum).Aggregate(Vector3.Min);var hi=galleryPlan.Entries.Select(e=>e.BeforeBounds.Maximum).Aggregate(Vector3.Max);
                var center=(lo+hi)*.5f;float span=Math.Max(2,Math.Max(hi.X-lo.X,Math.Max(hi.Y-lo.Y,hi.Z-lo.Z)))*3;
                view.Viewport.Camera=new OrthographicCamera{Position=new(center.X,center.Y,center.Z+span),LookDirection=new(0,0,-span),UpDirection=new(0,1,0),Width=span,NearPlaneDistance=.01,FarPlaneDistance=span*100};
                var oldFrame=await Witness(view,service,gallery,galleryPlan,false,()=>true,null,null,token,settle:true);
                Check(oldFrame.Count>=6,"actual Gallery all selected material leases/parts and baseline GPU buffers qualified");
                var actualFirst=Witness(view,service,gallery,galleryPlan,true,()=>ReferenceEquals(Active(),galleryPlan),null,null,token);
                await Apply(gallery,galleryPlan,false,token);var newFrame=await actualFirst;
                Check(newFrame.Stamp>oldFrame.Stamp&&newFrame.Count==oldFrame.Count&&ReferenceEquals(Active(),galleryPlan),"actual Gallery first committed frame reads all six source groups and unaffected visible rows");
                await WaitReady(view,token);
                var actualReset=Witness(view,service,gallery,galleryPlan,false,()=>Active() is null,null,null,token);
                await Apply(gallery,galleryPlan,true,token);var resetFrame=await actualReset;
                Check(resetFrame.Stamp>newFrame.Stamp&&resetFrame.Count==oldFrame.Count&&Active() is null,"actual Gallery first reset exact GPU words");
                Check(SceneSubtreePreviewPlanner.IsCurrent(galleryPlan,gallery,gallery.Revision,token),"actual Gallery source immutable throughout transaction");
                CheckOffscreen(window.Handle);await view.UnloadAsync();
                Console.WriteLine($"SUBTREE TRANSACTION checks={passes}; CPU peak={budget.PeakBytes}; host offscreen, no visibility claim for occluded real assets.");
                exit=0;
            }
            catch(Exception error){Console.Error.WriteLine("Subtree transaction not qualified: "+error);}
            finally
            {
                try{if(view is not null)await view.DisposeAsync();}catch(Exception error){Console.Error.WriteLine("Viewport retirement: "+error.Message);exit=1;}
                try{window?.Dispose();service?.Dispose();}catch(Exception error){Console.Error.WriteLine("Host retirement: "+error.Message);exit=1;}
                app.Shutdown(exit);
            }
        });
        app.Run();return exit;
    }

    private static void HelperChecks(Action<bool,string> check)
    {
        var helper=typeof(AssetViewport).Assembly.GetType("Deviant.Desktop.SceneSubtreePublication",true)!;
        var admission=helper.GetMethod("ReserveAll",F)!;var publish=helper.GetMethod("PublishAll",F)!;
        int held=0;Func<IDisposable> one=()=>{held++;return new FakeLease(()=>held--);};
        try{admission.Invoke(null,[new Func<IDisposable>[] {one,one,()=>throw new InvalidOperationException("late admission")}]);throw new Exception("Late failure not refused");}
        catch(TargetInvocationException){check(held==0,"late admission releases every prior prepared lease before publication");}
        var a=new[]{1,2};
        try{publish.Invoke(null,[new Action[]{()=>a[0]=11,()=>{a[1]=22;throw new InvalidOperationException("second setter");}},
            new Action[]{()=>a[0]=1,()=>a[1]=2},(Func<bool>)(()=>false),(Func<bool>)(()=>a.SequenceEqual(new[]{1,2}))]);throw new Exception("Second setter accepted");}
        catch(TargetInvocationException e){check(a.SequenceEqual(new[]{1,2})&&(bool)Get(e.InnerException!,"RollbackVerified"),"second setter which mutates then fails restores all old values");}
        try{publish.Invoke(null,[new Action[]{()=>a[0]=11,()=>throw new InvalidOperationException("setter")},
            new Action[]{()=>throw new InvalidOperationException("rollback"),()=>a[1]=2},(Func<bool>)(()=>false),(Func<bool>)(()=>false)]);throw new Exception("Broken rollback accepted");}
        catch(TargetInvocationException e){check(!(bool)Get(e.InnerException!,"RollbackVerified"),"uncertain rollback disposition requires retirement");}
    }

    private static RenderAssetSnapshot Synthetic()
    {
        var revision=new SourceRevision("subtree-transaction-fixture","synthetic");var budget=new AssetMemoryBudget(64L*1024*1024);
        ResourceIdentity Id(uint type,uint id)=>new(revision.IndexContentId,1,$"dc-object/{id}/{type}/{id}");
        var owner=Id(2207,1);var parent=Id(2002,2);var nodes=new[]{Id(2002,3),Id(2002,4)};var entities=new[]{Id(2009,5),Id(2009,6)};
        var path=new[]{owner};string Key(ResourceIdentity id)=>owner.Key+">"+id.Key;
        var primitive=new MeshPrimitive("triangle",PrimitiveTopology.Triangles,[new(-.7f,-.5f,0),new(.7f,-.5f,0),new(0,.7f,0)],[0,1,2],
            IndexElementFormat.UInt16,[],[Vector3.UnitZ,Vector3.UnitZ,Vector3.UnitZ],TextureCoordinates:[[Vector2.Zero,Vector2.UnitX,Vector2.UnitY]],
            Bounds:new(new(-.7f,-.5f,0),new(.7f,.7f,0)));
        var geometry=new GeometryAsset(new("fixture","1"),[],[primitive],new Dictionary<string,string>());
        var meshes=new[]{new RenderMesh(Id(2130,7),0,geometry),new RenderMesh(Id(2130,8),0,geometry)};
        var rows=Enumerable.Range(0,2).Select(i=>
        {
            float x=i==0?-2:2;var world=Matrix.CreateTranslation(x,1,0);
            return new RenderOccurrence(Key(entities[i]),entities[i],nodes[i],"fixture",meshes[i].Key,world,
                new(new(x-.7f,.5f,0),new(x+.7f,1.7f,0)),path);
        }).ToArray();
        var tree=new[]{new RenderHierarchyNode(Key(parent),null,parent,"fixture parent",Matrix.Identity,Matrix.Identity,null,[])}
            .Concat(rows.Select(r=>new RenderHierarchyNode(Key(r.Node),Key(parent),r.Node,"fixture",r.World,r.World,r.Key,[]))).ToArray();
        return new(revision,meshes.ToDictionary(m=>m.Key),rows,new Dictionary<ResourceIdentity,RenderMaterial>(),
            new(new(-4,-4,-1),new(4,4,1)),[],tree,new(2,2,0,2,1,1),[new("fixture",0,1)],budget);
    }

    private sealed record WitnessFrame(TimeSpan Stamp,int Count);
    private static bool Ready(AssetViewport view)=>!(bool)typeof(AssetViewport).GetField("materialResidencyRunning",F)!.GetValue(view)!&&
        (int)typeof(AssetViewport).GetField("materialResidencyDirty",F)!.GetValue(view)! ==0&&
        (int)typeof(AssetViewport).GetField("materialFramesPending",F)!.GetValue(view)! ==0&&
        !((DispatcherTimer)typeof(AssetViewport).GetField("cameraPriorityTimer",F)!.GetValue(view)!).IsEnabled;
    private static async Task WaitReady(AssetViewport view,CancellationToken token)
    {
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        while(!Ready(view)){if(elapsed.Elapsed>TimeSpan.FromSeconds(6))throw new TimeoutException("Material/camera baseline not idle.");view.Viewport.InvalidateRender();await Task.Delay(30,token);}
    }
    private static async Task<WitnessFrame> Witness(AssetViewport view,AssetViewportService service,RenderAssetSnapshot source,SceneSubtreePreviewPlan plan,
        bool changed,Func<bool> state,Point[]? centers,CancellationTokenSource? cancelAfterPublication,CancellationToken token,bool settle=false,Vector3[]? probes=null)
    {
        var viewport=view.Viewport;var host=viewport.RenderHost??throw new InvalidOperationException("No actual frame host.");
        int generation=Generation(service);var dispatcher=view.Dispatcher;var expectedStamp=host.RenderContext?.TimeStamp??TimeSpan.Zero;
        var completion=new TaskCompletionSource<WitnessFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        int consecutive=0;TimeSpan previous=expectedStamp;
        void Rendered(object? sender,EventArgs args)
        {
            if(completion.Task.IsCompleted||!state())return;
            try
            {
                if(!dispatcher.CheckAccess()||!ReferenceEquals(viewport.RenderHost,host)||Generation(service)!=generation||
                    host.RenderContext is not {} context||context.TimeStamp<=expectedStamp)
                    throw new InvalidOperationException("No actual newer owning render frame.");
                if(context.TimeStamp<=previous)throw new InvalidOperationException("Repeated render frame timestamp.");
                previous=context.TimeStamp;
                if(settle&&!Ready(view)){consecutive=0;Console.WriteLine($"BASELINE candidate {previous.Ticks}: camera/material work pending");return;}
                if(probes is not null&&centers is not null)
                {
                    var vp=context.ViewMatrix*context.ProjectionMatrix;
                    bool cameraCurrent=probes.Zip(centers).All(pair=>{var p=Vector4.Transform(new Vector4(pair.First,1),vp);return p.W!=0&&Math.Abs((p.X/p.W+1)*128-pair.Second.X)<.5&&Math.Abs((1-p.Y/p.W)*128-pair.Second.Y)<.5;});
                    if(!cameraCurrent){if(!settle)throw new InvalidOperationException("First committed/reset frame camera not exact.");consecutive=0;Console.WriteLine($"BASELINE candidate {previous.Ticks}: actual camera projection pending");return;}
                }
                int parts=CheckBuffers(view,host,service,source,plan,changed);
                if(centers is not null)
                {
                    var sample=typeof(RendererFenceChecks).GetMethod("ReadFrame",F)!.Invoke(null,[host,centers,service,source.MemoryBudget,Environment.CurrentManagedThreadId])!;
                    int oldL=(int)Get(sample,"OldLeft"),oldR=(int)Get(sample,"OldRight"),newL=(int)Get(sample,"NewLeft"),newR=(int)Get(sample,"NewRight");
                    Console.WriteLine($"PIXELS stamp={context.TimeStamp.Ticks} old={oldL}/{oldR} new={newL}/{newR} settle={settle}");
                    if(changed?oldL>2||oldR>2||newL<20||newR<20:oldL<20||oldR<20||newL>2||newR>2)
                    {if(!settle)throw new InvalidOperationException("Actual synthetic first-frame pixels mixed or incorrect.");consecutive=0;return;}
                }
                if(settle&&++consecutive<2){Console.WriteLine($"BASELINE candidate {previous.Ticks}: exact GPU witness 1/2");return;}
                cancelAfterPublication?.Cancel();
                Console.WriteLine($"GPU FRAME stamp={context.TimeStamp.Ticks} selectedParts={parts} changed={changed}");
                completion.TrySetResult(new(context.TimeStamp,parts));
            }
            catch(Exception error){completion.TrySetException(error);}
        }
        viewport.OnRendered+=Rendered;
        try
        {
            viewport.InvalidateRender();var elapsed=System.Diagnostics.Stopwatch.StartNew();
            while(!completion.Task.IsCompleted)
            {if(elapsed.Elapsed>TimeSpan.FromSeconds(6))throw new TimeoutException("No actual qualified GPU instance-buffer frame.");await Task.Delay(30,token);viewport.InvalidateRender();}
            return await completion.Task;
        }
        finally{viewport.OnRendered-=Rendered;}
    }

    private static int CheckBuffers(AssetViewport view,IRenderHost host,AssetViewportService service,RenderAssetSnapshot source,SceneSubtreePreviewPlan plan,bool changed)
    {
        var selected=plan.Entries.ToDictionary(e=>e.Key);var geometry=plan.Entries.Select(e=>e.GeometryKey).ToHashSet(StringComparer.Ordinal);
        var parts=(IList)typeof(AssetViewport).GetField("parts",F)!.GetValue(view)!;
        var keys=(Dictionary<Guid,string>)typeof(AssetViewport).GetField("instanceKeys",F)!.GetValue(view)!;
        var actualRows=source.Occurrences.ToDictionary(r=>r.Key);
        var device=host.Device??throw new InvalidOperationException("No actual render device.");var dc=device.ImmediateContext;
        int checkedParts=0;long total=0;var witnessed=new HashSet<string>(StringComparer.Ordinal);
        foreach(object part in parts)
        {
            if(!geometry.Contains((string?)Get(part,"GeometryKey")??""))continue;
            var model=(InstancingMeshGeometryModel3D)Get(part,"Model");
            var material=Get(part,"MaterialLease");
            if(model.Visibility!=Visibility.Visible||!model.IsHitTestVisible||(bool)Get(material,"SuppressCoverage")||(bool)Get(material,"IsUnavailable"))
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
            using var gpu=Gpu(service,buffer.Description.SizeInBytes);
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