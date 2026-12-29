using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public enum CinematicAuthoredPathStatus
{
    Absent,RegistryUnqualified,Malformed,Ambiguous,TypedPathOnly,QualifiedSceneRoot,RetentionCapped
}

/// <summary>Exact pointer-free registry declaration/collection provenance. No group object,
/// native archive body, runtime pointer or model geometry is retained.</summary>
public sealed record CinematicAuthoredDeclaration(ulong Guid,ResourceIdentity Group,uint GroupNativeId,SourceExtent GroupSource,DecodedExtent GuidExtent,
    ResourceIdentity Collection,uint CollectionNativeId,SourceExtent CollectionSource,DecodedExtent MembershipExtent,bool UsedNegativeMarkerCoverage);
public sealed record CinematicAuthoredSceneRoot(CinematicAuthoredDeclaration Mesh,GameObjectRegistryCatalog MeshCatalog,GameObjectSceneRoot Scene);
public sealed record CinematicAuthoredPathEvidence(SourceRevision Revision,CinematicAuthoredDeclaration Child,
    GameObjectAuthoredPath Path,CinematicAuthoredSceneRoot? Root)
{
    public bool RuntimePlacementVerified=>false;
}
public sealed record CinematicAuthoredPathResult(CinematicAuthoredPathStatus Status,CinematicAuthoredPathEvidence? Evidence=null);

/// <summary>Resolve only the existing exact registry graph and scene-root receipts; no source reads.
/// Typed path evidence is independent of a resolved scene root and of the runtime remap.</summary>
public static class CinematicAuthoredPathEvidenceReader
{
    public static CinematicAuthoredPathResult Resolve(MovieAliasEntry alias,GameObjectRegistryResolution resolution,
        SourceRevision revision,Func<ulong,MovieAliasTargetContextEvidence,SourceRevision,GameObjectRegistryResolution> resolveMesh,
        Func<uint,GameObjectSceneRoot?> findRoot)
    {
        if(alias.NestedKey is not {Status:MovieAliasNestedKeyStatus.Unique,Key:{} key,Context:{} aliasContext}||!Local(aliasContext))
            return new(CinematicAuthoredPathStatus.RegistryUnqualified);
        if(resolution.Status==GameObjectRegistryStatus.Ambiguous)return new(CinematicAuthoredPathStatus.Ambiguous);
        if(resolution.Status!=GameObjectRegistryStatus.Unique||resolution.Declaration is not {} child||child.Guid!=key||
            resolution.Group?.Revision!=revision||resolution.Collection?.Revision!=revision)
            return new(CinematicAuthoredPathStatus.RegistryUnqualified);
        switch(child.AuthoredPathStatus)
        {
            case GameObjectAuthoredPathStatus.Absent:return new(CinematicAuthoredPathStatus.Absent);
            case GameObjectAuthoredPathStatus.Malformed:return new(CinematicAuthoredPathStatus.Malformed);
            case GameObjectAuthoredPathStatus.Ambiguous:return new(CinematicAuthoredPathStatus.Ambiguous);
        }
        if(child.AuthoredPathStatus!=GameObjectAuthoredPathStatus.Qualified||child.AuthoredPath is not {} path||
            Declaration(resolution,revision) is not {} childEvidence)
            return new(CinematicAuthoredPathStatus.RegistryUnqualified);
        if(path.MeshGuid==0||!Local(path.Context)||path.MeshGuidExtent.Length!=8||!Inside(path.MeshGuidExtent,childEvidence.Group,childEvidence.GroupSource)||
            !Inside(path.ArrayExtent,childEvidence.Group,childEvidence.GroupSource)||path.Entries.Count is <1 or >GameObjectRegistryReader.MaximumAuthoredPathEntries||
            path.Entries.Any(e=>e.Guid==0||e.Type==0||e.Id==0||e.GuidExtent.Length!=8||
                e.TypeExtent.Length is not(1 or 2 or 4 or 8)||e.IdExtent.Length is not(1 or 2 or 4 or 8)||
                !Inside(e.GuidExtent,childEvidence.Group,childEvidence.GroupSource)||!Inside(e.TypeExtent,childEvidence.Group,childEvidence.GroupSource)||
                !Inside(e.IdExtent,childEvidence.Group,childEvidence.GroupSource)))
            return new(CinematicAuthoredPathStatus.Malformed);
        if(path.Entries.Select(e=>e.Guid).Distinct().Count()!=path.Entries.Count)return new(CinematicAuthoredPathStatus.Ambiguous);
        var mesh=resolveMesh(path.MeshGuid,path.Context,revision);
        CinematicAuthoredSceneRoot? scene=null;
        if(mesh.Declaration is {Catalog:{} catalog} m&&m.Guid==path.MeshGuid&&
            Declaration(mesh,revision) is {} meshEvidence&&catalog.CatalogId!=0&&
            catalog.TypeExtent.Length is (1 or 2 or 4 or 8)&&catalog.IdExtent.Length is (1 or 2 or 4 or 8)&&
            Inside(catalog.TypeExtent,meshEvidence.Group,meshEvidence.GroupSource)&&Inside(catalog.IdExtent,meshEvidence.Group,meshEvidence.GroupSource)&&
            findRoot(catalog.CatalogId) is {} root&&
            root.CatalogId==catalog.CatalogId&&root.Catalog.IndexContentId==revision.IndexContentId&&root.Scene.IndexContentId==revision.IndexContentId&&
            root.Catalog.MemberPath is null&&root.Scene.MemberPath is null&&root.Catalog.Ordinal>=0&&root.Scene.Ordinal>=0&&
            root.CatalogTableExtent.Length>=20&&root.DependencyPairExtent.Length==20&&ValidSource(root.CatalogTableExtent)&&
            ValidSource(root.DependencyPairExtent)&&ValidSha(root.DependencySha256))
            scene=new(meshEvidence,catalog,root);
        // The parsed entry list is immutable and pointer-free; copy only the bounded list
        // wrapper, never retain the GameObject registry/index or its raw decoded source.
        var exact=path with{Entries=Array.AsReadOnly(path.Entries.ToArray())};
        return new(scene is null?CinematicAuthoredPathStatus.TypedPathOnly:CinematicAuthoredPathStatus.QualifiedSceneRoot,
            new(revision,childEvidence,exact,scene));
    }

