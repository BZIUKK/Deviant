using System.IO;
using System.Numerics;
using System.Reflection;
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
                foreach(int ordinal in new[]{64905,136772})
                {
                    var section=await scenes.LoadAsync(new(archive.IndexContentId,ordinal),token);
                    await (Task)typeof(SceneView).GetMethod("LoadSceneStructureAsync",F)!.Invoke(view,[section.Descriptor.Identity,token])!;
                    await view.LoadRegionAsync(token,SceneRenderScope.Scene,64);
                    var source=view.CurrentRenderSnapshot??throw new InvalidOperationException("No rendered snapshot");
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
                Console.WriteLine($"Actual hidden transform checks: {count}; loads={loads}; peak asset bytes={budget.PeakBytes}");exit=0;
            }
            catch(Exception error){Console.Error.WriteLine(error);}
            finally{app.Shutdown(exit);}
        });app.Run();return exit;
    }
}
