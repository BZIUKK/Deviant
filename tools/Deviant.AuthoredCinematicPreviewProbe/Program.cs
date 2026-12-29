using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using System.Numerics;
using System.Text.Json;
using Deviant.Formats.Narrative;
using Deviant.Core;
var source=await new ArchiveReader().OpenAsync(args[0]);using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(12));var token=stop.Token;var budget=new AssetMemoryBudget(1024L*1024*1024);
if(args.Length>1&&args[1]=="--gates")
{
    var id=new ResourceIdentity(source.IndexContentId,232207);var cat=new ResourceIdentity(source.IndexContentId,177407);var container=new ResourceIdentity(source.IndexContentId,177508);
    var rig=container with{MemberPath="dc-object/269/2013/356"};var node=container with{MemberPath="dc-object/270/2138/356"};
    var model=new CinematicCharacterCatalogMetadata(1250,cat,container,new(cat,20,9),new(container,0,24),"fixture",[356],[356],0,0,0,"fixture");
    var role=new CinematicRegistryRoleEvidence(new(new(source.IndexContentId,232195),1),"script","trailer",1,GameObjectRegistryStatus.Unique,"fixture",2,null,null,null,new(1250,new(cat,0,4),new(cat,4,4)),null,false,model);
    var key=new CinematicRigCompatibility(new(id,cat,container,356),CinematicRigKeyStatus.PrimaryKeysMatch,1,83,82,0,0,true,false,"fixture"){SkeletonIdentity=rig,NodeArrayIdentity=node};
    if(!AuthoredCinematicClipRequest.CanAttempt(role,key)||AuthoredCinematicClipRequest.CanAttempt(role,key with{Status=CinematicRigKeyStatus.MissingOrAmbiguousRigKeys})||
       AuthoredCinematicClipRequest.CanAttempt(role,key with{TrackFlagsQualified=false})||AuthoredCinematicClipRequest.CanAttempt(role,key with{RootRelativeFlag=true})||
       AuthoredCinematicClipRequest.CanAttempt(role with{Status=GameObjectRegistryStatus.Ambiguous},key)||AuthoredCinematicClipRequest.CanAttempt(role,key with{SkeletonIdentity=null}))
        throw new InvalidOperationException("Attempt gate accepted unsupported profile.");
    Console.WriteLine("PASS exact candidate gate; missing/ambiguous keys, flags, root-relative, registry ambiguity and missing rig identity reject.");
    var row=source.Records[(int)id.Ordinal];
    using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{using var clip=await NativeInlineAnimationClipSession.OpenAsync(source,id,row.Id,budget,token:cancel.Token);throw new InvalidOperationException("cancel ignored");}catch(OperationCanceledException){Console.WriteLine("PASS pre-cancelled inline source rejected");}}
    try{using var clip=await NativeInlineAnimationClipSession.OpenAsync(source,id,row.Id+1,budget,token:token);throw new InvalidOperationException("foreign ID accepted");}catch(InvalidDataException){Console.WriteLine("PASS wrong exact native inline ID rejected");}
    try{using var clip=await NativeInlineAnimationClipSession.OpenAsync(source,id with{IndexContentId="foreign"},row.Id,budget,token:token);throw new InvalidOperationException("foreign revision accepted");}catch(InvalidDataException){Console.WriteLine("PASS foreign archive identity rejected");}
    if(budget.UsedBytes!=0)throw new InvalidOperationException("Negative gate memory leaked.");return;
}
var requests=new List<AuthoredCinematicClipRequest>();
using(var cinematic=await MovieCinematicBulkIndex.ReadAsync(source,budget,token:token))
using(var registry=await CinematicRegistryRoleIndex.ReadAsync(source,cinematic,budget,token))
using(var compatibility=await CinematicRigCompatibilityIndex.ReadAsync(source,cinematic,registry,budget,token))
{
    // Exact authored variants previously qualified from the registry catalog pair. Select by numeric identity,
    // never by model/clip label proximity; only a bounded handful of shortest actual clips per variant.
    foreach(uint catalog in new uint[]{819,1250,1613})
    {
        var rows=cinematic.Rows.Where(a=>a.Script.Ordinal==232195&&registry.ForAction(a)?.StoredCharacterCatalog?.CatalogId==catalog&&AuthoredCinematicClipRequest.CanAttempt(registry.ForAction(a),compatibility.ForAction(a,registry)))
            .DistinctBy(a=>a.Clip).OrderBy(a=>source.Records[(int)a.Clip!.Ordinal].StoredSize).Take(5).ToArray();
        Console.WriteLine($"CATALOG {catalog}: {rows.Length} exact attempt candidates");
        requests.AddRange(rows.Select(a=>AuthoredCinematicClipRequest.Create(source,cinematic,registry,compatibility,a)));
    }
}
Console.WriteLine($"After compact indexes disposed: {budget.UsedBytes}");
var success=0;var previews=new HashSet<uint>();var exports=new HashSet<uint>();var exportFailures=new List<(uint Catalog,long Clip,string Error)>();
foreach(var group in requests.GroupBy(r=>r.Catalog))
{
    foreach(var request in group)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await request.RevalidateAsync(source,budget,token);
            using(var inline=await NativeInlineAnimationClipSession.OpenAsync(source,request.Clip,request.Action.RawClip.Id,budget,token:token))
                Console.WriteLine($"Inline {request.Clip.Ordinal} duration {inline.Samples.Timing.Duration}, tracks {inline.Samples.Tracks.Count}");
            using var container=await NativeContainerLease.OpenMetadataAsync(source,request.Evidence.Pair.Container,budget,token);
            using var refs=new LocalizationReferenceReader();var catRefs=await refs.ReadAsync(source,request.Catalog,token);
            var descriptor=new AssetDescriptor(request.SourceRig,request.Revision,"Characters","Exact authored model",null,AssetAvailability.Available,AssetCompleteness.Partial,AssetCapabilities.Preview,[],container.SourceExtents);
            var binding=new CharacterModelBindingReader().Read(container,descriptor,request.Catalog,catRefs,new(),token);
            if(binding.Diagnostic is not null)throw new InvalidDataException(binding.Diagnostic);
            var detail=binding.Lods.First(l=>l.Selection is not null&&l.Diagnostic is null);
            using var rigSession=await NativeSkeletonBindingSession.FromContainerAsync(container,binding,request.Revision,token);using var rig=rigSession.AcquireLease();
            await using var textureCatalog=new TextureCatalogSession(source,request.Revision);using var pause=textureCatalog.PauseBackgroundDiscovery();await using var texture=new NativeTextureSession(textureCatalog);
            var loader=new NativeModelSession(texture,budget);
            using var snapshot=await loader.LoadSnapshotAsync(container,request.Catalog,[detail.Selection!],token:token,maximumPreviewDimension:128,bindRig:rig);
            var mesh=snapshot.Meshes.Values.Single();
            using var session=await CompatibleArchiveClipSession.OpenAsync(source,binding,mesh,request.Selector,budget,token);
            var mid=session.Binding.Timing.Duration/2;
            var first=session.Binding.GlobalPose(0,true,token);var second=session.Binding.GlobalPose(mid,true,token);
            if(first.Length!=second.Length||first.Zip(second).Any(p=>!Finite(p.First)||!Finite(p.Second)))throw new InvalidDataException("Nonfinite authored preview joint matrix.");
            int moving=first.Zip(second).Count(p=>p.First!=p.Second);
            using var f0=session.CreateFrame(0,true,token);using var fm=session.CreateFrame(mid,true,token);
            int changed=0;long vertices=0;
            foreach(var (k,p) in f0.Primitives){var q=fm.Primitives[k];if(p.Positions.Count!=q.Positions.Count)throw new InvalidDataException("Preview vertex count changed.");vertices+=p.Positions.Count;for(int i=0;i<p.Positions.Count;i++){var a=p.Positions[i];var b=q.Positions[i];if(!float.IsFinite(a.X)||!float.IsFinite(a.Y)||!float.IsFinite(a.Z)||!float.IsFinite(b.X)||!float.IsFinite(b.Y)||!float.IsFinite(b.Z))throw new InvalidDataException("Nonfinite authored preview vertex.");if(a!=b)changed++;}}
            if(moving==0||changed==0)throw new InvalidDataException("No observed nonconstant authored preview.");
            uint catalogId=request.Role.StoredCharacterCatalog!.CatalogId;previews.Add(catalogId);
            Console.WriteLine(JsonSerializer.Serialize(new{Preview=true,Catalog=catalogId,Clip=request.Clip.Ordinal,Model=request.Evidence.Pair.Container.Ordinal,Duration=session.Binding.Timing.Duration,MovingJoints=moving,Joints=first.Length,Vertices=vertices,ChangedVertices=changed}));
            if(session.Descriptor.Identity!=request.Clip||session.Binding.SkeletonIdentity!=request.SourceRig||session.Selector.InlineSha256 is null)throw new InvalidDataException("Preview exact source identity mismatch.");
            try
            {
                using var invalid=await NativeInlineAnimationClipSession.OpenAsync(source,request.Clip,request.Action.RawClip.Id,budget,expectedSha256:new string('0',64),token:token);
                throw new InvalidOperationException("Foreign inline source digest accepted.");
            }
            catch(Deviant.Core.ArchiveException e)when(e.Code=="SourceChanged"){Console.WriteLine("PASS wrong exact clip digest rejected");}
            try
            {
            using var exported=await session.CreateFbxInputsAsync(request.ExportClipName,token);
            Console.WriteLine(JsonSerializer.Serialize(new{Catalog=request.Role.StoredCharacterCatalog!.CatalogId,request.Clip.Ordinal,Model=request.Evidence.Pair.Container.Ordinal,Skeleton=request.SourceRig.MemberPath,Duration=session.Binding.Timing.Duration,MovingJoints=moving,Joints=first.Length,Vertices=vertices,ChangedVertices=changed,ExportClipName=request.ExportClipName,ExportJoints=exported.Skeleton.Joints.Count,SelectorSHA=session.Selector.InlineSha256}));
            exports.Add(catalogId);success++;break;
            }catch(InvalidDataException e){exportFailures.Add((catalogId,request.Clip.Ordinal,e.Message));Console.WriteLine($"EXPORT NOT QUALIFIED catalog {catalogId}, clip {request.Clip.Ordinal}: {e.Message}");}
        }
        catch(Exception e)when(e is InvalidDataException or IOException or InvalidOperationException or Deviant.Core.ArchiveException){Console.WriteLine($"FAILED catalog {request.Role.StoredCharacterCatalog!.CatalogId} clip {request.Clip.Ordinal}: {e.Message}");}
    }
}
Console.WriteLine($"PREVIEW VARIANTS {previews.Count}/3; EXPORT INPUT VARIANTS {exports.Count}/3; budget {budget.UsedBytes}, peak {budget.PeakBytes}");
if(!previews.SetEquals(new uint[]{819,1250,1613})||!exports.SetEquals(new uint[]{819,1250})||!exportFailures.Any(e=>e.Catalog==1613&&e.Error=="AnimationFbxInterpolationTolerance"))throw new InvalidOperationException("Authored actual preview/export scope differed.");
if(budget.UsedBytes!=0)throw new InvalidOperationException("Budget leaked.");
static bool Finite(Matrix4x4 m)=>new[]{m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44}.All(float.IsFinite);