    private static CinematicAuthoredDeclaration? Declaration(GameObjectRegistryResolution resolution,SourceRevision revision)
    {
        if(resolution.Status!=GameObjectRegistryStatus.Unique||resolution.Declaration is not {} declaration||declaration.Guid==0||
            resolution.Group is not {Complete:true} group||resolution.Collection is not {} collection||resolution.Membership is not {} membership||
            group.Revision!=revision||collection.Revision!=revision||group.Identity.IndexContentId!=revision.IndexContentId||
            collection.Identity.IndexContentId!=revision.IndexContentId||group.Identity.MemberPath is not null||collection.Identity.MemberPath is not null||
            declaration.GroupIdentity!=group.Identity||declaration.GroupNativeId!=group.NativeId||
            group.Objects.Count(o=>o.Guid==declaration.Guid)!=1||!group.Objects.Contains(declaration)||
            membership.Type!=GameObjectRegistryReader.GroupType||membership.Id!=group.NativeId||
            collection.Members.Count(m=>m.Type==membership.Type&&m.Id==membership.Id)!=1||!collection.Members.Contains(membership)||
            !ValidSource(group.Source)||!ValidSource(collection.Source)||declaration.GuidExtent.Length!=8||
            !Inside(declaration.GuidExtent,group.Identity,group.Source)||membership.Extent.Length!=8||
            !Inside(membership.Extent,collection.Identity,collection.Source,25))
            return null;
        return new(declaration.Guid,group.Identity,group.NativeId,group.Source,declaration.GuidExtent,collection.Identity,collection.NativeId,collection.Source,
            membership.Extent,resolution.UsedNegativeMarkerCoverage);
    }
    private static bool Inside(DecodedExtent extent,ResourceIdentity owner,SourceExtent source,long minimum=27)=>
        extent.Container==owner&&extent.Offset>=minimum&&extent.Length>0&&extent.Offset<=source.Length-extent.Length;
    private static bool Local(MovieAliasTargetContextEvidence c)=>c.Identifier==0&&c.ValueOffset is not null&&
        (c.Status==MovieAliasTargetContextStatus.Numeric||c.Status==MovieAliasTargetContextStatus.Text&&c.StoredText=="");
    private static bool ValidSha(string? hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private static bool ValidSource(SourceExtent extent)=>extent.Offset>=0&&extent.Length>0&&extent.Offset<=long.MaxValue-extent.Length&&ValidSha(extent.PayloadSha256);
}

/// <summary>Shared bounded pointer-free retention across script aliases of the same declaration.
/// Optional memory denial is explicit and never blocks existing model-role indexing.</summary>
public sealed class CinematicAuthoredPathLedger:IDisposable
{
    public const int MaximumPaths=4096;
    public const long MaximumBytes=8L*1024*1024;
    private readonly AssetMemoryBudget budget;
    private readonly int maximumPaths;
    private readonly long maximumBytes;
    private readonly Dictionary<(ResourceIdentity Group,ulong Guid,SourceRevision Revision),CinematicAuthoredPathResult> known=[];
    private readonly List<IDisposable> leases=[];
    private bool disposed;
    public CinematicAuthoredPathLedger(AssetMemoryBudget budget,int maximumPaths=MaximumPaths,long maximumBytes=MaximumBytes)
    {
        ArgumentNullException.ThrowIfNull(budget);
        if(maximumPaths is <1 or >MaximumPaths||maximumBytes is <1 or >MaximumBytes)throw new ArgumentOutOfRangeException(nameof(maximumPaths));
        this.budget=budget;this.maximumPaths=maximumPaths;this.maximumBytes=maximumBytes;
    }
    public int Count=>known.Count;
    public long RetainedBytes{get;private set;}
    public bool Partial{get;private set;}
    public CinematicAuthoredPathResult Retain(CinematicAuthoredPathResult result)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(result.Evidence is not {} e)return result;
        if(result.Status is not(CinematicAuthoredPathStatus.TypedPathOnly or CinematicAuthoredPathStatus.QualifiedSceneRoot)||
            (result.Status==CinematicAuthoredPathStatus.QualifiedSceneRoot)!=(e.Root is not null)||
            e.Path.Entries.Count is <1 or >GameObjectRegistryReader.MaximumAuthoredPathEntries)return new(CinematicAuthoredPathStatus.Malformed);
        var key=(e.Child.Group,e.Child.Guid,e.Revision);
        if(known.TryGetValue(key,out var previous))
        {
            if(previous.Evidence is {} prior&&previous.Status==result.Status&&prior.Child==e.Child&&prior.Root==e.Root&&
                prior.Path.MeshGuid==e.Path.MeshGuid&&prior.Path.Context==e.Path.Context&&prior.Path.MeshGuidExtent==e.Path.MeshGuidExtent&&
                prior.Path.ArrayExtent==e.Path.ArrayExtent&&prior.Path.Entries.SequenceEqual(e.Path.Entries))return previous;
            // Conflicting exact declaration evidence is never substituted with an earlier path.
            return new(CinematicAuthoredPathStatus.Ambiguous);
        }
        long bytes=checked(1536L+e.Path.Entries.Count*384L+(e.Root is null?0:2048L));
        if(known.Count>=maximumPaths||bytes>maximumBytes-RetainedBytes)return Capped();
        try{leases.Add(budget.Reserve(bytes,"cinematic authored path metadata"));}
        catch(ArchiveException error) when(error.Code=="AssetMemoryLimit"){return Capped();}
        RetainedBytes+=bytes;known.Add(key,result);return result;
    }
    private CinematicAuthoredPathResult Capped(){Partial=true;return new(CinematicAuthoredPathStatus.RetentionCapped);}
    public void Dispose()
    {
        if(disposed)return;disposed=true;foreach(var lease in leases)lease.Dispose();leases.Clear();known.Clear();RetainedBytes=0;
    }
}
