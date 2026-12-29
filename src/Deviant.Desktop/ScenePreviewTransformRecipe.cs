using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

// Deviant-owned data only. This is not a native patch recipe, game export, or automatic apply command.
public sealed record ScenePreviewRecipeMember(string Key,ImmutableArray<ResourceIdentity> InstancePath,ResourceIdentity Entity,ResourceIdentity Node,
    string GeometryKey,ResourceIdentity Mesh,int MeshGroup,ResourceIdentity? MeshCatalog,string GeometrySha256,
    ImmutableArray<uint> OriginalWorld,ImmutableArray<uint> OriginalBounds);
public sealed record ScenePreviewTransformRecipe(string Schema,SourceRevision Revision,ResourceIdentity Section,ResourceIdentity Branch,
    SceneRenderScope Scope,int PreviewDimension,bool AllowLargeData,ImmutableArray<uint> RequestRegion,ImmutableArray<uint> SourceRegion,
    string SourceExtentsSha256,string Mode,string SelectedKey,ImmutableArray<ResourceIdentity> InstancePath,ImmutableArray<uint> SelectedWorld,
    ImmutableArray<uint> Position,ImmutableArray<uint> RotationDegrees,ImmutableArray<uint> Scale,ImmutableArray<ScenePreviewRecipeMember> Members);
public sealed record ScenePreviewRecipeStage(ScenePreviewTransformRecipe Recipe,RenderOccurrence? LeafOriginal,RenderOccurrence? LeafReplacement,SceneSubtreePreviewPlan? Group);

