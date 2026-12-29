using System.IO;
using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Desktop;
using Deviant.Formats.Scenes;

internal static partial class Program
{
    private static int RunEventTargetMarkers(string index,string root)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>
        {
            try
            {
                SQLitePCL.Batteries_V2.Init();
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));var token=timeout.Token;
                var archive=await new ArchiveReader().OpenAsync(index,cancellationToken:token);
                if(archive.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4") throw new InvalidOperationException("Unexpected source revision");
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
                await using var view=new SceneView();
                await view.LoadAsync(scenes,token);view.Viewport.SetService(service);
                int loads=0,passes=0;
                void Check(bool valid,string message){if(!valid)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);passes++;}
                const BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
                T Named<T>(string name) where T:FrameworkElement=>(T)view.FindName(name);
                var field=typeof(AssetViewport).GetField("eventTargetOrigins",F)!;
                IReadOnlyList<StoredEventTargetOrigin> Active()=>(IReadOnlyList<StoredEventTargetOrigin>)field.GetValue(view.Viewport)!;
                var build=typeof(SceneView).GetMethod("BuildEventTargetOrigins",BindingFlags.Static|BindingFlags.NonPublic)!;
                IReadOnlyList<StoredEventTargetOrigin> Build(SceneSectionDocument doc,SceneEventInspection inspection,SceneEventInspectionRow row,SceneEventTarget? selected,GeometryBounds bounds)=>
                    (IReadOnlyList<StoredEventTargetOrigin>)build.Invoke(null,[doc,inspection,row,selected,bounds])!;
                view.RenderProvider=(request,progress,ct)=>throw new InvalidOperationException("Expected ordinary streaming scene path");
                view.StreamingRenderProvider=(request,progress,publish,ct)=>{loads++;return renderer.LoadAsync(request with{AllowLargeData=true,MaximumPreviewDimension=64},progress,ct,publish);};
                var scene=await scenes.LoadAsync(new(archive.IndexContentId,64905),token);
                await (Task)typeof(SceneView).GetMethod("LoadSceneStructureAsync",F)!.Invoke(view,[scene.Descriptor.Identity,token])!;
                var toggle=Named<CheckBox>("ShowEventTargetOrigins");var status=Named<TextBlock>("EventTargetOriginStatus");
                var events=Named<ListBox>("SceneEventRows");var targets=Named<ListBox>("SceneEventTargets");
                Check(toggle.IsChecked==false&&Active().Count==0,"default opt-in off");
                await view.ReadSceneEventsAsync(token);events.SelectedIndex=2;targets.SelectedIndex=0;toggle.IsChecked=true;
                Check(Active().Count==0&&status.Text.Contains("whole-scene"),"structure only has no marker");
                await view.LoadRegionAsync(token,SceneRenderScope.Scene,64);
                var source=view.CurrentRenderSnapshot??throw new InvalidOperationException("No actual snapshot");
                var doc=(SceneSectionDocument)typeof(SceneView).GetField("eventDocument",F)!.GetValue(view)!;
                var inspection=view.CurrentEvents!;
                var row=inspection.Events[2];
                var expected=Build(doc,inspection,row,row.Targets[0],source.Region);
                Console.WriteLine($"ACTUAL whole-scene bounds {source.Region.Minimum} -> {source.Region.Maximum}; eligible={expected.Count}; loads={loads}");
                Check(expected.Count>0&&Active().SequenceEqual(expected),"actual selected CYCLO event publishes in-range exact target-origin markers");
                Check(expected.All(m=>row.Targets.Any(t=>t.Entity==m.Entity&&t.Node==m.Node))&&expected.Count<=16&&expected[0].Selected,"typed root metadata and selected target identity");
                foreach(var marker in expected) Console.WriteLine($"MARKER {marker.Entity.MemberPath} {marker.Node.MemberPath} {marker.Position}");
                var probeCamera=new HelixToolkit.Wpf.SharpDX.PerspectiveCamera
                { Position=new(0,150,-20),LookDirection=new(0,-150,0),UpDirection=new(0,0,-1),NearPlaneDistance=.1,FarPlaneDistance=1000,FieldOfView=45 };
                var projected=SceneEventTargetOverlay.Project(expected,
                    HelixToolkit.Wpf.SharpDX.CameraExtensions.GetViewProjectionMatrix3D(probeCamera,800d/600),new(800,600));
                Check(projected.Count==expected.Count&&projected.All(m=>float.IsFinite((float)m.Point.X)&&float.IsFinite((float)m.Point.Y)),
                    "actual real origins project from a separate test camera, without moving viewport camera");
                var camera=view.Viewport.Viewport.Camera;
                var before=loads;
                events.SelectedIndex=3;targets.SelectedIndex=1;
                Check(Active().Count>0&&ReferenceEquals(view.CurrentRenderSnapshot,source)&&ReferenceEquals(view.Viewport.Viewport.Camera,camera)&&loads==before,"changing event/target does not reload or replace camera");
                toggle.IsChecked=false;Check(Active().Count==0,"turn off clears markers");
                toggle.IsChecked=true;
                Check(Active().Count>0,"toggle restores current qualified markers");
                var requestField=typeof(SceneView).GetField("lastSuccessfulSceneRenderRequest",F)!;
                var refresh=typeof(SceneView).GetMethod("RefreshEventTargetOrigins",F)!;
                var realRequest=(SceneRenderRequest)requestField.GetValue(view)!;
                try
                {
                    requestField.SetValue(view,realRequest with{Scope=SceneRenderScope.Branch});refresh.Invoke(view,null);
                    Check(Active().Count==0&&status.Text.Contains("whole-scene"),"branch request cannot present root scene origins");
                    requestField.SetValue(view,null);refresh.Invoke(view,null);
                    Check(Active().Count==0,"stale missing successful render request clears");
                }
                finally { requestField.SetValue(view,realRequest); refresh.Invoke(view,null); }
                Check(Active().Count>0&&loads==before,"valid completed source restores without load");
                var p=expected[0].Position;
                Check(Build(doc,inspection,row,null,new(p+new Vector3(10000),p+new Vector3(10001))).Count==0,"out-of-region origins omitted");
                Check(Build(doc,inspection,row,null,new(new(float.NaN),Vector3.One)).Count==0,"nonfinite region rejected");
                Check(Build(doc,inspection with{Revision=new("foreign","stamp")},row,null,source.Region).Count==0,"foreign revision rejected");
                Check(Build(doc,inspection,row with{},null,source.Region).Count==0,"foreign row rejected");
                var duplicated=doc with{Hierarchy=doc.Hierarchy with{Nodes=[..doc.Hierarchy.Nodes,doc.Hierarchy.Nodes.Single(n=>n.Identity==expected[0].Node)]}};
                Check(Build(duplicated,inspection,row,null,source.Region).All(m=>m.Node!=expected[0].Node),"ambiguous root node refused");
                var one=expected[0] with{Position=new(0,0,.5f)};
                var clip=SceneEventTargetOverlay.Project([one,one with{Position=new(3,0,.5f)},one with{Position=new(0,0,-1)}],Matrix3D.Identity,new(800,600));
                Check(clip.Count==1&&clip[0].Point==new Point(400,300),"exact D3D in-frame projection; off-screen and behind omitted");
                Check(SceneEventTargetOverlay.Project(Enumerable.Repeat(one,30).ToArray(),Matrix3D.Identity,new(800,600)).Count==16,"projection cap");
                await view.SuspendAsync(true);
                Check(ReferenceEquals(view.CurrentRenderSnapshot,source)&&loads==before,"ordinary retained suspend does not reload");
                await view.ClearRenderingAsync();
                Check(Active().Count==0&&view.CurrentRenderSnapshot is null,"renderer retirement clears marker source");
                Console.WriteLine($"EVENT TARGET ORIGINS checks={passes} peak={budget.PeakBytes}");
                exit=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally{app.Shutdown(exit);}
        });app.Run();return exit;
    }
}