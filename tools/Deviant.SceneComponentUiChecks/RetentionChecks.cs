using System.IO;
using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;
using Deviant.Desktop;
using Deviant.Formats.Models;

internal static partial class Program
{
    // No window is shown. Actual archive-backed section and source extent pins,
    // actual WPF navigation, viewport upload and selection; one finite fixture
    // triangle isolates navigation from expensive whole-scene decode.
    private static int RunRetention(string index,string root)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml")});
        int exit=1;
        Dispatcher.CurrentDispatcher.BeginInvoke(async()=>
        {
            AudioWindow? window=null;
            try
            {
                Directory.CreateDirectory(root);
                using var cache=new CacheManager(Path.Combine(root,"settings"),new CacheSettings(Path.Combine(root,"cache"),128L*1024*1024,1){AssetMemoryMiB=512,AnimatedBackground=false});
                window=new AudioWindow(cache,new AliasStore(Path.Combine(root,"library")));
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var token=timeout.Token;
                int checks=0;
                void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);checks++;}
                const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                object? Get(object obj,string name)=>obj.GetType().GetField(name,flags)!.GetValue(obj);
                object? Invoke(object obj,string name,params object?[] values)=>obj.GetType().GetMethod(name,flags)!.Invoke(obj,values);
                Task Drain()=> (Task)Get(window,"sceneNavigationDrain")!;
                await window.OpenArchiveAsync(index,token);
                Check(window.IsWorkspaceValidated,"real workspace index admitted");
                var source=await ReadSection(window.CurrentSession!.Snapshot,64905,token);
                window.SceneSessionFactory=(snap,c,a,o,ct)=>Task.FromResult<ISceneCatalogSession>(new ActualSectionFixture(snap,source));
                await window.OpenHomeViewAsync("scenes",token);
                var view=window.SceneBrowser;
                await (Task)Invoke(view,"LoadSceneStructureAsync",source.Descriptor.Identity,token)!;
                await (Task)Invoke(window,"EnsureSceneRendererAsync",token)!;
                await (Task)Invoke(window,"EnsureViewportServiceAsync",token)!;
                var budget=window.RenderMemoryBudget!;
                var association=source.EntitiesByNode.First(row=>row.Value.Count>0);
                var identity=association.Key;var entity=association.Value[0].Identity;
                var path=new[]{source.Result.Value!.CatalogInstances[0].Identity};
                var extent=new DecodedExtent(identity,0,64);
                var material=new ResourceReference(IdentifierNamespace.Native,"2",identity,2133);
                var bounds=new NativeMeshBounds(new float[12],Vector4.Zero,extent);
                var part=new NativeMeshPart(0,0,0,0,0,3,0,0,3,0,[],material,0,extent,0,bounds,extent);
                var metadata=new NativeMeshDataDocument(identity,1,extent,
                    [new NativeVertexBuffer(3,0,[new(0x00020001,extent),new(0x04050000,extent)],[new(4,null),new(12,null),new(0,null),new(0,null)])],
                    [3],[new(0,0,[part],0,0,bounds)],0,[],null,0,"fixture",0,null,0,0,0,extent,0,[]);
                var data=new byte[64];BitConverter.GetBytes((ushort)1).CopyTo(data,2);BitConverter.GetBytes((ushort)2).CopyTo(data,4);
                BitConverter.GetBytes(1f).CopyTo(data,40);BitConverter.GetBytes(1f).CopyTo(data,56);
                var geometry=new NativeMeshGeometryDecoder().Decode(metadata,data,0);
                var mesh=new RenderMesh(identity,0,geometry);
                var occurrence=new RenderOccurrence(string.Join(">",path.Select(row=>row.Key).Append(entity.Key)),entity,identity,"Retention fixture",mesh.Key,Matrix4x4.Identity,new(Vector3.Zero,Vector3.One),path);
                var hierarchy=new RenderHierarchyNode(string.Join(">",path.Select(row=>row.Key).Append(identity.Key)),null,identity,"Retention fixture",Matrix4x4.Identity,Matrix4x4.Identity,occurrence.Key,[]);
                // Deliberately synthetic repetition of the same mesh and native NODE/ENTITY in a distinct owner path.
                var otherPath=new[]{source.Result.Value.CatalogInstances[1].Identity};
                var sibling=occurrence with { Key=string.Join(">",otherPath.Select(row=>row.Key).Append(entity.Key)),
                    InstancePath=otherPath,World=Matrix4x4.CreateTranslation(10,0,0),WorldBounds=new(new(10,0,0),new(11,1,1)) };
                var siblingHierarchy=hierarchy with { Key=string.Join(">",otherPath.Select(row=>row.Key).Append(identity.Key)),
                    World=sibling.World,OccurrenceKey=sibling.Key };
                var extents=source.Result.Extents.ToArray();
                var policy=typeof(SceneView).Assembly.GetType("Deviant.Desktop.SceneOccurrencePreview",true)!;
                var leaf=policy.GetMethod("FindLeaf",BindingFlags.Static|BindingFlags.NonPublic)!;
                var extraEntity=source.Result.Value.Entities.First(row=>row.Identity!=entity).Identity;
                var sameNodeSecondMesh=occurrence with { Key=string.Join(">",path.Select(row=>row.Key).Append(extraEntity.Key)),Entity=extraEntity };
                using(var ambiguous=new RenderAssetSnapshot(source.Result.Revision,new Dictionary<string,RenderMesh>{{mesh.Key,mesh}},
                    [occurrence,sameNodeSecondMesh],new Dictionary<ResourceIdentity,RenderMaterial>(),new(Vector3.Zero,Vector3.One),[],[hierarchy],new(2,2,0,1,1,1),extents,budget))
                    Check(leaf.Invoke(null,[ambiguous,occurrence.Key]) is null,"same NODE plus same owner path with multiple meshes is not a single leaf preview");
                RenderAssetSnapshot MakeSnapshot()=>new(source.Result.Revision,new Dictionary<string,RenderMesh>{{mesh.Key,mesh}},[occurrence,sibling],new Dictionary<ResourceIdentity,RenderMaterial>(),new(Vector3.Zero,new(11,1,1)),[],[hierarchy,siblingHierarchy],new(2,2,0,1,1,2),extents,budget,[budget.Reserve(4096,"retention fixture")]);
                var snapshot=MakeSnapshot();
                int loads=0,expectedLoads=1;
                view.RenderProvider=(request,progress,ct)=>throw new InvalidOperationException("Unexpected nonstreamed reload");
                view.StreamingRenderProvider=async(request,progress,publish,ct)=>{if(++loads!=expectedLoads)throw new InvalidOperationException("Scene unexpectedly reloaded");await publish(snapshot,ct);return snapshot;};
                view.SetRegion(new(Vector3.Zero,Vector3.One));
                await view.LoadRegionAsync(token,SceneRenderScope.Scene);
                Check(ReferenceEquals(view.CurrentRenderSnapshot,snapshot)&&view.Viewport.RenderedPartCount==2,"actual WPF uploaded shared fixture mesh in two distinct owner placements");
                view.SelectMeshes([new RenderMeshSelection(occurrence.Key)]);
                async Task ApplyPreview()
                {
                    ((TextBox)view.FindName("TransformPreviewPosition")).Text="3 2 1";
                    await (Task)Invoke(view,"ChangeTransformPreviewAsync",false)!;
                    Check(Get(view.Viewport,"previewOccurrenceKey")?.ToString()==occurrence.Key,"temporary preview active before navigation");
                    var resident=(Dictionary<string,RenderOccurrence>)Get(view.Viewport,"occurrences")!;
                    var rows=(System.Collections.IList)Get(view.Viewport,"parts")!;
                    var renderPart=rows.Cast<object>().Single();var visual=renderPart.GetType().GetProperty("Model")!.GetValue(renderPart)!;
                    var matrices=((IEnumerable<Matrix4x4>)visual.GetType().GetProperty("Instances")!.GetValue(visual)!).ToArray();
                    Check(resident[occurrence.Key].World==Matrix4x4.CreateTranslation(3,2,1)&&resident[sibling.Key]==sibling&&
                        matrices.Contains(resident[occurrence.Key].World)&&matrices.Contains(sibling.World)&&matrices.Length==2,
                        "shared mesh and NODE different InstancePath: exact instance moved, sibling unchanged");
                }
                await ApplyPreview();
                var camera=view.Viewport.Viewport.Camera as HelixToolkit.Wpf.SharpDX.PerspectiveCamera ?? throw new InvalidOperationException("No viewport camera");
                camera.Position=new(7,9,11);camera.LookDirection=new(-1,-2,-3);camera.UpDirection=new(0,1,0);camera.FieldOfView=51;
                var position=camera.Position;var direction=camera.LookDirection;var selected=view.Viewport.SelectedMeshes.ToArray();
                var sceneSession=view.CurrentSession;var section=view.CurrentSection;var renderer=Get(window,"sceneRenderer");var parts=Get(view.Viewport,"parts");
                var model=(object)((System.Collections.IList)parts!)[0]!;
                await window.OpenHomeViewAsync("records",token);await Drain();
                Check(ReferenceEquals(Get(window,"parkedScene"),snapshot)&&ReferenceEquals(view.CurrentRenderSnapshot,snapshot),"records parks exact resident view");
                Invoke(window,"CheckParkedScene",null,EventArgs.Empty);
                Check(ReferenceEquals(Get(window,"parkedScene"),snapshot),"timer check never evicts within limit");
                Invoke(window,"ShowBrowse","buffer",null,true);await Drain();
                Check(ReferenceEquals(Get(window,"parkedScene"),snapshot)&&ReferenceEquals(Get(window,"sceneRenderer"),renderer),"hidden-to-hidden navigation preserves exact renderer");
                await window.OpenHomeViewAsync("scenes",token);
                Check(loads==1&&ReferenceEquals(view.CurrentRenderSnapshot,snapshot)&&ReferenceEquals(view.CurrentSession,sceneSession)&&ReferenceEquals(view.CurrentSection,section),"scene return uses exact snapshot, catalog and section without reload");
                Check(ReferenceEquals(((System.Collections.IList)Get(view.Viewport,"parts")!)[0],model)&&ReferenceEquals(view.CurrentRenderSnapshot!.Meshes[mesh.Key],mesh),"exact WPF mesh-part and source mesh identities preserved");
                Check(camera.Position==position&&camera.LookDirection==direction&&camera.FieldOfView==51&&view.Viewport.SelectedMeshes.SequenceEqual(selected)&&selected.Length==1,"camera and selected occurrence preserved");
                Check(Get(view.Viewport,"previewOccurrenceKey")?.ToString()==occurrence.Key&&snapshot.Occurrences[0].World==Matrix4x4.Identity,"ordinary tab return retains same temporary preview without source mutation");
                // Routine residency refresh must not emit repeated completion or
                // background processing for already-resident visible materials.
                int events=0;view.ActivityProgressChanged+=(_,_)=>events++;
                Invoke(view,"UpdateLoadingProgress");var before=events;
                for(int n=0;n<8;n++)Invoke(view,"UpdateMaterialStreamingActivity");
                Check(events==before&&!view.ActivityProgress.IsActive&&view.ActivityProgress.Stage=="Ready","quiet routine material sync; no repeated terminal activity");
                await window.OpenHomeViewAsync("records",token);await Drain();
                var statusText=(TextBlock)window.FindName("StatusText");var hiddenStatus=statusText.Text;
                var dirtyField=typeof(AssetViewport).GetField("materialResidencyDirty",flags)!;
                var visibleField=typeof(AssetViewport).GetField("visibleMaterialParts",flags)!;
                var residentField=typeof(AssetViewport).GetField("residentVisibleMaterialParts",flags)!;
                int priorDirty=(int)dirtyField.GetValue(view.Viewport)!,priorVisible=(int)visibleField.GetValue(view.Viewport)!,priorResident=(int)residentField.GetValue(view.Viewport)!;
                dirtyField.SetValue(view.Viewport,1);visibleField.SetValue(view.Viewport,4);residentField.SetValue(view.Viewport,1);
                Invoke(view,"UpdateMaterialStreamingActivity");
                Check(statusText.Text==hiddenStatus&&!view.ActivityProgress.IsActive,"hidden real material completion cannot overwrite another workspace status");
                dirtyField.SetValue(view.Viewport,priorDirty);visibleField.SetValue(view.Viewport,priorVisible);residentField.SetValue(view.Viewport,priorResident);
                var originalExtent=extents[0]; // corruption of fixture receipt only: never modify game data
                extents[0]=originalExtent with { PayloadSha256=new string('0',64) };
                try{await window.ShowScenesAsync(token);throw new InvalidOperationException("Changed source receipt accepted");}
                catch(ArchiveException e) when(e.Code=="SourceChanged"){}
                Check(view.CurrentRenderSnapshot is null&&Get(window,"sceneRenderer") is null&&Get(window,"parkedScene") is null&&Get(window,"sceneReturnState") is null,"changed source receipt refuses reuse and retires renderer/parked state");
                Check(Get(view.Viewport,"previewOccurrenceKey") is null,"changed source also retires preview override");
                extents[0]=originalExtent;
                await window.OpenHomeViewAsync("scenes",token);
                await (Task)Invoke(window,"EnsureSceneRendererAsync",token)!;
                expectedLoads=2;snapshot=MakeSnapshot();
                await view.LoadRegionAsync(token,SceneRenderScope.Scene);
                Check(loads==2&&ReferenceEquals(view.CurrentRenderSnapshot,snapshot),"explicit reload after invalid receipt can create a fresh valid snapshot");
                view.SelectMeshes([new RenderMeshSelection(occurrence.Key)]);await ApplyPreview();
                await window.OpenHomeViewAsync("records",token);await Drain();
                // Model actual reservation pressure without allocating hundreds of MB.
                IDisposable pressure;
                using(budget.AllowLargeSceneLoad())pressure=budget.Reserve(budget.MaximumBytes/3,"fixture competing budget");
                using(pressure)
                {
                    Check(budget.UsedBytes>budget.MaximumBytes,"actual reservation-ledger over-limit control");
                    Invoke(window,"CheckParkedScene",null,EventArgs.Empty);await Drain();
                }
                Check(view.CurrentRenderSnapshot is null&&Get(window,"sceneRenderer") is null&&Get(window,"sceneEvictionReason")?.ToString()!.Contains("budget")==true,"true pressure releases view and explains why");
                Check(Get(view.Viewport,"previewOccurrenceKey") is null,"pressure eviction retires preview override");
                await (Task)Invoke(window,"ClearSceneSessionAsync")!;
                Check(view.CurrentSection is null&&view.CurrentSession is null&&Get(window,"parkedScene") is null&&Get(window,"sceneReturnState") is null,"archive teardown retires all retained identity/state");
                Console.WriteLine($"Hidden scene navigation checks: {checks}");exit=0;
            }
            catch(Exception e){Console.Error.WriteLine(e);}
            finally{if(window is not null)window.Close();app.Shutdown(exit);}
        });app.Run();return exit;
    }
}
