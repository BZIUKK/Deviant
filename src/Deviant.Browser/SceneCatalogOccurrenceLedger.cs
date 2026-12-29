using System.Globalization;
using System.Numerics;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

/// <summary>A placed catalog occurrence, not a GameObject/role registration. A complete instance
/// path distinguishes reuse of the same catalog, companion, native entity and NODE.</summary>
public sealed record SceneCatalogOccurrence(ResourceIdentity SceneOwner, SourceRevision Revision,
    uint CatalogId, ResourceIdentity Catalog, ResourceIdentity Companion, ResourceIdentity Node,
    IReadOnlyList<ResourceIdentity> InstancePath, Matrix4x4 World, DecodedExtent NodeExtent,
    DecodedExtent CatalogReferenceExtent, SourceExtent CatalogTableExtent)
{
    public Matrix4x4? ContainerWorld { get; init; }
}
public enum SceneCatalogOccurrenceMultiplicity { Zero, One, Multiple }
public sealed record SceneCatalogOccurrenceMatches(SceneCatalogOccurrenceMultiplicity Multiplicity,
    IReadOnlyList<SceneCatalogOccurrence> Candidates, bool ScopeComplete);

/// <summary>Opt-in metadata ledger. Observe only already admitted native directories; never opens
/// companion bodies on its own. Each exact directory/path is projected atomically and its child
/// scopes remain incomplete until observed. Catalog equality alone never resolves a role.</summary>
public sealed class SceneCatalogOccurrenceLedger : IDisposable
{
    public const int MaximumOccurrences = 4096, MaximumDepth = 64;
    private readonly AssetMemoryBudget budget;
    private readonly Dictionary<string,SceneCatalogOccurrence> occurrences = new(StringComparer.Ordinal);
    private readonly HashSet<string> visited = new(StringComparer.Ordinal);
    private readonly List<IDisposable> retained = [];
    private ArchiveSnapshot? pinned;
    private readonly HashSet<uint> observedPackages=[];
    private int unresolved;
    private bool disposed;
    public SceneCatalogOccurrenceLedger(ResourceIdentity sceneOwner,SourceRevision revision,AssetMemoryBudget budget)
    {
        ArgumentNullException.ThrowIfNull(sceneOwner);ArgumentNullException.ThrowIfNull(revision);ArgumentNullException.ThrowIfNull(budget);
        if(sceneOwner.MemberPath is not null||sceneOwner.IndexContentId!=revision.IndexContentId)throw new ArgumentException("Expected exact scene owner.");
        SceneOwner=sceneOwner;Revision=revision;this.budget=budget;
    }
    public ResourceIdentity SceneOwner {get;}
    public SourceRevision Revision {get;}
    public int Unresolved {get{EnsureCurrent();return unresolved;}}
    public bool ScopeComplete {get{EnsureCurrent();return visited.Contains("")&&unresolved==0&&occurrences.Keys.All(visited.Contains);}}
    public IReadOnlyList<SceneCatalogOccurrence> Occurrences {get{EnsureCurrent();return Array.AsReadOnly(occurrences.Values.ToArray());}}
    public SceneCatalogOccurrenceMatches Find(uint catalogId,ResourceIdentity catalog) => Match(SceneOwner,Revision,catalogId,catalog,Occurrences,ScopeComplete);
    public SceneCatalogOccurrenceMatches FindSceneRoot(SceneScriptGameObjectLink link)
    {
        if(link.Revision!=Revision||link.Root is not {} root||root.Scene!=SceneOwner)throw new InvalidDataException("Script scene owner is not this exact revision and section.");
        return Find(root.CatalogId,root.Catalog);
    }

