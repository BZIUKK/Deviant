using System.Globalization;
using System.Numerics;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

/// <summary>Optional evidence from an already completed fresh scene traversal, not role placement.
/// Null on provisional/model/cache snapshots. A noncomplete result qualifies only listed paths.</summary>
public sealed record SettledSceneCatalogEvidence(ResourceIdentity SceneOwner,SourceRevision Revision,
    IReadOnlyList<SceneCatalogOccurrence> Candidates,bool ScopeComplete,int Unresolved,bool Capped)
{
    public SceneCatalogOccurrenceMatches Find(uint catalogId,ResourceIdentity catalog)=>
        SceneCatalogOccurrenceLedger.Match(SceneOwner,Revision,catalogId,catalog,Candidates,ScopeComplete);
}

/// <summary>Bounded capture of existing traversal receipts. Its compact rows share the already
/// charged per-catalog graph reservation, paths and immutable source extents (no extra I/O or
/// optional admission). The normal traversal remains authoritative and never depends on capture.</summary>
internal sealed class SceneCatalogTraversalCapture(ResourceIdentity scene,SourceRevision revision,bool fullScope)
{
    internal const int MaximumCapture=128;
    private readonly List<SceneCatalogOccurrence> rows=[];
    private readonly Dictionary<string,SceneCatalogOccurrence> paths=new(StringComparer.Ordinal);
    private int unresolved;
    private bool capped;
    internal void Unknown(int count=1)=>unresolved=checked(unresolved+Math.Max(0,count));
    internal void Accept(ArchiveSnapshot snapshot,SceneCatalogInstance instance,ResourceIdentity node,DecodedExtent? nodeExtent,
        Matrix4x4 world,Matrix4x4? containerWorld,IReadOnlyList<ResourceIdentity> path,ResourceIdentity catalog,ResourceIdentity companion,
        AssetRelationship? relationship,SourceExtent? table,string? verifiedTableSha=null)
    {
        if(capped)return;
        if(rows.Count>=MaximumCapture){capped=true;return;}
        if(snapshot.IndexContentId!=revision.IndexContentId||snapshot.PhysicalSourceStamp!=revision.PhysicalSourceStamp||nodeExtent is null||nodeExtent.Container.Ordinal!=node.Ordinal||containerWorld is not {} local||relationship is null||!relationship.Evidence.Verified||relationship.Source!=node||
            relationship.Reference.ResourceType!=3||relationship.Reference.Id!=instance.Catalog.Id||
            relationship.Evidence.DecodedExtent!=instance.FieldExtents.GetValueOrDefault("Catalog")||
            relationship.Evidence.PhysicalExtent!=table||table?.PayloadSha256 is not {Length:64} sha||
            (verifiedTableSha is not null&&verifiedTableSha!=sha)||relationship.NavigationTarget!=catalog||
            instance.Catalog.ResourceType!=3||!uint.TryParse(instance.Catalog.Id,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id==0||
            catalog.MemberPath is not null||companion.MemberPath is not null||catalog.IndexContentId!=revision.IndexContentId||companion.IndexContentId!=revision.IndexContentId||
            catalog.Ordinal<0||catalog.Ordinal>=snapshot.Records.Count||companion.Ordinal<0||companion.Ordinal>=snapshot.Records.Count||
            snapshot.Records[(int)catalog.Ordinal] is not {Type:3,Validity:ResourceValidity.Valid} catalogRow||catalogRow.Id!=id||snapshot.Records[(int)companion.Ordinal] is not {Type:29,Validity:ResourceValidity.Valid}||
            path.Count is <1 or >SceneCatalogOccurrenceLedger.MaximumDepth||path[0].Ordinal!=scene.Ordinal||path[^1]!=instance.Identity||
            path.Any(p=>p.IndexContentId!=revision.IndexContentId||p.MemberPath is null)||
            table.RelativeSource!=catalogRow.VolumeName||table.Offset!=catalogRow.Offset||table.Length<20||table.Length>catalogRow.StoredSize||
            node.Ordinal!=instance.Identity.Ordinal||node.MemberPath is null||node.IndexContentId!=revision.IndexContentId||
            !SceneCatalogOccurrenceLedger.TryCompose(world,Matrix4x4.Identity,out _))
        {Unknown();return;}
        var parentWorld=Matrix4x4.Identity;
        if(path.Count>1)
        {
            if(!paths.TryGetValue(Key(path.Take(path.Count-1)),out var parent)||parent.Companion.Ordinal!=instance.Identity.Ordinal){Unknown();return;}
            parentWorld=parent.World;
        }
        if(!SceneCatalogOccurrenceLedger.TryCompose(local,parentWorld,out var composed)||composed!=world){Unknown();return;}
        var key=Key(path);
        if(paths.ContainsKey(key)){Unknown();return;}
        // The retained path is the immutable array already carried by CatalogWork.
        var receipt=new SceneCatalogOccurrence(scene,revision,id,catalog,companion,node,Array.AsReadOnly(path.ToArray()),world,nodeExtent,
            instance.FieldExtents["Catalog"],table){ContainerWorld=local};
        rows.Add(receipt);paths.Add(key,receipt);
    }
    private static string Key(IEnumerable<ResourceIdentity> path)=>string.Concat(path.Select(p=>$"{p.Key.Length}:{p.Key}"));
    internal SettledSceneCatalogEvidence Finish()=>new(scene,revision,Array.AsReadOnly(rows.ToArray()),fullScope&&!capped&&unresolved==0,unresolved,capped);
}
