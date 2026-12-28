using System.Text.Json;
using System.Numerics;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Export.Models;
using System.Security.Cryptography;
var kara=args.Skip(2).Contains("kara");
long catalogOrdinal=kara?120814:177407,rigOrdinal=kara?120915:177508;
string rigMember=kara?"dc-object/242/2013/493":"dc-object/269/2013/356";
long graphOrdinal=kara?158299:29095,clipContainer=kara?158300:29096;
uint clipId=kara?8928u:3718u;
string clipMember=kara?"dc-object/61/2033/8928":"dc-object/75/2033/3718";
var snapshot=await new ArchiveReader().OpenAsync(args[0]);
var budget=new AssetMemoryBudget(1024L*1024*1024);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
var ct=timeout.Token;
var revision=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
var output=Path.GetFullPath(args[1]);if(Directory.Exists(output))throw new InvalidOperationException("Output exists");Directory.CreateDirectory(output);
var rows=new List<object>();bool ok=false;string stage="start";
try {
using var cache = new CacheManager(Path.Combine(output,"settings"),new CacheSettings(Path.Combine(output,"cache"),4L*1024*1024*1024,1));
var aliases=new AliasStore(Path.Combine(output,"library"));
using var feature=FeatureStore.Open(snapshot,cache.Location);
await using var refs=new CatalogReferenceProvider(snapshot,budget,feature);
await using var catalog=new CharacterCatalogSession(snapshot,refs,budget,aliases,feature,new(MaximumCatalogsPerBatch:16));
await using var textureCatalog=new TextureCatalogSession(snapshot,revision,referenceProvider:refs);
using var pause=textureCatalog.PauseBackgroundDiscovery();
await using var texture=new NativeTextureSession(textureCatalog);
var models=new NativeModelSession(texture,budget,cache);
var id=new ResourceIdentity(snapshot.IndexContentId,rigOrdinal,rigMember);
var cat=new ResourceIdentity(snapshot.IndexContentId,catalogOrdinal);
using var discovered=await catalog.DiscoverModelsForCatalogAsync(cat,token:ct);
using var selected=await catalog.HaveModelEntryForSelectionAsync(id,revision,ct);
var binding=selected.Entry.Bindings.First(b=>b.CatalogIdentity==cat&&b.Diagnostic is null);
var detail=binding.Lods.First(l=>l.Selection is not null&&l.Diagnostic is null);
using var container=await NativeContainerLease.OpenMetadataAsync(snapshot,binding.ContainerIdentity,budget,ct);
using var rigSession=await NativeSkeletonBindingSession.FromContainerAsync(container,binding,revision,ct);
using var rig=rigSession.AcquireLease();
using var model=await models.LoadSnapshotAsync(container,cat,[detail.Selection!],token:ct,bindRig:rig);
var mesh=model.Meshes.Values.Single();
stage="bounded list and exact identity";
var choices=await CompatibleArchiveClipSession.ListAsync(snapshot,clipContainer,budget,ct);
var choice=choices.Single(c=>c.Selector.NativeId==clipId);
var named=await new GameplayAnimationGraphInspector().ReadAsync(snapshot,graphOrdinal,budget,ct);
var namedRows=named.Rows.Where(r=>r.Label.ClipNativeId==clipId).ToArray();
if(namedRows.Any(r=>r.Selector!=choice.Selector)||!namedRows.Select(r=>r.Label.StoredName).Order().SequenceEqual(kara?new[]{"TOWALK135R"}:new[]{"DEFAULTSLO2_TOWALK135R","TOWALK135R"}))throw new Exception("Named graph locator did not resolve the exact playback member.");
choice=choice with{Selector=namedRows[0].Selector!};
if(kara)
{
 var assignments=await GameplayAssignmentEvidence.ReadAsync(snapshot,budget,ct);
 var modelAssignment=assignments.Assignments.Single(a=>a.Catalog==cat&&a.SourceRig==id&&a.Graph.Ordinal==graphOrdinal&&a.StoredHeadContext is {DisplayName:"Kara MAID01"});
 rows.Add(new{stage,modelAssignment.ModelLabel,Assignment=graphOrdinal,modelAssignment.GraphSha256});
}
rows.Add(new{stage,StoredGraphLabels=namedRows.Select(r=>r.Label.StoredName),choice.Selector});
if(choice.Selector.ExactMemberPath!=clipMember)throw new Exception("Incorrect member");
rows.Add(new{stage,Choices=choices.Count,choice.Selector});
async Task Reject(string label,CompatibleArchiveClipSelector selector,string expected,CancellationToken token)
{
 var before=budget.UsedBytes;
 try{using var clip=await CompatibleArchiveClipSession.OpenAsync(snapshot,binding,mesh,selector,budget,token);throw new Exception("Accepted invalid clip");}
 catch(Exception e)when(e.Message.Contains(expected)||expected=="cancelled"&&e is OperationCanceledException)
 {if(budget.UsedBytes!=before)throw new Exception("Leaked memory on rejection");rows.Add(new{stage,Label=label,Diagnostic=e.Message});}
}
stage="invalid selection and cancellation";
await Reject("missing",new(clipContainer,uint.MaxValue),"CompatibleClipNotFound",ct);
await Reject("wrong exact path",choice.Selector with{ExactMemberPath=$"dc-object/0/2033/{clipId}"},"CompatibleClipNotFound",ct);
if(!kara)await Reject("unsupported",new(29096,235,"dc-object/55/2033/235"),"AnimationWideProfileUnsupported",ct);
await Reject("invalid ordinal",new(-1,clipId),"Choose an existing archive container ordinal",ct);
await Reject("pre-cancelled",choice.Selector,"cancelled",new CancellationToken(true));
stage="production-shaped preview";
using var compatible=await CompatibleArchiveClipSession.OpenAsync(snapshot,binding,mesh,choice.Selector,budget,ct);
using var first=compatible.CreateFrame(0,true,ct);
using var middle=compatible.CreateFrame(compatible.Binding.Timing.Duration/2,true,ct);
int changed=first.Primitives.Values.Zip(middle.Primitives.Values).Sum(x=>x.First.Positions.Zip(x.Second.Positions).Count(p=>p.First!=p.Second));
if(changed==0||!first.Primitives.Keys.SequenceEqual(middle.Primitives.Keys)||first.Primitives.Values.Any(p=>p.Positions.Any(v=>!float.IsFinite(v.X)||!float.IsFinite(v.Y)||!float.IsFinite(v.Z))))throw new InvalidDataException("Invalid rendered motion");
foreach(var f in new[]{first,middle})foreach(var prim in f.Primitives.Values){if(prim.Normals is null||prim.Normals.Any(n=>n.LengthSquared()<1e-12f))throw new InvalidDataException("Preview normal invalid");if(prim.Tangents is not null&&prim.Tangents.Zip(prim.Normals).Any(x=>x.First.W is not (1 or -1)||Vector3.Cross(x.Second,new(x.First.X,x.First.Y,x.First.Z)).LengthSquared()<1e-12f))throw new InvalidDataException("Preview tangent frame invalid");} rows.Add(new{stage,compatible.Descriptor.Label,MotionTracks=compatible.Binding.Tracks.Count,MeshPrimitives=first.Primitives.Count,VertexCount=first.Primitives.Values.Sum(p=>p.Positions.Count),ChangedVertices=changed,Duration=compatible.Binding.Timing.Duration});
if(args.Skip(2).Contains("preview")){ok=true;}else{stage="production-shaped animated export";
var sampling=System.Diagnostics.Stopwatch.StartNew();using var anim=await compatible.CreateFbxInputsAsync(ct);sampling.Stop();
rows.Add(new{stage,SampledFrames=anim.Animation.Tracks[0].Keys.Count,TotalJointKeys=anim.Animation.Tracks.Sum(t=>t.Keys.Count),SamplingMilliseconds=sampling.ElapsedMilliseconds});
var opts=new FbxGeometryExportOptions(Overwrite:false,MediaPackaging:FbxMediaPackaging.Embedded);
var selection=new NativeModelFbxExportSelection(mesh.Key,mesh.Identity,mesh.GroupIndex,detail.LodOrdinal,new(mesh.Identity,mesh.Key,detail.LodOrdinal,mesh.GroupIndex));
var path=Path.Combine(output,kara?"Kara-MAID01-assigned-graph44.fbx":"Alice-compatibility-production.fbx");
var report=await new NativeModelFbxExportCoordinator().ExportAsync(model,revision,selection,
 (src,shared,token)=>models.CreateFbxMaterialInputsAsync(compatible.ModelContainer,cat,src,model.Materials,token,opts,bakeCache:new MaterialBakeCache(cache),preparationCache:new NativeModelExportPreparationCache(cache)),
 token=>{token.ThrowIfCancellationRequested();compatible.EnsureUnchanged();return Task.CompletedTask;},snapshot.SourceRoot,path,opts,ct,
 (_,_,token)=>Task.FromResult(compatible.Skin),(_,_,token)=>Task.FromResult(anim));
using var exported=File.OpenRead(path);rows.Add(new{stage,Path=path,Size=exported.Length,SHA256=Convert.ToHexString(SHA256.HashData(exported)),Tracks=compatible.Binding.Joints.Count,Losses=report.Losses.Select(l=>l.Detail)});
ok=true; }
}catch(Exception e){rows.Add(new{stage,Error=e.ToString()});Console.WriteLine(e);}
using var receipt=new FileStream(Path.Combine(output,"receipt.json"),FileMode.CreateNew,FileAccess.Write);
await JsonSerializer.SerializeAsync(receipt,new{snapshot.IndexContentId,Success=ok,Rows=rows,FinalTrackedBytes=budget.UsedBytes,PeakTrackedBytes=budget.PeakBytes},new JsonSerializerOptions{WriteIndented=true});
Console.WriteLine(JsonSerializer.Serialize(rows.Select(r=>r.ToString())));
return ok?0:1;