public static class ScenePreviewTransformRecipeCodec
{
    public const string Schema="deviant.scene-preview-transform.v1";
    public const int MaximumBytes=256*1024,MaximumDepth=16,MaximumMembers=128;
    private const int MaximumPath=64,MaximumString=8192;
    private const long MaximumGeometryBytes=64L*1024*1024;
    private static readonly JsonSerializerOptions Options=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,PropertyNameCaseInsensitive=false,
        IgnoreReadOnlyProperties=true,RespectRequiredConstructorParameters=true,MaxDepth=MaximumDepth};

    // Build a detached stage from a current, already decoded scene. No I/O and no renderer calls.
    public static ScenePreviewRecipeStage Create(RenderAssetSnapshot source,SceneRenderRequest request,string mode,string key,
        Vector3 position,Vector3 rotationDegrees,Vector3 scale,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(request);token.ThrowIfCancellationRequested();
        if(request.Section.Result.Value is not {} doc||request.Section.Result.Revision!=source.Revision||doc.Revision!=source.Revision||
            request.Section.Descriptor.Identity!=doc.Identity||doc.Hierarchy.Container!=doc.SourceContainer||doc.Hierarchy.Revision!=source.Revision||
            source.IncompletePreviewReason is not null||source.SourceExtents.Count==0)
            throw new InvalidDataException("A complete current scene source is required for a preview recipe.");
        using var held=source.AcquireLease();
        RenderOccurrence? leaf=null,replacement=null;SceneSubtreePreviewPlan? group=null;
        ImmutableArray<ResourceIdentity> path;Matrix4x4 world;RenderOccurrence[] originals;
        if(mode=="leaf")
        {
            leaf=SceneOccurrencePreview.FindLeaf(source,key)??throw new InvalidDataException("Exact rendered leaf unavailable.");
            replacement=SceneOccurrencePreview.Transform(leaf,position,rotationDegrees,scale);
            path=leaf.InstancePath.ToImmutableArray();world=leaf.World;originals=[leaf];
        }
        else if(mode=="group")
        {
            group=SceneSubtreePreviewPlanner.Create(source,source.Revision,key,position,rotationDegrees,scale,token);
            path=group.InstancePath;world=group.SelectedWorld;
            var selectedKeys=group.Entries.Select(e=>e.Key).ToHashSet(StringComparer.Ordinal);
            originals=source.Occurrences.Where(row=>selectedKeys.Contains(row.Key)).ToArray();
            if(originals.Length!=selectedKeys.Count)throw new InvalidDataException("Exact group source members unavailable.");
        }
        else throw new InvalidDataException("Unsupported preview transform mode.");
        if(originals.Length is <1 or >MaximumMembers)throw new InvalidDataException("Preview recipe member cap.");
        var members=ImmutableArray.CreateBuilder<ScenePreviewRecipeMember>(originals.Length);
        var geometryHashes=new Dictionary<string,string>(StringComparer.Ordinal);long geometryBytes=0;
        foreach(var row in originals.OrderBy(row=>row.Key,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if(!source.Meshes.TryGetValue(row.GeometryKey,out var mesh)||mesh.Key!=row.GeometryKey||mesh.Pose is not null)
                throw new InvalidDataException("Exact static source mesh identity is unavailable for this preview recipe.");
            if(!geometryHashes.TryGetValue(mesh.Key,out var geometryHash))
            {geometryHash=GeometryDigest(mesh,ref geometryBytes,token);geometryHashes.Add(mesh.Key,geometryHash);}
            members.Add(new(row.Key,row.InstancePath.ToImmutableArray(),row.Entity,row.Node,row.GeometryKey,mesh.Identity,mesh.GroupIndex,mesh.CatalogIdentity,
                geometryHash,MatrixWords(row.World),BoundsWords(row.WorldBounds)));
        }
        var recipe=new ScenePreviewTransformRecipe(Schema,source.Revision,request.Section.Descriptor.Identity,request.BranchInstance,
            request.Scope,request.MaximumPreviewDimension,request.AllowLargeData,BoundsWords(request.Region),BoundsWords(source.Region),
            ExtentsDigest(source,token),mode,key,path,MatrixWords(world),VectorWords(position),VectorWords(rotationDegrees),VectorWords(scale),members.MoveToImmutable());
        Validate(recipe);token.ThrowIfCancellationRequested();
        // Test serialization bound on every authored stage, before considering an eventual save.
        _=Serialize(recipe,token);
        return new(recipe,leaf,replacement,group);
    }

    public static byte[] Serialize(ScenePreviewTransformRecipe recipe,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();Validate(recipe);var buffer=new CappedBuffer();
        using(var writer=new Utf8JsonWriter(buffer,new JsonWriterOptions{MaxDepth=MaximumDepth}))JsonSerializer.Serialize(writer,recipe,Options);
        token.ThrowIfCancellationRequested();return buffer.Result();
    }
    public static ScenePreviewTransformRecipe Parse(ReadOnlyMemory<byte> bytes,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(bytes.Length is <2 or >MaximumBytes)throw new InvalidDataException("Preview recipe exceeds input bounds.");
        try
        {
            using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=MaximumDepth});
            Unique(doc.RootElement);
            var recipe=doc.RootElement.Deserialize<ScenePreviewTransformRecipe>(Options)??throw new InvalidDataException("Preview recipe object required.");
            Validate(recipe);token.ThrowIfCancellationRequested();return recipe;
        }
        catch(JsonException error){throw new InvalidDataException("Malformed preview recipe JSON.",error);}
        void Unique(JsonElement value)
        {
            token.ThrowIfCancellationRequested();
            if(value.ValueKind==JsonValueKind.Object)
            {
                var names=new HashSet<string>(StringComparer.Ordinal);
                foreach(var p in value.EnumerateObject())
                {if(!names.Add(p.Name))throw new InvalidDataException("Duplicate preview recipe property.");Unique(p.Value);}
            }
            else if(value.ValueKind==JsonValueKind.Array)foreach(var row in value.EnumerateArray())Unique(row);
        }
    }
    // Never apply on parse/load. Recompute from source and compare all defined bits, not a file-provided replacement matrix.
    public static ScenePreviewRecipeStage Stage(ScenePreviewTransformRecipe recipe,RenderAssetSnapshot source,SceneRenderRequest request,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(request);token.ThrowIfCancellationRequested();Validate(recipe);
        if(recipe.Revision!=source.Revision||recipe.Section!=request.Section.Descriptor.Identity||recipe.Branch!=request.BranchInstance||
            recipe.Scope!=request.Scope||recipe.PreviewDimension!=request.MaximumPreviewDimension||recipe.AllowLargeData!=request.AllowLargeData||
            !recipe.RequestRegion.SequenceEqual(BoundsWords(request.Region))||!recipe.SourceRegion.SequenceEqual(BoundsWords(source.Region)))
            throw new InvalidDataException("Preview recipe belongs to a different source revision, scene, branch or load scope.");
        var stage=Create(source,request,recipe.Mode,recipe.SelectedKey,Vector(recipe.Position),Vector(recipe.RotationDegrees),Vector(recipe.Scale),token);
        if(!Serialize(recipe,token).AsSpan().SequenceEqual(Serialize(stage.Recipe,token)))
            throw new InvalidDataException("Preview recipe source extent, original matrix, exact instance or static mesh preimage changed.");
        return stage;
    }

    private static void Validate(ScenePreviewTransformRecipe r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if(r.Schema!=Schema||r.Revision is null||!Hex(r.Revision.IndexContentId)||!Hex(r.Revision.PhysicalSourceStamp)||
            !Identity(r.Section,r.Revision)||!Identity(r.Branch,r.Revision)||!Enum.IsDefined(r.Scope)||r.PreviewDimension is <1 or >16384||
            !Bounds(r.RequestRegion)||!Bounds(r.SourceRegion)||!Hex(r.SourceExtentsSha256)||r.Mode is not ("leaf" or "group")||
            !Text(r.SelectedKey)||!Path(r.InstancePath,r.Revision)||!Affine(r.SelectedWorld)||
            !Within(r.Position,-10000,10000)||!Within(r.RotationDegrees,-360,360)||!Within(r.Scale,.01f,100)||
            r.Members.IsDefault||r.Members.Length is <1 or >MaximumMembers||(r.Mode=="leaf"&&r.Members.Length!=1))
            throw new InvalidDataException("Invalid required preview recipe fields.");
        var keys=new HashSet<string>(StringComparer.Ordinal);
        foreach(var m in r.Members)
        {
            if(m is null||!Text(m.Key)||!keys.Add(m.Key)||!Path(m.InstancePath,r.Revision)||!Identity(m.Entity,r.Revision)||!Identity(m.Node,r.Revision)||
                !Text(m.GeometryKey)||!Identity(m.Mesh,r.Revision)||m.MeshGroup<0||(m.MeshCatalog is not null&&!Identity(m.MeshCatalog,r.Revision))||
                !Hex(m.GeometrySha256)||!Affine(m.OriginalWorld)||!Bounds(m.OriginalBounds))throw new InvalidDataException("Invalid or duplicate preview recipe member.");
        }
    }
    private static bool Text(string? s)=>s is {Length:>0 and <=MaximumString};
    private static bool Hex(string? s)=>s is {Length:64}&&s.All(Uri.IsHexDigit);
    private static bool Identity(ResourceIdentity? id,SourceRevision revision)=>id is not null&&id.IndexContentId==revision.IndexContentId&&id.Ordinal>=0&&
        (id.MemberPath is null||Text(id.MemberPath));
    private static bool Path(ImmutableArray<ResourceIdentity> path,SourceRevision revision)=>!path.IsDefault&&path.Length is >0 and <=MaximumPath&&path.All(id=>Identity(id,revision)&&id.MemberPath is not null);
    private static float Float(uint x)=>BitConverter.UInt32BitsToSingle(x);
    private static bool Words(ImmutableArray<uint> words,int n)=>!words.IsDefault&&words.Length==n&&words.All(w=>float.IsFinite(Float(w)));
    private static bool Affine(ImmutableArray<uint> b)
    {
        if(!Words(b,16))return false;var m=new Matrix4x4(Float(b[0]),Float(b[1]),Float(b[2]),Float(b[3]),Float(b[4]),Float(b[5]),Float(b[6]),Float(b[7]),Float(b[8]),Float(b[9]),Float(b[10]),Float(b[11]),Float(b[12]),Float(b[13]),Float(b[14]),Float(b[15]));
        return m.M14==0&&m.M24==0&&m.M34==0&&m.M44==1&&float.IsFinite(m.GetDeterminant())&&m.GetDeterminant()!=0;
    }
    private static bool Within(ImmutableArray<uint> words,float min,float max)=>Words(words,3)&&words.All(w=>Float(w)>=min&&Float(w)<=max);
    private static bool Bounds(ImmutableArray<uint> words)=>Words(words,6)&&Enumerable.Range(0,3).All(i=>Float(words[i])<=Float(words[i+3]));
    private static Vector3 Vector(ImmutableArray<uint> bits)=>new(Float(bits[0]),Float(bits[1]),Float(bits[2]));
    private static ImmutableArray<uint> Bits(params float[] f)=>f.Select(BitConverter.SingleToUInt32Bits).ToImmutableArray();
    private static ImmutableArray<uint> VectorWords(Vector3 v)=>Bits(v.X,v.Y,v.Z);
    private static ImmutableArray<uint> BoundsWords(GeometryBounds b)=>Bits(b.Minimum.X,b.Minimum.Y,b.Minimum.Z,b.Maximum.X,b.Maximum.Y,b.Maximum.Z);
    private static ImmutableArray<uint> MatrixWords(Matrix4x4 m)=>Bits(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);

    private static string ExtentsDigest(RenderAssetSnapshot source,CancellationToken token)
    {
        var extents=source.SourceExtents;
        if(extents.Count is <1 or >SourceExtentVerifier.MaximumLargeExtentCount)throw new InvalidDataException("Preview recipe source extent cap.");
        using var scratch=source.MemoryBudget.Reserve(checked(4096L+extents.Count*128L),"preview recipe extent digest");
        using var hash=new ExactHash();hash.Text("source-extents-v1");hash.Int(extents.Count);
        foreach(var e in extents.OrderBy(e=>e.RelativeSource,StringComparer.Ordinal).ThenBy(e=>e.Offset).ThenBy(e=>e.Length).ThenBy(e=>e.PayloadSha256,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if(!Text(e.RelativeSource)||e.RelativeSource.Contains(':')||e.RelativeSource.StartsWith('/')||e.RelativeSource.StartsWith('\\')||
                e.RelativeSource.Split('/','\\').Any(p=>p is "" or "." or "..")||e.Offset<0||e.Length<0||e.Offset>long.MaxValue-e.Length||!Hex(e.PayloadSha256))
                throw new InvalidDataException("Source extent lacks exact content-hash provenance.");
            hash.Text(e.RelativeSource);hash.Long(e.Offset);hash.Long(e.Length);hash.Text(e.PayloadSha256!);
        }
        return hash.Finish();
    }
    // Digest only the exact static placement geometry preimage (positions, indices and primitive/submesh framing).
    // Additional shading data remains covered by the verified native source extent hashes.
    private static string GeometryDigest(RenderMesh mesh,ref long total,CancellationToken token)
    {
        using var hash=new ExactHash(MaximumGeometryBytes-total);hash.Text("preview-static-geometry-v1");hash.Text(mesh.Key);
        var g=mesh.Geometry;hash.Text(g.Coordinates.Id);hash.Text(g.Coordinates.Version);hash.Int(g.Primitives.Count);
        if(g.Primitives.Count is <1 or >4096)throw new InvalidDataException("Preview recipe primitive cap.");
        foreach(var p in g.Primitives)
        {
            token.ThrowIfCancellationRequested();hash.Text(p.Key);hash.Int((int)p.Topology);hash.Int((int)p.IndexFormat);hash.Int(p.Positions.Count);hash.Int(p.Indices.Count);
            if(12L*p.Positions.Count+4L*p.Indices.Count>MaximumGeometryBytes-total-hash.Bytes||p.Submeshes.Count>16384)throw new InvalidDataException("Preview recipe geometry digest cap.");
            int i=0;foreach(var v in p.Positions){if((i++&4095)==0)token.ThrowIfCancellationRequested();hash.UInt(BitConverter.SingleToUInt32Bits(v.X));hash.UInt(BitConverter.SingleToUInt32Bits(v.Y));hash.UInt(BitConverter.SingleToUInt32Bits(v.Z));}
            i=0;foreach(var index in p.Indices){if((i++&4095)==0)token.ThrowIfCancellationRequested();hash.UInt(index);}
            hash.Int(p.Submeshes.Count);foreach(var sub in p.Submeshes){token.ThrowIfCancellationRequested();hash.Text(sub.Key);hash.Int(sub.FirstIndex);hash.Int(sub.IndexCount);}
        }
        total=checked(total+hash.Bytes);return hash.Finish();
    }
    private sealed class CappedBuffer:IBufferWriter<byte>
    {
        private readonly byte[] bytes=new byte[MaximumBytes];private int used;
        public void Advance(int count){if(count<0||count>bytes.Length-used)throw new InvalidDataException("Preview recipe exceeds 256 KiB.");used+=count;}
        public Memory<byte> GetMemory(int sizeHint=0){if(sizeHint<0||Math.Max(1,sizeHint)>bytes.Length-used)throw new InvalidDataException("Preview recipe exceeds 256 KiB.");return bytes.AsMemory(used);}
        public Span<byte> GetSpan(int sizeHint=0)=>GetMemory(sizeHint).Span;
        public byte[] Result()=>bytes.AsSpan(0,used).ToArray();
    }
    private sealed class ExactHash(long maximum=MaximumGeometryBytes):IDisposable
    {
        private readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] scratch=new byte[8];
        public long Bytes{get;private set;}
        private void Append(ReadOnlySpan<byte> bytes){if(bytes.Length>maximum-Bytes)throw new InvalidDataException("Preview recipe hash input cap.");Bytes+=bytes.Length;hash.AppendData(bytes);}
        public void UInt(uint v){BinaryPrimitives.WriteUInt32LittleEndian(scratch,v);Append(scratch.AsSpan(0,4));}
        public void Int(int v)=>UInt(unchecked((uint)v));
        public void Long(long v){BinaryPrimitives.WriteInt64LittleEndian(scratch,v);Append(scratch);}
        public void Text(string s){if(!ScenePreviewTransformRecipeCodec.Text(s))throw new InvalidDataException("Preview recipe string bound.");var bytes=Encoding.UTF8.GetBytes(s);Int(bytes.Length);Append(bytes);}
        public string Finish()=>Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        public void Dispose()=>hash.Dispose();
    }
}
