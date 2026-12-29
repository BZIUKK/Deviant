using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Export.Models;

internal sealed class RoundtripProbe
{
    private const long FileCap=64L*1024*1024;
    private readonly string output;
    private long written;
    private int files;
    internal RoundtripProbe(string path)
    {
        output=Path.GetFullPath(path);
        string local=Path.GetFullPath(".local");
        if(!string.Equals(Path.GetDirectoryName(output),local,StringComparison.OrdinalIgnoreCase)||
           !Path.GetFileName(output).StartsWith("fbx-roundtrip-",StringComparison.Ordinal)||
           Directory.Exists(output)||File.Exists(output)||!Directory.Exists(local)||
           (File.GetAttributes(local)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Roundtrip requires a new direct canonical .local/fbx-roundtrip-* directory.");
        if(new DriveInfo(Path.GetPathRoot(output)!).AvailableFreeSpace<512L*1024*1024)
            throw new IOException("Insufficient free space for roundtrip.");
        Directory.CreateDirectory(output);
    }

    private static FbxGeometryExportOptions Options=>new(Overwrite:false,MediaPackaging:FbxMediaPackaging.Embedded,
        MaximumBinaryBytes:FileCap,MaximumMediaBytes:1);
    private static string Identity(ResourceIdentity id)=>$"{id.IndexContentId}:{id.Ordinal}:{id.MemberPath??""}";
    private static string Revision(SourceRevision revision)=>$"{revision.IndexContentId}:{revision.PhysicalSourceStamp}";
    private static long Tick(double seconds)=>checked((long)Math.Round(seconds*46_186_158_000d,MidpointRounding.AwayFromZero));
    private sealed record Track(string Target,int Keys,string TimeSha256);
    private static Track Describe(string target,IReadOnlyList<FbxJointAnimationKey> keys)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes=stackalloc byte[8];
        foreach(var key in keys)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes,Tick(key.TimeSeconds));
            hash.AppendData(bytes);
        }
        return new(target,keys.Count,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }
    public async Task WriteSkinnedAsync(string sourceRoot,RenderAssetSnapshot snapshot,NativeModelFbxExportSelection selection,
        CompatibleArchiveClipSession session,NativeModelAnimationFbxInputs export,ResourceIdentity catalog,
        ResourceIdentity container,long vertices,CancellationToken token)
    {
        var a=export.Animation;var skeleton=session.Skin.Skeleton;
        var byKey=a.Tracks.ToDictionary(t=>t.JointKey,StringComparer.Ordinal);
        var tracks=skeleton.Joints.Select((j,i)=>Describe(string.IsNullOrWhiteSpace(j.Name)?$"Joint_{i}":j.Name!,byKey[j.Key].Keys)).ToArray();
        var file=Path.Combine(output,$"rigged-{catalog.Ordinal}-{a.Identity.Ordinal}.fbx");
        var report=await new NativeModelFbxExportCoordinator().ExportAsync(snapshot,a.Revision,selection,
            (_,budget,ct)=>{ct.ThrowIfCancellationRequested();return Task.FromResult(new NativeModelFbxMaterialInputs(budget,[]));},
            ct=>{ct.ThrowIfCancellationRequested();session.EnsureUnchanged();return Task.CompletedTask;},
            sourceRoot,file,Options,token,(_,_,_)=>Task.FromResult(session.Skin),(_,_,_)=>Task.FromResult(export));
        Record(file,report,"rigged",catalog,container,a.Identity,a.Revision,a.Name,a.SkeletonIdentity,a.DurationSeconds,
            tracks,vertices,skeleton.Joints.Count);
    }
    public async Task WriteRigidAsync(NativeRigidItemAnimationSession item,FbxRigidAnimationExportInput animation,
        ResourceIdentity container,long vertices,CancellationToken token)
    {
        var tracks=animation.Tracks.Select(t=>Describe(t.NodeKey,t.Keys)).ToArray();
        var file=Path.Combine(output,$"rigid-{item.Catalog.Ordinal}-{animation.Identity.Ordinal}.fbx");
        var report=await item.ExportFbxAsync(file,Options,token:token);
        Record(file,report,"rigid",item.Catalog,container,animation.Identity,animation.Revision,animation.Name,
            animation.GeometryIdentity,animation.DurationSeconds,tracks,vertices,item.Geometry.Nodes.Count);
    }
    private void Record(string file,FbxGeometryExportReport report,string kind,ResourceIdentity catalog,ResourceIdentity container,
        ResourceIdentity clip,SourceRevision revision,string name,ResourceIdentity target,double duration,Track[] tracks,long vertices,int nodes)
    {
        var info=new FileInfo(file);
        if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0||info.Length<=0||
           info.Length>FileCap||++files>3||(written=checked(written+info.Length))>3*FileCap)
            throw new InvalidDataException("Output bounds or exact path failed.");
        using var stream=info.OpenRead();string sha=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if(!string.Equals(sha,report.OutputSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Writer hash differs from final FBX.");
        var receipt=new{File=info.Name,Bytes=info.Length,Sha256=sha,Kind=kind,Catalog=Identity(catalog),Container=Identity(container),
            Clip=Identity(clip),Revision=Revision(revision),Name=name,Target=Identity(target),Duration=duration,StopTick=Tick(duration),
            Tracks=tracks,Vertices=vertices,Nodes=nodes,report.MeshCount,report.NodeCount};
        string json=JsonSerializer.Serialize(receipt);
        using(var manifest=new StreamWriter(new FileStream(file+".json",FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            manifest.WriteLine(json);
        Console.WriteLine($"ROUNDTRIP FILE {kind} {catalog.Ordinal}/{container.Ordinal}/{clip.Ordinal} {info.Length} bytes {sha} tracks={tracks.Length} name={name}");
    }
}
