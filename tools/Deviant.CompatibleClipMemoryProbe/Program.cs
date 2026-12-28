using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Export.Models;
using System.Security.Cryptography;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);
var budget=new AssetMemoryBudget();
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
var ct=timeout.Token;
var revision=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
var output=Path.GetFullPath(args[1]);if(Directory.Exists(output))throw new InvalidOperationException("Output exists");Directory.CreateDirectory(output);
bool release=args[2]=="release";
var rows=new List<object>();bool ok=false;string stage="start";
void Memory(string name)=>rows.Add(new{Name=name,budget.UsedBytes,budget.MaximumBytes,budget.PeakBytes,budget.CategoryUsage});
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
var id=new ResourceIdentity(snapshot.IndexContentId,177508,"dc-object/269/2013/356");
var cat=new ResourceIdentity(snapshot.IndexContentId,177407);
using var discovered=await catalog.DiscoverModelsForCatalogAsync(cat,token:ct);
using var selected=await catalog.HaveModelEntryForSelectionAsync(id,revision,ct);
var binding=selected.Entry.Bindings.First(b=>b.CatalogIdentity==cat&&b.Diagnostic is null);
var detail=binding.Lods.First(l=>l.Selection is not null&&l.Diagnostic is null);
using var container=await NativeContainerLease.OpenMetadataAsync(snapshot,binding.ContainerIdentity,budget,ct);
using var rigSession=await NativeSkeletonBindingSession.FromContainerAsync(container,binding,revision,ct);
using var rig=rigSession.AcquireLease();
using var model=await models.LoadSnapshotAsync(container,cat,[detail.Selection!],token:ct,bindRig:rig);
var mesh=model.Meshes.Values.Single();Memory("model retained");
var selector=new CompatibleArchiveClipSelector(29096,3718,"dc-object/75/2033/3718");
using var preview=await CompatibleArchiveClipSession.OpenAsync(snapshot,binding,mesh,selector,budget,ct);
using(var frame=preview.CreateFrame(1.2f,true,ct)){}
Memory("actual preview clip retained");
long overhead=Math.Max(0,231L*1024*1024-budget.UsedBytes);
using var viewportProxy=budget.Reserve(overhead,"measured GUI resident delta (proxy only)");
Memory("match observed GUI resident");
if(release){preview.Dispose();viewportProxy.Dispose();Memory("preview clip and viewport released; model retained");}
stage="second export clip";
using(var export=await CompatibleArchiveClipSession.OpenAsync(snapshot,binding,mesh,selector,budget,ct))
{
Memory("export clip retained");
using var anim=await export.CreateFbxInputsAsync(ct);Memory("animation keys retained");
var opts=new FbxGeometryExportOptions(Overwrite:false,MediaPackaging:FbxMediaPackaging.Embedded);
var selection=new NativeModelFbxExportSelection(mesh.Key,mesh.Identity,mesh.GroupIndex,detail.LodOrdinal,new(mesh.Identity,mesh.Key,detail.LodOrdinal,mesh.GroupIndex));
var path=Path.Combine(output,"Alice-compatibility-512MiB.fbx");
stage="animated FBX export";
var report=await new NativeModelFbxExportCoordinator().ExportAsync(model,revision,selection,
 (src,shared,token)=>models.CreateFbxMaterialInputsAsync(export.ModelContainer,cat,src,model.Materials,token,opts,bakeCache:new MaterialBakeCache(cache),preparationCache:new NativeModelExportPreparationCache(cache)),
 token=>{token.ThrowIfCancellationRequested();export.EnsureUnchanged();return Task.CompletedTask;},snapshot.SourceRoot,path,opts,ct,
 (_,_,token)=>Task.FromResult(export.Skin),(_,_,token)=>Task.FromResult(anim));
using var exported=File.OpenRead(path);rows.Add(new{stage,Path=path,Size=exported.Length,SHA256=Convert.ToHexString(SHA256.HashData(exported)),Tracks=export.Binding.Joints.Count,Losses=report.Losses.Count});
}
Memory("export released");
if(release){using var restored=await CompatibleArchiveClipSession.OpenAsync(snapshot,binding,mesh,selector,budget,ct);using var frame=restored.CreateFrame(1.2f,true,ct);rows.Add(new{stage="restored preview",Vertices=frame.Primitives.Values.Sum(p=>p.Positions.Count),Position=1.2});Memory("restored actual clip");}
ok=true;
}catch(Exception e){rows.Add(new{stage,Error=e.ToString(),Admission=e.Data["MemoryAdmission"]});Console.WriteLine(e.Message);if(e.Data["MemoryAdmission"] is {} a)Console.WriteLine(JsonSerializer.Serialize(a));}
using var receipt=new FileStream(Path.Combine(output,"receipt.json"),FileMode.CreateNew,FileAccess.Write);
await JsonSerializer.SerializeAsync(receipt,new{snapshot.IndexContentId,Success=ok,ReleasePreview=release,Rows=rows,FinalTrackedBytes=budget.UsedBytes,PeakTrackedBytes=budget.PeakBytes},new JsonSerializerOptions{WriteIndented=true});
Console.WriteLine(JsonSerializer.Serialize(rows.Select(r=>r.ToString())));
return ok?0:1;
