using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

// Input is a candidate from an independently qualified same-owner runtime receipt. This archive reader
// cannot authenticate a JSON runtime receipt or prove actual clip playback. It verifies the archive side only.
public sealed record DeclaredCatalogGraph(uint CatalogId,uint DatabaseId,uint GraphId,uint[] ArchetypeIds);
public sealed record DeclaredArchiveDiscovery(DeclaredCatalogGraph Declaration,RuntimeGraphLineage? Candidate,string? Diagnostic);
public sealed record RuntimeGraphLineage(uint CatalogId,uint DatabaseId,uint GraphId,uint SourceSkeletonId,uint? ContainerId,int CatalogEntry,int? ContainerChild);
public sealed record QualifiedCatalogSource(RuntimeGraphLineage Runtime,ResourceIdentity Catalog,ResourceIdentity Container,
    ResourceIdentity Rig,string CatalogSha256,string RigSha256,QualifiedHeadContext? HeadContext,string? NameDiagnostic);
public sealed record QualifiedHeadContext(string StoredPrefix,ResourceIdentity Mesh,string MeshSha256,uint Group,
    string LeftLabel,string RightLabel,DecodedExtent LeftExtent,DecodedExtent RightExtent);
public sealed record QualifiedGraphDatabase(ResourceIdentity Database,ResourceIdentity Graph,string DatabaseSha256,string GraphSha256);
public sealed record RuntimeArchiveQualification(RuntimeGraphLineage Runtime,QualifiedCatalogSource? Model,QualifiedGraphDatabase? Database,string? Diagnostic);