    public async Task ObserveAsync(ArchiveSnapshot snapshot, NativeObjectDirectoryDocument directory,
        IReadOnlyList<SourceExtent> physicalExtents,IReadOnlyList<ResourceIdentity>? parentPath=null,CancellationToken token=default)
    {
        ObjectDisposedException.ThrowIf(disposed,this);token.ThrowIfCancellationRequested();
        parentPath??=[];
        if(directory.Revision!=Revision||new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)!=Revision||parentPath.Count>=MaximumDepth)
            throw new InvalidDataException("Foreign or out-of-bound scene occurrence scope.");
        var key=PathKey(parentPath);
        if(visited.Contains(key))throw new InvalidDataException("Duplicate occurrence scope.");
        var ancestorContainers=new HashSet<ResourceIdentity>{SceneOwner};var parentWorld=Matrix4x4.Identity;
        ResourceIdentity expected=SceneOwner;
        for(int i=0;i<parentPath.Count;i++)
        {
            if(!occurrences.TryGetValue(PathKey(parentPath.Take(i+1)),out var parent)||!ancestorContainers.Add(parent.Companion))
                throw new InvalidDataException("Unqualified or cyclic occurrence parent path.");
            expected=parent.Companion;parentWorld=parent.World;
        }
        if(directory.Identity!=expected)throw new InvalidDataException("Directory does not match exact parent companion.");
        EnsureCurrent();
        var localPackages=new HashSet<uint>{snapshot.RequireRecord(directory.Identity.Ordinal).Package};
        EnsureSnapshot(snapshot,localPackages);
        var frames=directory.Objects;
        using var scratch=budget.Reserve(checked(1024L*1024+frames.Count*2048L+frames.Count(f=>f.NativeType==NodeRecordReader.NativeType)*(8192L+physicalExtents.Count*32L)),"catalog occurrence metadata projection");
        var records=frames.Where(f=>f.NativeType==NodeRecordReader.NativeType).Select(f=>new NodeRecordReader().Read(f,Revision,physicalExtents,token:token).Value).OfType<SceneNodeRecord>().ToArray();
        var graph=new SceneHierarchyBuilder().Build(directory,records,token:token);
        var nodes=graph.Nodes.ToDictionary(n=>n.Identity);
        var resolver=new NativeReferenceResolver(directory);using var bindings=new NativeCatalogBindingResolver();
        var pending=new List<SceneCatalogOccurrence>();var leases=new List<IDisposable>();int unknown=0;
        try
        {
            foreach(var frame in frames.Where(f=>f.NativeType==SceneCatalogInstanceReader.NativeType))
            {
                token.ThrowIfCancellationRequested();
                if(occurrences.Count+pending.Count>=MaximumOccurrences)throw new InvalidDataException("Catalog occurrence cap exceeded.");
                if(!new SceneEntityReader().TryRead(frame,out var entity,out _,token)||entity?.Node is not {ResourceType:NodeRecordReader.NativeType} nodeRef||
                   resolver.Resolve(nodeRef) is not {Status:ReferenceStatus.Unique,Candidates.Count:1} nodeMatch||
                   !nodes.TryGetValue(nodeMatch.Candidates[0],out var node)||node.TransformStatus!=SceneTransformStatus.Available||
                   node.WorldTransform is null||!SceneTransformMath.TryRead(node.WorldTransform,out var local)||
                   !TryCompose(local,parentWorld,out var world)||
                   !new SceneCatalogInstanceReader().TryRead(frame,entity,out var instance,out _,token)||instance is null||
                   !uint.TryParse(instance.Catalog.Id,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0)
                {unknown++;continue;}
                var binding=await bindings.ResolveAsync(snapshot,directory,node.Identity,instance,token,resolver).ConfigureAwait(false);
                if(!binding.Relationship.Evidence.Verified||binding.CompanionIdentity is not {} companion||binding.CatalogExtent is not {} table)
                {unknown++;continue;}
                var row=snapshot.RequireRecord(binding.CatalogIdentity.Ordinal);
                localPackages.Add(row.Package);
                if(row.Type!=3||row.Id!=id||ancestorContainers.Contains(companion)){unknown++;continue;}
                var path=Array.AsReadOnly(parentPath.Append(instance.Identity).ToArray());
                var occurrence=new SceneCatalogOccurrence(SceneOwner,Revision,id,binding.CatalogIdentity,companion,node.Identity,path,world,
                    node.Record.PayloadExtent,instance.FieldExtents["Catalog"],table){ContainerWorld=local};
                leases.Add(budget.Reserve(checked(4096L+path.Count*512L),"catalog occurrence ledger"));pending.Add(occurrence);
            }
            token.ThrowIfCancellationRequested();
            EnsureSnapshot(snapshot,localPackages.Concat(observedPackages));
            var keys=pending.Select(p=>PathKey(p.InstancePath)).ToArray();
            if(keys.Distinct(StringComparer.Ordinal).Count()!=keys.Length||keys.Any(occurrences.ContainsKey))throw new InvalidDataException("Duplicate exact instance path.");
            leases.Add(budget.Reserve(checked(1024L+parentPath.Count*512L),"catalog occurrence scope"));
            foreach(var item in pending)occurrences.Add(PathKey(item.InstancePath),item);
            visited.Add(key);unresolved=checked(unresolved+unknown);retained.AddRange(leases);leases.Clear();
            pinned=snapshot;observedPackages.UnionWith(localPackages);
        }
        finally{foreach(var lease in leases)lease.Dispose();}
    }

