using System.Numerics;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Desktop;
using HelixToolkit.SharpDX;
using HelixToolkit.Wpf.SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Texture2D=SharpDX.Direct3D11.Texture2D;
using Matrix=System.Numerics.Matrix4x4;

/// <summary>One test-owned offscreen, nonactivating render host. No production or user-window changes.</summary>
internal static class RendererFenceChecks
{
    private const int Size=256;
    private const int WsPopup=unchecked((int)0x80000000),WsExNoActivate=0x08000000,WsExToolWindow=0x80;
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect rect,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hwnd,int command);

    private sealed record FrameSample(TimeSpan Stamp,int OldLeft,int OldRight,int NewLeft,int NewRight,int Thread);
    public static int Run()
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>
        {
            HwndSource? window=null;AssetViewport? view=null;AssetViewportService? service=null;
            IRenderHost? host=null;EventHandler? watcher=null;bool paused=false;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));var token=timeout.Token;
            try
            {
                var dispatcher=Dispatcher.CurrentDispatcher;int thread=Environment.CurrentManagedThreadId;
                int x=checked(GetSystemMetrics(76)+GetSystemMetrics(78)+512),y=checked(GetSystemMetrics(77)+GetSystemMetrics(79)+512);
                if(GetSystemMetrics(78)<=0||GetSystemMetrics(79)<=0)throw new InvalidOperationException("Physical virtual screen bounds unavailable.");
                var param=new HwndSourceParameters("Deviant offscreen renderer fence fixture",Size,Size)
                {PositionX=x,PositionY=y,WindowStyle=WsPopup,ExtendedWindowStyle=WsExNoActivate|WsExToolWindow};
                window=new HwndSource(param);
                CheckOffscreen(window.Handle);
                view=new AssetViewport();
                service=new AssetViewportService();service.SetGpuMaximum(64L*1024*1024);
                view.SetService(service);window.RootVisual=view;
                _=ShowWindow(window.Handle,4); // SW_SHOWNOACTIVATE, only our offscreen test-owned HWND.
                CheckOffscreen(window.Handle);
                var budget=new AssetMemoryBudget(64L*1024*1024);
                var revision=new SourceRevision("renderer-fence-fixture","synthetic");
                ResourceIdentity Id(uint native)=>new(revision.IndexContentId,native,$"dc-object/0/2009/{native}");
                var primitive=new MeshPrimitive("triangle",PrimitiveTopology.Triangles,
                    [new(-.7f,-.5f,0),new(.7f,-.5f,0),new(0,.7f,0)],[0,1,2],IndexElementFormat.UInt16,[],
                    [Vector3.UnitZ,Vector3.UnitZ,Vector3.UnitZ],TextureCoordinates:[[Vector2.Zero,Vector2.UnitX,Vector2.UnitY]],
                    Bounds:new(new(-.7f,-.5f,0),new(.7f,.7f,0)));
                var geo=new GeometryAsset(new("fixture","1"),[],[primitive],new Dictionary<string,string>());
                var left=new RenderMesh(Id(1),0,geo);var right=new RenderMesh(Id(2),0,geo);
                RenderOccurrence Occ(RenderMesh mesh,float side)=>new($"fixture-{side}",mesh.Identity,mesh.Identity,"fixture",mesh.Key,
                    Matrix.CreateTranslation(side,1,0),new(new(side-.7f,.5f,0),new(side+.7f,1.7f,0)),[mesh.Identity]);
                using var source=new RenderAssetSnapshot(revision,new Dictionary<string,RenderMesh>{{left.Key,left},{right.Key,right}},
                    [Occ(left,-2),Occ(right,2)],new Dictionary<ResourceIdentity,RenderMaterial>(),new(new(-4,-4,-1),new(4,4,1)),
                    [],[],new(2,2,0,2,1,1),[new("fixture",0,1)],budget);
                await view.LoadSnapshotAsync(source,token);
                token.ThrowIfCancellationRequested();CheckOffscreen(window.Handle);
                var viewport=view.Viewport;
                if(!viewport.IsLoaded||!viewport.IsVisible||viewport.EnableSwapChainRendering||
                    viewport.RenderHost is not IRenderHost actual||!actual.IsRendering||
                    PresentationSource.FromVisual(viewport)!=window)
                    throw new InvalidOperationException("No actual loaded offscreen DPFCanvas render host.");
                host=actual;
                int generation=Generation(service);
                var camera=new OrthographicCamera{Position=new(0,0,10),LookDirection=new(0,0,-10),UpDirection=new(0,1,0),Width=8,NearPlaneDistance=.1,FarPlaneDistance=100};
                viewport.Camera=camera;
                if(view.FindName("InspectionMode") is ComboBox mode)mode.SelectedIndex=1;
                var models=viewport.Items.OfType<InstancingMeshGeometryModel3D>().ToArray();
                if(models.Length!=2||models.Any(m=>m.Instances?.Count!=1||m.InstanceIdentifiers?.Count!=1))
                    throw new InvalidOperationException("Expected exactly two distinct resident mesh instance models.");
                var before=models.Select(m=>m.Instances!.ToArray()).ToArray();
                var ids=models.Select(m=>m.InstanceIdentifiers!.ToArray()).ToArray();
                var replacement=before.Select(a=>a.Select(m=>m*Matrix.CreateTranslation(0,-2,0)).ToArray()).ToArray();
                // Independent exact projected centers; pixel sampling is against real D3D color-buffer bytes.
                var projection=CameraExtensions.GetViewProjectionMatrix3D(camera,1);
                var centers=new[]{Project(new(-2,1,0)),Project(new(2,1,0)),Project(new(-2,-1,0)),Project(new(2,-1,0))};
                Point Project(Vector3 v)
                {
                    var p=projection.Transform(new System.Windows.Media.Media3D.Point3D(v.X,v.Y,v.Z));
                    return new((p.X+1)*Size*.5,(1-p.Y)*Size*.5);
                }
                TaskCompletionSource<FrameSample>? capture=null;int pausedCallbacks=0,callbacks=0;
                Exception? callbackFailure=null;
                watcher=(_,_)=>
                {
                    if(paused)pausedCallbacks++;
                    callbacks++;
                    try
                    {
                        if(!dispatcher.CheckAccess()||Environment.CurrentManagedThreadId!=thread)
                            throw new InvalidOperationException("OnRendered is not on the owning viewport dispatcher.");
                        if(!ReferenceEquals(viewport.RenderHost,host)||Generation(service)!=generation||viewport.IsVisible==false)
                            throw new InvalidOperationException("Render host/device changed during the frame.");
                        var pending=capture;if(pending is null)return;
                        capture=null;
                        pending.TrySetResult(ReadFrame(host,centers,service,budget,thread));
                    }
                    catch(Exception error){callbackFailure=error;capture?.TrySetException(error);}
                };
                viewport.OnRendered+=watcher;
                Task<FrameSample> Next()
                {
                    token.ThrowIfCancellationRequested();
                    if(callbackFailure is not null)throw callbackFailure;
                    var pending=new TaskCompletionSource<FrameSample>(TaskCreationOptions.RunContinuationsAsynchronously);capture=pending;
                    return AwaitFrame(pending);
                }
                async Task<FrameSample> AwaitFrame(TaskCompletionSource<FrameSample> pending)
                {
                    viewport.InvalidateRender();
                    // A request made near the previous frame may be consumed there. Bounded actual frame only.
                    var end=System.Diagnostics.Stopwatch.StartNew();
                    while(!pending.Task.IsCompleted)
                    {
                        if(end.Elapsed>TimeSpan.FromSeconds(5))throw new TimeoutException("No actual offscreen OnRendered color-buffer frame.");
                        if(callbackFailure is not null)throw callbackFailure;
                        await Task.Delay(30,token);viewport.InvalidateRender();
                    }
                    return await pending.Task.WaitAsync(token);
                }
                void Expect(FrameSample f,bool moved,string label)
                {
                    Console.WriteLine($"FRAME {label} stamp={f.Stamp.Ticks} old={f.OldLeft}/{f.OldRight} new={f.NewLeft}/{f.NewRight} thread={f.Thread}");
                    if(moved ? f.OldLeft>2||f.OldRight>2||f.NewLeft<20||f.NewRight<20 :
                        f.OldLeft<20||f.OldRight<20||f.NewLeft>2||f.NewRight>2)
                        throw new InvalidOperationException("Frame pixels do not prove both instances in the expected unmixed positions.");
                }
                var warm=await Next();var baseline=await Next();
                if(baseline.Stamp<=warm.Stamp)throw new InvalidOperationException("Actual frame timestamp not monotonic.");
                Expect(baseline,false,"original");
                async Task<FrameSample> Commit(Matrix[][] matrices,TimeSpan previous)
                {
                    token.ThrowIfCancellationRequested();CheckOffscreen(window.Handle);
                    if(host.IsBusy||!host.IsRendering||!ReferenceEquals(viewport.RenderHost,host)||Generation(service)!=generation)
                        throw new InvalidOperationException("No idle exact render-host fence.");
                    int pre=callbacks;
                    var pending=new TaskCompletionSource<FrameSample>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using(dispatcher.DisableProcessing())
                    {
                        paused=true;host.IsRendering=false;
                        if(host.IsRendering||host.IsBusy||!ReferenceEquals(viewport.RenderHost,host)||Generation(service)!=generation)
                            throw new InvalidOperationException("Render host pause did not establish idle fence.");
                        models[0].Instances=matrices[0];models[1].Instances=matrices[1];
                        if(callbacks!=pre||pausedCallbacks!=0)throw new InvalidOperationException("Intermediate callback during paused publication.");
                        if(!models.Select((m,i)=>m.Instances!.SequenceEqual(matrices[i])&&m.InstanceIdentifiers!.SequenceEqual(ids[i])).All(v=>v))
                            throw new InvalidOperationException("Exact instance matrix/GUID readback failed.");
                        // Arm the actual next-frame sample before resuming the host.
                        capture=pending;paused=false;host.IsRendering=true;
                    }
                    var first=await AwaitFrame(pending);if(first.Stamp<=previous)throw new InvalidOperationException("Completed frame timestamp did not advance.");
                    if(callbackFailure is not null)throw callbackFailure;
                    return first;
                }
                var changed=await Commit(replacement,baseline.Stamp);Expect(changed,true,"first committed");
                var reset=await Commit(before,changed.Stamp);Expect(reset,false,"first reset");
                if(pausedCallbacks!=0||callbackFailure is not null||Generation(service)!=generation)throw new InvalidOperationException("Unexpected callback or device change.");
                CheckOffscreen(window.Handle);
                Console.WriteLine($"PASS genuine D3D readback, unchanged GUIDs, no callbacks during paused two-group update, actual newer frames; callbacks={callbacks}; cpuPeak={budget.PeakBytes}; gpuTracked={service.GpuBytes}");
                exit=0;
            }
            catch(Exception error){Console.Error.WriteLine("Renderer fence not qualified: "+error);}
            finally
            {
                // If the exact fence is not qualified, never retry or display/reposition the host.
                if(view is not null&&watcher is not null)view.Viewport.OnRendered-=watcher;
                if(host is not null&&paused)host.IsRendering=false;
                try{if(view is not null)await view.DisposeAsync();}catch(Exception error){Console.Error.WriteLine("Test viewport retirement: "+error.Message);exit=1;}
                try{window?.Dispose();service?.Dispose();}catch(Exception error){Console.Error.WriteLine("Test host retirement: "+error.Message);exit=1;}
                app.Shutdown(exit);
            }
        });
        app.Run();return exit;
    }

    private static int Generation(AssetViewportService service)=>(int)typeof(AssetViewportService).GetProperty("DeviceGeneration",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(service)!;
    private static void CheckOffscreen(IntPtr hwnd)
    {
        if(hwnd==IntPtr.Zero||GetForegroundWindow()==hwnd||!GetWindowRect(hwnd,out var rect)||MonitorFromRect(ref rect,0)!=IntPtr.Zero||
            !GetClientRect(hwnd,out var client)||client.Right-client.Left!=Size||client.Bottom-client.Top!=Size)
            throw new InvalidOperationException("Test-owned window is not verified nonforeground, offscreen, exact 256x256.");
    }

    private static FrameSample ReadFrame(IRenderHost host,Point[] centers,AssetViewportService service,AssetMemoryBudget budget,int thread)
    {
        if(host.RenderContext is not {} context||host.RenderBuffer?.ColorBuffer?.Resource is not Texture2D color)
            throw new InvalidOperationException("Actual render color texture unavailable.");
        var desc=color.Description;
        int bytes=desc.Format switch{Format.R8G8B8A8_UNorm or Format.B8G8R8A8_UNorm=>4,Format.R16G16B16A16_Float=>8,
            _=>throw new InvalidOperationException("Unqualified actual color texture format: "+desc.Format)};
        if(desc.Width!=Size||desc.Height!=Size||desc.ArraySize!=1||desc.MipLevels!=1)
            throw new InvalidOperationException($"Actual color texture outside exact 256x256 bound: {desc.Width}x{desc.Height}.");
        using var cpu=budget.Reserve(2L*1024*1024,"bounded fence color readback");
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        using var gpu=(IDisposable)typeof(AssetViewportService).GetMethod("ReserveGpu",flags)!.Invoke(service,[2L*1024*1024,"fence readback textures"])!;
        var device=host.Device??throw new InvalidOperationException("Actual render device unavailable.");
        var dc=device.ImmediateContext; // borrowed engine context; never dispose it.
        var single=new Texture2DDescription{Width=Size,Height=Size,ArraySize=1,MipLevels=1,Format=desc.Format,
            SampleDescription=new(1,0),Usage=ResourceUsage.Default,BindFlags=BindFlags.None,CpuAccessFlags=CpuAccessFlags.None,OptionFlags=ResourceOptionFlags.None};
        using var resolved=desc.SampleDescription.Count>1?new Texture2D(device,single):null;
        if(resolved is not null)dc.ResolveSubresource(color,0,resolved,0,desc.Format);
        var stagingDesc=single;stagingDesc.Usage=ResourceUsage.Staging;stagingDesc.CpuAccessFlags=CpuAccessFlags.Read;
        using var staging=new Texture2D(device,stagingDesc);
        dc.CopyResource(resolved??color,staging);
        var mapped=dc.MapSubresource(staging,0,MapMode.Read,SharpDX.Direct3D11.MapFlags.None);
        var pixels=new byte[Size*Size*bytes];
        try
        {
            if(mapped.DataPointer==IntPtr.Zero||mapped.RowPitch<Size*bytes)throw new InvalidOperationException("Invalid D3D row pitch.");
            for(int y=0;y<Size;y++)Marshal.Copy(IntPtr.Add(mapped.DataPointer,y*mapped.RowPitch),pixels,y*Size*bytes,Size*bytes);
        }
        finally{dc.UnmapSubresource(staging,0);}
        Vector3 Color(int x,int y)
        {
            int i=(y*Size+x)*bytes;
            return bytes==4?new(pixels[i]/255f,pixels[i+1]/255f,pixels[i+2]/255f):
                new((float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(pixels,i)),
                    (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(pixels,i+2)),
                    (float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(pixels,i+4)));
        }
        var background=Color(Size/2,Size/2);
        int Count(Point p)
        {
            int x=(int)Math.Round(p.X),y=(int)Math.Round(p.Y);
            if(x<3||x>=Size-3||y<3||y>=Size-3)throw new InvalidOperationException("Projected fixture ROI out of bounds.");
            int count=0;for(int dy=-2;dy<=2;dy++)for(int dx=-2;dx<=2;dx++)
                if(Vector3.Distance(Color(x+dx,y+dy),background)>.08f)count++;
            return count;
        }
        return new(context.TimeStamp,Count(centers[0]),Count(centers[1]),Count(centers[2]),Count(centers[3]),thread);
    }
}