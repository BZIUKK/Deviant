using System.Numerics;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Animation;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;

internal static class RigidItemProbe
{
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