    /// <summary>Exact typed equality only; names and aliases have no part in matching. Repeated
    /// paths are invalid evidence, not multiple distinct occurrences.</summary>
    public static SceneCatalogOccurrenceMatches Match(ResourceIdentity sceneOwner,SourceRevision revision,uint catalogId,
        ResourceIdentity catalog,IReadOnlyList<SceneCatalogOccurrence> source,bool scopeComplete)
    {
        if(catalogId==0||catalog.MemberPath is not null||catalog.IndexContentId!=revision.IndexContentId||source.Count>MaximumOccurrences)
            throw new ArgumentException("Invalid catalog candidate scope.");
        var paths=new HashSet<string>(StringComparer.Ordinal);var matches=new List<SceneCatalogOccurrence>();
        foreach(var row in source)
        {
            if(row.SceneOwner!=sceneOwner||row.Revision!=revision||row.CatalogId==0||row.Catalog.MemberPath is not null||row.Companion.MemberPath is not null||
                row.Catalog.IndexContentId!=revision.IndexContentId||row.Companion.IndexContentId!=revision.IndexContentId||row.Node.IndexContentId!=revision.IndexContentId||row.Node.MemberPath is null||
                row.InstancePath.Count is <1 or >MaximumDepth||row.InstancePath.Any(p=>p.IndexContentId!=revision.IndexContentId||p.MemberPath is null)||
                row.InstancePath[0].Ordinal!=sceneOwner.Ordinal||row.InstancePath[^1].Ordinal!=row.Node.Ordinal||
                !TryCompose(row.World,Matrix4x4.Identity,out _)||!paths.Add(PathKey(row.InstancePath)))
                throw new InvalidDataException("Foreign, invalid or duplicate occurrence evidence.");
            if(row.CatalogId==catalogId&&row.Catalog==catalog)matches.Add(row);
        }
        return new(matches.Count switch{0=>SceneCatalogOccurrenceMultiplicity.Zero,1=>SceneCatalogOccurrenceMultiplicity.One,_=>SceneCatalogOccurrenceMultiplicity.Multiple},matches.AsReadOnly(),scopeComplete);
    }
    public static bool TryCompose(Matrix4x4 local,Matrix4x4 parent,out Matrix4x4 world)
    {
        world=default;if(!Affine(local)||!Affine(parent))return false;world=local*parent;return Affine(world);
        static bool Affine(Matrix4x4 m)=>m.M14==0&&m.M24==0&&m.M34==0&&m.M44==1&&
            float.IsFinite(m.M11)&&float.IsFinite(m.M12)&&float.IsFinite(m.M13)&&float.IsFinite(m.M21)&&float.IsFinite(m.M22)&&float.IsFinite(m.M23)&&
            float.IsFinite(m.M31)&&float.IsFinite(m.M32)&&float.IsFinite(m.M33)&&float.IsFinite(m.M41)&&float.IsFinite(m.M42)&&float.IsFinite(m.M43);
    }
    public void EnsureCurrent()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(pinned is null)return;
        try{EnsureSnapshot(pinned,observedPackages);}catch(ArchiveException){Dispose();throw;}
    }
    private static void EnsureSnapshot(ArchiveSnapshot snapshot,IEnumerable<uint> packages)
    {
        var provider=new FileRevisionProvider();
        if(provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp)throw new ArchiveException("SourceChanged","Catalog occurrence index changed.");
        foreach(var package in packages.Distinct())
        {
            var volume=snapshot.Volumes.SingleOrDefault(v=>v.Package==package);
            if(volume is null||provider.Capture(volume.FilePath)!=volume.Stamp)throw new ArchiveException("SourceChanged","Catalog occurrence volume changed.");
        }
    }
    private static string PathKey(IEnumerable<ResourceIdentity> path)=>string.Concat(path.Select(id=>$"{id.Key.Length}:{id.Key}"));
    public void Dispose(){if(disposed)return;disposed=true;foreach(var r in retained)r.Dispose();retained.Clear();occurrences.Clear();visited.Clear();}
}