/// <summary>Batch-verifies exact archive sources for runtime tuple candidates without loading rig geometry or clips.</summary>
public static class GameplayRuntimeArchiveQualifier
{
    public const int MaximumTuples=4096;
    public static async Task<IReadOnlyList<RuntimeArchiveQualification>> ReadAsync(ArchiveSnapshot source,
        IEnumerable<RuntimeGraphLineage> candidates,AssetMemoryBudget budget,IProgress<int>? progress=null,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(candidates);ArgumentNullException.ThrowIfNull(budget);
        if(source.IndexContentId!=GameplayAssignmentEvidence.IndexSha256)throw new InvalidDataException("Foreign archive index for pinned runtime evidence.");
        var inputs=candidates.Take(MaximumTuples+1).ToArray();if(inputs.Length>MaximumTuples)throw new InvalidDataException("Runtime tuple count exceeds the bounded archive qualifier.");
        var tuples=inputs.Distinct().OrderBy(r=>r.CatalogId).ThenBy(r=>r.DatabaseId).ThenBy(r=>r.GraphId).ToArray();
        var conflicting=tuples.GroupBy(t=>(t.CatalogId,t.DatabaseId,t.GraphId)).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        var catalogCache=new Dictionary<(uint,uint?,uint,int,int?),QualifiedCatalogSource>();
        var databaseCache=new Dictionary<(uint,uint),QualifiedGraphDatabase>();
        var resolver=new ArchiveResourceResolver(source);var result=new List<RuntimeArchiveQualification>();
        var records=source.Records.Where(r=>r.Type is 3 or 29 or 4234 or 15000).GroupBy(r=>(r.Type,r.Id)).ToDictionary(g=>g.Key,g=>g.Take(2).ToArray());
        foreach(var tuple in tuples)
        {
            token.ThrowIfCancellationRequested();QualifiedCatalogSource? model=null;QualifiedGraphDatabase? db=null;
            var diagnostics=new List<string>();
            if(conflicting.Contains((tuple.CatalogId,tuple.DatabaseId,tuple.GraphId))) {result.Add(new(tuple,null,null,"Conflicting runtime source lineage candidates."));continue;}
            try
            {
                var key=(tuple.CatalogId,tuple.ContainerId,tuple.SourceSkeletonId,tuple.CatalogEntry,tuple.ContainerChild);
                if(!catalogCache.TryGetValue(key,out model))
                {
                    model=await ReadModel(tuple).ConfigureAwait(false);catalogCache.Add(key,model);
                }
                model=model with {Runtime=tuple};
            }
            catch(OperationCanceledException){throw;}
            catch(ArchiveException e)when(e.Code=="SourceChanged"){throw;}
            catch(Exception ex)when(ex is InvalidDataException or ArchiveException or IOException or OverflowException){diagnostics.Add("Model: "+ex.Message);}
            try
            {
                var key=(tuple.DatabaseId,tuple.GraphId);
                if(!databaseCache.TryGetValue(key,out db)){db=await ReadDatabase(tuple).ConfigureAwait(false);databaseCache.Add(key,db);}
            }
            catch(OperationCanceledException){throw;}
            catch(ArchiveException e)when(e.Code=="SourceChanged"){throw;}
            catch(Exception ex)when(ex is InvalidDataException or ArchiveException or IOException or OverflowException){diagnostics.Add("Database: "+ex.Message);}
            result.Add(new(tuple,model,db,diagnostics.Count==0?null:string.Join(" ",diagnostics)));progress?.Report(result.Count);
        }
        // Never publish joins to changed source files.
        var revisions=new FileRevisionProvider();Require(revisions.Capture(source.IndexPath)==source.IndexStamp,"Archive index changed during qualification.");
        foreach(var volume in source.Volumes)Require(revisions.Capture(volume.FilePath)==volume.Stamp,"Archive volume changed during qualification.");
        return result.AsReadOnly();

        ResourceRecord Exact(uint type,uint id)
        {
            if(!records.TryGetValue((type,id),out var m)||m.Length!=1||m[0].Validity!=ResourceValidity.Valid)throw new InvalidDataException($"Missing or ambiguous archive {type}:{id}.");
            return m[0];
        }
        async Task<QualifiedCatalogSource> ReadModel(RuntimeGraphLineage tuple)
        {
            Require(tuple.ContainerId is not null&&tuple.ContainerChild is >=0 and <4096&&tuple.CatalogEntry is >=0 and <1024,"Unsupported direct or missing catalog-container lineage.");
            var c=Exact(3,tuple.CatalogId);var container=Exact(29,tuple.ContainerId!.Value);
            Require(c.StoredSize is >=36 and <=9260,"Catalog extent outside supported bound.");
            using var reserve=budget.Reserve(checked(c.StoredSize+65536L),"bulk catalog metadata");
            var bytes=await resolver.ReadAsync(new(source.IndexContentId,c.Ordinal),0,(int)c.StoredSize,token).ConfigureAwait(false);
            Require(bytes.AsSpan(0,8).SequenceEqual("COM_CONT"u8)&&U32(bytes,8)==6,"Unsupported COM_CONT catalog.");
            var count=U32(bytes,16);Require(count<=1024&&U32(bytes,12)==4+count*9&&20+count*9+16==bytes.Length,"Invalid catalog table extent.");
            var links=new List<uint>();for(int i=0;i<count;i++)if(U32(bytes,20+i*9)==29)links.Add(U32(bytes,24+i*9));
            Require(links.Count==1&&links[0]==tuple.ContainerId&&tuple.CatalogEntry<count&&U32(bytes,20+tuple.CatalogEntry*9)==29&&U32(bytes,24+tuple.CatalogEntry*9)==tuple.ContainerId,"Catalog's archive container reference is missing or ambiguous.");
            using var lease=await NativeContainerLease.OpenMetadataAsync(source,new(source.IndexContentId,container.Ordinal),budget,token).ConfigureAwait(false);
            var rig=lease.Directory.Objects.Where(f=>f.NativeType==2013).Take(2).ToArray();
            Require(rig.Length==1&&rig[0].NativeId==tuple.SourceSkeletonId&&rig[0].ClassCount==5&&rig[0].Identity.MemberPath==$"dc-object/{tuple.ContainerChild}/2013/{tuple.SourceSkeletonId}","Catalog sole source rig does not match runtime lineage.");
            QualifiedHeadContext? name=null;string? nameDiagnostic=null;
            try{using var nameReserve=budget.Reserve(2L*1024*1024,"bulk optional name metadata");name=ReadHeadContext(lease,rig[0],token);if(name is null)nameDiagnostic="No unique stored head-context pair for this source rig.";}
            catch(OperationCanceledException){throw;}
            catch(ArchiveException e)when(e.Code=="SourceChanged"){throw;}
            catch(Exception ex)when(ex is InvalidDataException or ArchiveException or IOException or OverflowException) {nameDiagnostic=ex.Message;}
            lease.EnsureUnchanged();
            return new(tuple,new(source.IndexContentId,c.Ordinal),new(source.IndexContentId,container.Ordinal),rig[0].Identity,Hash(bytes),Hash(rig[0].RawPayload.Span),name,nameDiagnostic);
        }
        async Task<QualifiedGraphDatabase> ReadDatabase(RuntimeGraphLineage tuple)
        {
            var r=Exact(4234,tuple.DatabaseId);var g=Exact(15000,tuple.GraphId);
            Require(r.StoredSize==86&&g.StoredSize is >0 and <=16*1024*1024,"Unsupported database or graph extent.");
            using var reserve=budget.Reserve(checked(r.StoredSize+g.StoredSize+65536L),"bulk gameplay database and graph metadata");
            var b=await resolver.ReadAsync(new(source.IndexContentId,r.Ordinal),0,(int)r.StoredSize,token).ConfigureAwait(false);
            Require(b.Length==86&&b.AsSpan(54,8).SequenceEqual("GMK_ANIM"u8)&&U32(b,62)==31&&U32(b,66)==16&&U32(b,70)==15000&&U32(b,74)==tuple.GraphId&&U32(b,78)==4241&&U32(b,82)==tuple.DatabaseId,"Archive database typed references do not match runtime graph.");
            var raw=await resolver.ReadAsync(new(source.IndexContentId,g.Ordinal),0,(int)g.StoredSize,token).ConfigureAwait(false);
            return new(new(source.IndexContentId,r.Ordinal),new(source.IndexContentId,g.Ordinal),Hash(b),Hash(raw));
        }
    }
    // A native4640 primary declaration has no actual CHARACTER skeleton instance. Resolve only the
    // independent unique archive COM_CONT source and exact catalog-selector member, never a performer.
    public static async Task<IReadOnlyList<DeclaredArchiveDiscovery>> DiscoverDeclaredAsync(ArchiveSnapshot source,
        IEnumerable<DeclaredCatalogGraph> declarations,AssetMemoryBudget budget,CancellationToken token=default)
    {
        if(source.IndexContentId!=GameplayAssignmentEvidence.IndexSha256)throw new InvalidDataException("Foreign archive index for archetype declaration.");
        var inputs=declarations.Take(MaximumTuples+1).ToArray();
        if(inputs.Length>MaximumTuples)throw new InvalidDataException("Archetype declaration count exceeds the limit.");
        var resolver=new ArchiveResourceResolver(source);
        var records=source.Records.Where(r=>r.Type is 3 or 29).GroupBy(r=>(r.Type,r.Id)).ToDictionary(g=>g.Key,g=>g.Take(2).ToArray());
        var cache=new Dictionary<uint,(uint? Rig,uint? Container,int Entry,int? Child,string? Diagnostic)>();
        var output=new List<DeclaredArchiveDiscovery>();
        foreach(var item in inputs)
        {
            token.ThrowIfCancellationRequested();
            if(!cache.TryGetValue(item.CatalogId,out var model))
            {
                try {model=await Discover(item.CatalogId).ConfigureAwait(false);}
                catch(OperationCanceledException){throw;}
                catch(ArchiveException e)when(e.Code=="SourceChanged"){throw;}
                catch(Exception ex)when(ex is InvalidDataException or ArchiveException or IOException or OverflowException)
                {model=(null,null,-1,null,ex.Message);}
                cache.Add(item.CatalogId,model);
            }
            var candidate=model.Rig is uint rig?new RuntimeGraphLineage(item.CatalogId,item.DatabaseId,item.GraphId,rig,model.Container,model.Entry,model.Child):null;
            output.Add(new(item,candidate,model.Diagnostic));
        }
        return output;
        ResourceRecord Exact(uint type,uint id)
        {
            if(!records.TryGetValue((type,id),out var matches)||matches.Length!=1||matches[0].Validity!=ResourceValidity.Valid)
                throw new InvalidDataException($"Missing or ambiguous archive {type}:{id}.");
            return matches[0];
        }
        async Task<(uint? Rig,uint? Container,int Entry,int? Child,string? Diagnostic)> Discover(uint id)
        {
            var c=Exact(3,id);
            Require(c.StoredSize is >=36 and <=9260,"Catalog extent outside supported bound.");
            using var reserve=budget.Reserve(checked(c.StoredSize+65536L),"archetype catalog metadata");
            var bytes=await resolver.ReadAsync(new(source.IndexContentId,c.Ordinal),0,(int)c.StoredSize,token).ConfigureAwait(false);
            Require(bytes.AsSpan(0,8).SequenceEqual("COM_CONT"u8)&&U32(bytes,8)==6,"Unsupported archetype catalog COM_CONT.");
            var count=U32(bytes,16);
            Require(count<=1024&&U32(bytes,12)==4+count*9&&20+count*9+16==bytes.Length,"Invalid archetype catalog table extent.");
            var links=new List<(uint Container,int Entry)>();
            for(int i=0;i<count;i++)
            {
                var type=U32(bytes,20+i*9);
                Require(type!=2013,"Direct source rig selector is not qualified for this archive path.");
                if(type==29)links.Add((U32(bytes,24+i*9),i));
            }
            Require(links.Count==1,"Missing or ambiguous catalog companion container.");
            var link=links[0];var container=Exact(29,link.Container);
            using var lease=await NativeContainerLease.OpenMetadataAsync(source,new(source.IndexContentId,container.Ordinal),budget,token).ConfigureAwait(false);
            var rigs=lease.Directory.Objects.Where(f=>f.NativeType==2013).Take(2).ToArray();
            Require(rigs.Length==1&&rigs[0].ClassCount==5,"Missing or ambiguous qualified source rig member.");
            var path=rigs[0].Identity.MemberPath?.Split('/');
            Require(path is {Length:4}&&path[0]=="dc-object"&&path[2]=="2013"&&path[3]==rigs[0].NativeId.ToString(),"Invalid exact source rig path.");
            if(!int.TryParse(path![1],out var child)||child is <0 or >=4096)throw new InvalidDataException("Source rig index outside qualified bounds.");
            lease.EnsureUnchanged();
            return(rigs[0].NativeId,link.Container,link.Entry,child,null);
        }
    }
    private static QualifiedHeadContext? ReadHeadContext(NativeContainerLease lease,NativeObjectFrame rig,CancellationToken token)
    {
        if(!new SceneEntityReader().TryRead(rig,out var entity,out _,token)||entity is null||!new NativeMeshPrefixReader().TryRead(rig,entity,out var mesh,out _,token)||mesh is null)return null;
        var resolver=new NativeReferenceResolver(lease.Directory);var names=new List<QualifiedHeadContext>();var conflicting=false;
        var linked=mesh.Lods.Select(l=>resolver.Resolve(l.MeshData)).Where(r=>r.Status==ReferenceStatus.Unique&&r.Candidates.Count==1).Select(r=>r.Candidates[0]).Distinct().ToArray();
        foreach(var id in linked)
        {
            var frame=lease.Directory.Objects.SingleOrDefault(f=>f.Identity==id);if(frame is null)continue;
            if(!new NativeMeshNameReader().TryReadInventoryHints(frame,-1,out var hints,out _,4096,512,1024*1024,token)||hints is null)continue;
            var shape=hints.ShapeNames.Where(n=>n.GroupOrdinal==mesh.GroupIndex).Select(n=>(Text:Encoding.UTF8.GetString(n.RawBytes.Span),Extent:n.BytesExtent)).ToArray();
            const string left=".L_EyeLid_BS",right=".R_EyeLid_BS";
            var prefixes=shape.Where(n=>n.Text.StartsWith("_CHA_:",StringComparison.Ordinal)&&n.Text.EndsWith("_HEAD_BS"+left,StringComparison.Ordinal)).Select(n=>n.Text[..^left.Length]).Distinct().ToArray();
            var anyHead=shape.Any(n=>n.Text.EndsWith("_HEAD_BS"+left,StringComparison.Ordinal)||n.Text.EndsWith("_HEAD_BS"+right,StringComparison.Ordinal));
            if(!anyHead)continue;
            if(prefixes.Length!=1||!GameplayAssignmentEvidence.ValidateHeadContextLabels(shape.Select(x=>x.Text),prefixes[0])){conflicting=true;continue;}
            var prefix=prefixes[0];var l=shape.Single(x=>x.Text==prefix+left);var r=shape.Single(x=>x.Text==prefix+right);
            names.Add(new(prefix,id,Hash(frame.RawPayload.Span),mesh.GroupIndex,l.Text,r.Text,l.Extent,r.Extent));
        }
        // Multiple exact observations of one stored context are allowed, but different variants never merge.
        return !conflicting&&names.Select(n=>n.StoredPrefix).Distinct(StringComparer.Ordinal).Count()==1?names.OrderBy(n=>n.Mesh.Key,StringComparer.Ordinal).First():null;
    }
    private static uint U32(byte[] bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    private static string Hash(ReadOnlySpan<byte> raw)=>Convert.ToHexString(SHA256.HashData(raw));
    private static void Require(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
}
