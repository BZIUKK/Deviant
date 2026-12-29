using System.Numerics;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Animation;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;
using Deviant.Formats.Narrative;
using Deviant.Core;
using System.Reflection;

internal static class RigidItemProbe
{
    public static async Task RunSegment(string input)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));var ct=timeout.Token;
        const long cap=32L*1024*1024;long read=0;
        void Admit(string stage,long bytes){ct.ThrowIfCancellationRequested();if(bytes<0||bytes>cap-read)throw new InvalidDataException("Directed Broom segment read cap.");read+=bytes;}
        using var admission=AssetLoadDiagnostics.UseArchiveReadAdmission(Admit);
        string path=ArchiveReader.ResolveIndex(input);Admit("IndexOpen",checked(new FileInfo(path).Length*2));
        var source=await new ArchiveReader().OpenAsync(path,cancellationToken:ct);
        if(source.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")throw new InvalidDataException("Pinned archive differs.");
        var budget=new AssetMemoryBudget(64L*1024*1024);ResourceIdentity Id(long ordinal)=>new(source.IndexContentId,ordinal);
        const string scriptSha="bf93aab8f559b4271744a1f568477ac4087daf0936945e0c2af22644c42d2ccb",actionSha="1ba007dc2a244b2c21fdec642dbff557c0a20bf21e4263cbb662532e740ece5f",clipSha="1c6a9c6d68ca78eaff4885c0071267084d3bc4b62df412288becce9b06ca6d36";
        var scriptRow=source.Records[129357];if(scriptRow.Type!=4288||scriptRow.Id!=11631||scriptRow.StoredSize!=3934)throw new InvalidDataException("Pinned Broom script identity differs.");
        var script=await new ArchiveResourceResolver(source).ReadAsync(Id(129357),0,3934,ct);
        if(Convert.ToHexString(SHA256.HashData(script)).ToLowerInvariant()!=scriptSha)throw new InvalidDataException("Pinned Broom script differs.");
        var decoded=new MovieTimelineReader().DecodeActionFromSnapshot(4288,script,731,ct);
        var keys=new MovieAnimationAliasKeys(0xB04C43DB9A9F426Bul,0xE06FE6C0B116ECD5ul,0);
        if(decoded.EndOffset!=1098||decoded.AnimationReference!=new MovieTypedReference(2033,14214)||decoded.StoredAliasKeys!=keys||
           decoded.MotionGraphSource is not null||decoded.AnimationTiming is not {Loops:1,Speed:1,StartFrame:0,EndFrame:333}||
           decoded.PhysicalTiming is not {StartSeconds:0,EndSeconds:11.1,LocalOffsetSeconds:0})throw new InvalidDataException("Pinned action profile differs.");
        // This is a real pinned action locator for the exact *pure* source-frame validator,
        // not an index, model-link or full-session test seam. Ordinary OpenAsync still
        // requires reference membership and full native item qualification.
        var locator=new CinematicActionReference(Id(129357),scriptSha,731,1098,actionSha,decoded.StoredScriptName,keys,new(2033,14214),Id(33627),
            new(true,14,"directed exact frame"),MovieAliasResolutionStatus.Unique,null,null,null,null,null,null);
        var method=typeof(NativeRigidItemAnimationSession).GetMethod("ReadVerifiedSegmentSpec",BindingFlags.NonPublic|BindingFlags.Static)!;
        AuthoredCinematicSegmentSpec? Read(CinematicActionReference row,CancellationToken token)=> (AuthoredCinematicSegmentSpec?)method.Invoke(null,[row,script,token]);
        void Reject(CinematicActionReference row)
        {try{_ =Read(row,ct);throw new Exception("Wrong exact action accepted.");}catch(TargetInvocationException e)when(e.InnerException is InvalidDataException){}}
        var spec=Read(locator,ct)??throw new InvalidDataException("Broom segment refused.");
        Reject(locator with{ActionEnd=1097});Reject(locator with{ActionSha256=new string('0',64)});Reject(locator with{RawClip=new(2033,14215)});Reject(locator with{Keys=keys with{Primary=1}});
        if(Read(locator with{AuxiliaryGraph=Id(33627)},ct) is not null||
           AuthoredCinematicSegmentSpec.FromAction(decoded with{AnimationTiming=new(2,1,0,333)}) is not null||
           AuthoredCinematicSegmentSpec.FromAction(decoded with{AnimationTiming=new(1,-1,0,333)}) is not null||
           AuthoredCinematicSegmentSpec.FromAction(decoded with{AnimationTiming=new(1,1,0,-1)}) is not null||
           AuthoredCinematicSegmentSpec.FromAction(decoded with{MotionGraphSource=new MovieTypedReference(2212,1)}) is not null)
            throw new InvalidDataException("Unqualified rigid segment accepted.");
        try{_ =Read(locator,new CancellationToken(true));throw new Exception("Cancel ignored.");}
        catch(TargetInvocationException e)when(e.InnerException is OperationCanceledException){}
        Console.WriteLine("PASS exact action extent/digest/typed clip/alias guard; unsupported loops/reverse/sentinel/graph and cancellation rejected");
        using(var clip=await NativeInlineAnimationClipSession.OpenAsync(source,Id(33627),14214,budget,clipSha,ct))
        {
            var samples=clip.Samples;var timing=samples.Timing;
            if(timing.Count!=334||MathF.Abs(timing.Duration-11.133334f)>1e-6f||samples.Tracks.Count!=2||
               samples.Tracks[0].Key!=0||samples.Tracks[0].Flags!=0x17||samples.Tracks[1].Key!=0x2C61C792||samples.Tracks[1].Flags!=0x14||
               samples.Tracks.Any(t=>(t.Flags&0x40)!=0))throw new InvalidDataException("Exact rigid track profile differs.");
            var segment=spec.Bind(timing)??throw new InvalidDataException("Broom bound segment refused.");
            if(segment.Duration!=11.1||segment.Duration>=timing.Duration)throw new InvalidDataException("Segment collapsed to full source extent.");
            var poses=new List<Vector4>();
            foreach(var (elapsed,expected) in new[]{(0d,0f),(5.55d,5.55f),(11.1d,11.1f)})
            {
                ct.ThrowIfCancellationRequested();float mapped=segment.SourceSeconds(elapsed);
                if(mapped!=expected)throw new InvalidDataException("Broom source-time mismatch.");
                for(int track=0;track<samples.Tracks.Count;track++)
                    if(samples.Sample(mapped,track)!=samples.Sample(expected,track))throw new InvalidDataException("Broom direct source sample mismatch.");
                var sample=samples.Sample(mapped,0);if(!float.IsFinite(sample.Translation.X)||!float.IsFinite(sample.Translation.Y)||!float.IsFinite(sample.Translation.Z))throw new InvalidDataException("Nonfinite rigid source pose.");
                poses.Add(sample.Translation);
                Console.WriteLine($"Broom elapsed {elapsed:R} -> source {mapped:R}; track0 {sample.Translation}");
            }
            if(Vector4.Distance(poses[0],poses[1])<.1f||poses.Distinct().Count()!=3)throw new InvalidDataException("Expected native owner motion absent.");
            clip.EnsureUnchanged();
        }
        if(budget.UsedBytes!=0)throw new InvalidDataException("Directed rigid segment budget leaked.");
        Console.WriteLine($"PASS direct exact Broom source samples; reads {read:N0}; ledger peak {budget.PeakBytes:N0}; final {budget.UsedBytes}; no index or geometry build.");
    }
    public static async Task Run(string index,string? output)
    {
        var source=await new ArchiveReader().OpenAsync(index);var rev=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp);
        if(source.IndexContentId!="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4")throw new Exception("Unexpected archive revision");
        var budget=new AssetMemoryBudget();var resolver=new ArchiveResourceResolver(source);
        var clipRow=source.Records[33627];var clip=new ResourceIdentity(rev.IndexContentId,clipRow.Ordinal);
        var bytes=await resolver.ReadAsync(clip,0,(int)clipRow.StoredSize);
        var hash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if(hash!="1c6a9c6d68ca78eaff4885c0071267084d3bc4b62df412288becce9b06ca6d36")throw new Exception("Exact clip changed");
        var decoded=new AnimationDataReader().Decode(bytes,clip,rev,new(clipRow.VolumeName,clipRow.Offset,clipRow.StoredSize,hash),AnimationReadProfile.Version14Blocks).Value!;
        var sizing=AnimationVersion14Streams.ReadDescriptor(decoded);
        var layout=decoded.Version14Layout!;
        Console.WriteLine($"Broom exact clip native flags {layout.Flags:X}, stream remainder {layout.PostTableRemainderResourceOffset}+{layout.PostTableRemainderLength}; aligned {sizing.Sizing.AlignedSourceByteLength}; timing {layout.Timing}");
        if(layout.PostTableRemainderResourceOffset is not long off||layout.PostTableRemainderLength is not long len||len!=(long)sizing.Sizing.AlignedSourceByteLength||off+len!=bytes.Length)
            throw new Exception("Top-level rigid stream extent not qualified");
        using var samples=AnimationWideSamples.Read(decoded,bytes.AsMemory((int)off,(int)len),budget.Reserve);
        for(int i=0;i<samples.Tracks.Count;i++)
        {
            var track=samples.Tracks[i];Console.WriteLine($"TRACK {track.Key:X8} flags {track.Flags:X}, frame0 {samples.RawSample(0,i)}, frame{samples.Timing.Count/2} {samples.RawSample(samples.Timing.Count/2,i)}");
        }
        using var container=await NativeContainerLease.OpenMetadataAsync(source,new(rev.IndexContentId,33237),budget);
        var nodes=container.Directory.Objects.Where(f=>f.NativeType==2002).Select(f=>new NodeRecordReader().Read(f,rev,container.SourceExtents).Value??throw new Exception("NODE frame invalid")).ToArray();
        var hierarchy=new SceneHierarchyBuilder().Build(container.Directory,nodes);
        Console.WriteLine($"HIERARCHY {nodes.Length}, roots {hierarchy.Roots.Count}, diagnostics {string.Join(", ",hierarchy.Diagnostics)}");
        if(hierarchy.Roots.Count!=1||hierarchy.Diagnostics.Count!=0)throw new Exception("Source hierarchy unqualified");
        foreach(var node in hierarchy.Nodes)Console.WriteLine($"NODE {node.Record.NativeId} key {node.Record.Word172:X8} parent {node.ParentIdentity?.MemberPath}, local {node.LocalTransform}");
        foreach(var frame in container.Directory.Objects.Where(f=>f.NativeType==2009))
        {
            if(!new SceneEntityReader().TryRead(frame,out var entity,out var diag)||entity is null)throw new Exception(diag);
            if(!new NativeMeshEntityReader().TryRead(frame,entity,out var mesh,out diag)||mesh is null)throw new Exception(diag);
            Console.WriteLine($"ENTITY {frame.NativeId}, node {entity.Node?.Id}, group {mesh.GroupIndex}, lods {string.Join(",",mesh.Lods.Select(l=>l.MeshData.Id))}");
        }
        using var bulk=await MovieCinematicBulkIndex.ReadAsync(source,budget);
        var row=bulk.Rows.Single(r=>r.Script.Ordinal==129357&&r.ActionStart==731);
        var item=row.StoredItems.Single();
        using var rigid=await NativeRigidItemAnimationSession.OpenAsync(source,bulk,row,item,budget);
        if(rigid.Geometry.Nodes.Count!=5||rigid.Geometry.Primitives.Count==0||rigid.NodeIdentities.Count!=5||
            Math.Abs(rigid.Duration-11.133334)>0.00001)throw new Exception("Rigid actual geometry/hierarchy unavailable.");
        var first=rigid.WorldPose(0);var middle=rigid.WorldPose(rigid.Duration/2);var last=rigid.WorldPose(rigid.Duration);
        if(Vector3.Distance(first[0].Translation,new(126.11271f,0.0280354f,-28.335758f))>0.0001f||
            Vector3.Distance(first[0].Translation,middle[0].Translation)<0.1f)throw new Exception("Root absolute source motion changed or was silently centered.");
        float maxMove=0;int vertices=0;
        var hashes=new HashSet<string>();
        foreach(var world in new[]{first,middle,last})
        {
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach(var p in rigid.Geometry.Primitives)
            {
                var x=rigid.PrimitiveWorld(p.Key,world);var a=rigid.PrimitiveWorld(p.Key,first);
                foreach(var v in p.Positions)
                {
                    var pos=Vector3.Transform(v,x);if(!float.IsFinite(pos.X)||!float.IsFinite(pos.Y)||!float.IsFinite(pos.Z))throw new Exception("Rigid nonfinite geometry.");
                    maxMove=Math.Max(maxMove,Vector3.Distance(pos,Vector3.Transform(v,a)));
                    digest.AppendData(BitConverter.GetBytes(pos.X));digest.AppendData(BitConverter.GetBytes(pos.Y));digest.AppendData(BitConverter.GetBytes(pos.Z));
                }
            }
            hashes.Add(Convert.ToHexString(digest.GetHashAndReset()));
        }
        vertices=rigid.Geometry.Primitives.Sum(p=>p.Positions.Count);
        if(vertices<=0||hashes.Count!=3||maxMove<0.1f)throw new Exception("Rigid item did not produce finite changing source mesh geometry.");
        Console.WriteLine($"RIGID actual geometry {rigid.Geometry.Nodes.Count} nodes, {rigid.Geometry.Primitives.Count} mesh primitives, {vertices} vertices, 3 distinct world geometry hashes, max displacement {maxMove:F6}, root {first[0].Translation}->{middle[0].Translation}.");
        try{using var bad=await NativeRigidItemAnimationSession.OpenAsync(source,bulk,row with{ActionSha256=new string('f',64)},item,budget);throw new Exception("Foreign source row accepted.");}
        catch(InvalidDataException){}
        if(output is not null)
        {
            var result=await rigid.ExportFbxAsync(output,new(Overwrite:true,MediaPackaging:Deviant.Export.Models.FbxMediaPackaging.Embedded));
            Console.WriteLine($"RIGID FBX {output}: {new FileInfo(output).Length} bytes, SHA256 {HashFile(output)}.");
        }
        using(var cts=new CancellationTokenSource())
        {
            cts.Cancel();try{using var bad=await NativeRigidItemAnimationSession.OpenAsync(source,bulk,row,item,budget,cts.Token);throw new Exception("Cancellation ignored.");}
            catch(OperationCanceledException){}
        }
    }
    private static string HashFile(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}
}
