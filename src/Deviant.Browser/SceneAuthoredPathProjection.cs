using System.Globalization;
using System.Numerics;
using Deviant.Assets;
using Deviant.Formats.Narrative;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

public enum SceneAuthoredPathStatus { Unavailable, Foreign, Missing, Ambiguous, Malformed, QualifiedObservedPath }
public sealed record SceneAuthoredPathReceipt(ResourceIdentity Group,ulong ChildGuid,ulong MeshGuid,SourceRevision Revision,
    ResourceIdentity Scene,IReadOnlyList<ResourceIdentity> InstancePath,ResourceIdentity Terminal,ResourceIdentity Node,
    Matrix4x4 StoredWorld,SourceExtent GroupExtent,IReadOnlyList<SourceExtent> TerminalExtents,DecodedExtent NodeExtent,
    bool ObservedScopeComplete,GameObjectSceneRoot Root,IReadOnlyList<SceneCatalogOccurrence> CatalogOccurrences,
    IReadOnlyList<GameObjectAuthoredPathEntry> AuthoredEntries,DecodedExtent TerminalNodeReferenceExtent)
{
    public ResourceIdentity? MeshGroup {get;init;}
    public SourceExtent? MeshGroupExtent {get;init;}
    public CinematicAuthoredPathEvidence? RegistryBinding {get;init;}
}
public sealed record SceneAuthoredPathResult(SceneAuthoredPathStatus Status,SceneAuthoredPathReceipt? Receipt=null);

/// <summary>Projects the exact authored QdTransform Path into an already observed scene branch.
/// This is stored scene evidence only: runtime catalog instance remapping, animation roles and
/// activation remain unverified. No source opens, native pointers, name matching or fallback.</summary>
public static class SceneAuthoredPathProjection
{
    public static SceneAuthoredPathResult Project(GameObjectRegistryGroup group,ulong childGuid,GameObjectSceneRoot root,
        SettledSceneCatalogEvidence evidence,NativeObjectDirectoryDocument terminalDirectory,SceneHierarchy terminalHierarchy,
        IReadOnlyList<SourceExtent> terminalExtents,CancellationToken token=default)=>
        ProjectCore(group,group,childGuid,root,evidence,terminalDirectory,terminalHierarchy,terminalExtents,token,null);

    /// <summary>Only already-settled compact receipts. Missing/capped data never triggers a read.</summary>
    public static SceneAuthoredPathResult Project(GameObjectRegistryGroup group,ulong childGuid,GameObjectSceneRoot root,
        SettledSceneCatalogEvidence evidence,CancellationToken token=default)=>
        ProjectCore(group,group,childGuid,root,evidence,null,null,null,token,null);

    /// <summary>Uses the independently resolved registry declarations and membership receipts
    /// retained on a current script link. Separate groups never become a synthetic merged group.</summary>
    public static SceneAuthoredPathResult Project(SceneScriptGameObjectLink link,SettledSceneCatalogEvidence evidence,
        CancellationToken token=default)=>ProjectLinked(link,evidence,null,null,null,token);

    public static SceneAuthoredPathResult Project(SceneScriptGameObjectLink link,SettledSceneCatalogEvidence evidence,
        NativeObjectDirectoryDocument terminalDirectory,SceneHierarchy terminalHierarchy,IReadOnlyList<SourceExtent> terminalExtents,
        CancellationToken token=default)=>ProjectLinked(link,evidence,terminalDirectory,terminalHierarchy,terminalExtents,token);

    private static SceneAuthoredPathResult ProjectLinked(SceneScriptGameObjectLink link,SettledSceneCatalogEvidence evidence,
        NativeObjectDirectoryDocument? directory,SceneHierarchy? hierarchy,IReadOnlyList<SourceExtent>? extents,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var status=ResolveLinkedMeshGroup(link,evidence.Revision,out var meshGroup,out var binding);
        if(status!=SceneAuthoredPathStatus.QualifiedObservedPath)return new(status);
        return ProjectCore(link.Group!,meshGroup!,link.Declaration!.Guid,link.Root!,evidence,directory,hierarchy,extents,token,binding);
    }

    internal static SceneAuthoredPathStatus ResolveLinkedMeshGroup(SceneScriptGameObjectLink link,SourceRevision revision,
        out GameObjectRegistryGroup? meshGroup,out CinematicAuthoredPathEvidence? binding)
    {
        meshGroup=null;binding=null;
        if(link.Revision!=revision||link.RegistryStatus!=GameObjectRegistryStatus.Unique||
            link.Group is not {Complete:true} group||group.Revision!=revision||link.Declaration is not {} child||
            link.RootDeclaration is not {} mesh||link.Root is not {} root||
            link.Alias.NestedKey is not {Status:MovieAliasNestedKeyStatus.Unique,Key:{} key,Context:{} aliasContext}||key!=child.Guid||
            aliasContext.Identifier!=0||aliasContext.ValueOffset is null||
            !(aliasContext.Status==MovieAliasTargetContextStatus.Numeric||aliasContext.Status==MovieAliasTargetContextStatus.Text&&aliasContext.StoredText=="")||
            child.GroupIdentity!=group.Identity||!group.Objects.Contains(child)||mesh.Catalog?.CatalogId!=root.CatalogId||
            child.AuthoredPath is not {} path||path.MeshGuid!=mesh.Guid)
            return SceneAuthoredPathStatus.Foreign;
        if(group.Objects.Count(o=>o.Guid==child.Guid)!=1)return SceneAuthoredPathStatus.Ambiguous;
        // Existing direct same-group fixtures have no retained resolution envelopes. Keep that
        // evidence path only for exactly the same declared group; never fall back across groups.
        if(link.TargetRegistryResolution is null&&link.MeshRegistryResolution is null)
        {
            if(mesh.GroupIdentity!=group.Identity||!group.Objects.Contains(mesh))return SceneAuthoredPathStatus.Unavailable;
            if(group.Objects.Count(o=>o.Guid==mesh.Guid)!=1)return SceneAuthoredPathStatus.Ambiguous;
            meshGroup=group;return SceneAuthoredPathStatus.QualifiedObservedPath;
        }
        if(link.TargetRegistryResolution is not {} target||link.MeshRegistryResolution is not {} meshResolution)
            return SceneAuthoredPathStatus.Unavailable;
        if(target.Status==GameObjectRegistryStatus.Ambiguous||meshResolution.Status==GameObjectRegistryStatus.Ambiguous)
            return SceneAuthoredPathStatus.Ambiguous;
        if(target.Declaration!=child||target.Group!=group||target.Collection!=link.Collection||
            meshResolution.Declaration!=mesh||meshResolution.Group is not {Complete:true} parent||
            parent.Revision!=revision||mesh.GroupIdentity!=parent.Identity||!parent.Objects.Contains(mesh))
            return SceneAuthoredPathStatus.Foreign;
        if(parent.Objects.Count(o=>o.Guid==mesh.Guid)!=1)return SceneAuthoredPathStatus.Ambiguous;
        if(parent.Identity!=group.Identity&&(parent.Objects.Any(o=>o.Guid==child.Guid)||group.Objects.Any(o=>o.Guid==mesh.Guid)))
            return SceneAuthoredPathStatus.Ambiguous;
        var result=CinematicAuthoredPathEvidenceReader.Resolve(link.Alias,target,revision,
            (guid,context,rev)=>guid==mesh.Guid&&context==path.Context&&rev==revision?meshResolution:
                new(GameObjectRegistryStatus.ContextUnavailable,null,null,null,null),
            id=>id==root.CatalogId?root:null);
        if(result.Status==CinematicAuthoredPathStatus.Ambiguous)return SceneAuthoredPathStatus.Ambiguous;
        if(result.Status!=CinematicAuthoredPathStatus.QualifiedSceneRoot||result.Evidence is not {Root:{} proof} valid||
            proof.Mesh.Group!=parent.Identity||valid.Child.Group!=group.Identity||proof.Scene!=root)
            return SceneAuthoredPathStatus.Unavailable;
        meshGroup=parent;binding=valid;return SceneAuthoredPathStatus.QualifiedObservedPath;
    }

    private static SceneAuthoredPathResult ProjectCore(GameObjectRegistryGroup group,GameObjectRegistryGroup meshGroup,ulong childGuid,GameObjectSceneRoot root,
        SettledSceneCatalogEvidence evidence,NativeObjectDirectoryDocument? terminalDirectory,SceneHierarchy? terminalHierarchy,
        IReadOnlyList<SourceExtent>? terminalExtents,CancellationToken token,CinematicAuthoredPathEvidence? binding)
    {
        token.ThrowIfCancellationRequested();
        if(terminalDirectory is null&&(evidence.Capped||evidence.AuthoredTerminalsCapped||evidence.AuthoredTerminals.Count>SceneCatalogTraversalCapture.MaximumTerminalCapture))
            return new(SceneAuthoredPathStatus.Unavailable);
        if(!group.Complete||!meshGroup.Complete||meshGroup.Revision!=evidence.Revision||meshGroup.Identity.MemberPath is not null||
           meshGroup.Identity.IndexContentId!=evidence.Revision.IndexContentId||!ValidExtent(meshGroup.Source)||
           group.Identity.MemberPath is not null||group.Revision!=evidence.Revision||
           group.Identity.IndexContentId!=evidence.Revision.IndexContentId||root.Scene!=evidence.SceneOwner||
           root.Catalog.IndexContentId!=evidence.Revision.IndexContentId||root.Catalog.MemberPath is not null||
           terminalDirectory is not null&&(terminalDirectory.Revision!=evidence.Revision||terminalDirectory.Identity.MemberPath is not null||
           terminalHierarchy?.Container!=terminalDirectory.Identity||terminalHierarchy.Revision!=evidence.Revision||
           terminalExtents is null||terminalExtents.Count is <1 or >4096||terminalExtents.Any(e=>!ValidExtent(e)))||
           !ValidExtent(group.Source)||!ValidExtent(root.CatalogTableExtent)||!ValidExtent(root.DependencyPairExtent)||
           !ValidSha(root.DependencySha256))
            return new(SceneAuthoredPathStatus.Foreign);
        var children=group.Objects.Where(o=>o.Guid==childGuid).Take(2).ToArray();
        if(children.Length!=1)return new(children.Length==0?SceneAuthoredPathStatus.Missing:SceneAuthoredPathStatus.Ambiguous);
        var child=children[0];
        if(child.AuthoredPathStatus==GameObjectAuthoredPathStatus.Ambiguous)return new(SceneAuthoredPathStatus.Ambiguous);
        if(child.AuthoredPathStatus==GameObjectAuthoredPathStatus.Malformed)return new(SceneAuthoredPathStatus.Malformed);
        if(child.AuthoredPathStatus!=GameObjectAuthoredPathStatus.Qualified||child.AuthoredPath is not {} path)return new(SceneAuthoredPathStatus.Unavailable);
        var meshes=meshGroup.Objects.Where(o=>o.Guid==path.MeshGuid).Take(2).ToArray();
        if(meshes.Length!=1)return new(meshes.Length==0?SceneAuthoredPathStatus.Missing:SceneAuthoredPathStatus.Ambiguous);
        if(meshes[0].Catalog?.CatalogId!=root.CatalogId||child.GroupIdentity!=group.Identity||
            meshes[0].GroupIdentity!=meshGroup.Identity||path.Context.Identifier!=0||path.Context.ValueOffset is null||
            !(path.Context.Status==MovieAliasTargetContextStatus.Numeric||path.Context.Status==MovieAliasTargetContextStatus.Text&&path.Context.StoredText=="")||
            path.Entries.Count is <2 or >GameObjectRegistryReader.MaximumAuthoredPathEntries||
            path.Entries.Select(e=>e.Guid).Distinct().Count()!=path.Entries.Count||
            !InGroup(path.MeshGuidExtent)||!InGroup(path.ArrayExtent)||path.Entries.Any(e=>!InGroup(e.GuidExtent)||!InGroup(e.TypeExtent)||!InGroup(e.IdExtent)))
            return new(SceneAuthoredPathStatus.Malformed);
        var terminal=path.Entries[0];
        // Only the independently proven TRANSFOR v2 endpoint and ENTCATLG v2 ancestors.
        if(terminal.Type!=2064||path.Entries.Skip(1).Any(e=>e.Type!=SceneCatalogInstanceReader.NativeType))
            return new(SceneAuthoredPathStatus.Unavailable);
        if(evidence.Candidates.Count>SceneCatalogOccurrenceLedger.MaximumOccurrences||
            evidence.ScopeComplete&&(evidence.Capped||evidence.Unresolved!=0)||
            terminalDirectory?.Objects.Count>Deviant.Formats.Containers.NativeObjectDirectoryReader.MaximumObjects||
            terminalHierarchy?.Nodes.Count>Deviant.Formats.Containers.NativeObjectDirectoryReader.MaximumObjects)return new(SceneAuthoredPathStatus.Malformed);
        var expected=path.Entries.Skip(1).Reverse().ToArray();
        var accepted=new List<SceneCatalogOccurrence>(expected.Length);
        var parent=Matrix4x4.Identity;var previous=Array.Empty<ResourceIdentity>();var expectedContainer=evidence.SceneOwner;
        foreach(var step in expected)
        {
            token.ThrowIfCancellationRequested();
            var matches=evidence.Candidates.Where(o=>o.InstancePath.Count==previous.Length+1&&
                o.InstancePath.Take(previous.Length).SequenceEqual(previous)&&
                Typed(o.InstancePath[^1],step.Type,step.Id)).Take(2).ToArray();
            if(matches.Length!=1)return new(matches.Length==0?SceneAuthoredPathStatus.Missing:SceneAuthoredPathStatus.Ambiguous);
            var row=matches[0];
            if(row.SceneOwner!=evidence.SceneOwner||row.Revision!=evidence.Revision||
                row.InstancePath[^1].Ordinal!=expectedContainer.Ordinal||row.Node.Ordinal!=expectedContainer.Ordinal||
                row.InstancePath.Any(x=>x.IndexContentId!=evidence.Revision.IndexContentId)||
                row.Companion.IndexContentId!=evidence.Revision.IndexContentId||row.Companion.MemberPath is not null||
                row.ContainerWorld is not {} local||!SceneCatalogOccurrenceLedger.TryCompose(local,parent,out var world)||world!=row.World||
                !ValidExtent(row.CatalogTableExtent)||row.Catalog.IndexContentId!=evidence.Revision.IndexContentId||row.Catalog.MemberPath is not null||
                row.NodeExtent.Container.Ordinal!=expectedContainer.Ordinal||row.CatalogReferenceExtent.Container.Ordinal!=expectedContainer.Ordinal||
                row.Node.IndexContentId!=evidence.Revision.IndexContentId||!Typed(row.Node,NodeRecordReader.NativeType,NativeId(row.Node)))return new(SceneAuthoredPathStatus.Malformed);
            accepted.Add(row);parent=world;previous=row.InstancePath.ToArray();expectedContainer=row.Companion;
        }
        if(terminalDirectory is null)
        {
            var exact=evidence.AuthoredTerminals.Where(t=>t.Container==expectedContainer&&t.InstancePath.SequenceEqual(previous)&&t.NativeId==terminal.Id).Take(2).ToArray();
            if(exact.Length!=1)return new(exact.Length==0?SceneAuthoredPathStatus.Unavailable:SceneAuthoredPathStatus.Ambiguous);
            var t=exact[0];
            if(t.Revision!=evidence.Revision||t.Terminal.Ordinal!=expectedContainer.Ordinal||t.Node.Ordinal!=expectedContainer.Ordinal||
                t.Terminal.IndexContentId!=evidence.Revision.IndexContentId||t.Node.IndexContentId!=evidence.Revision.IndexContentId||
                !Typed(t.Terminal,2064,terminal.Id)||!Typed(t.Node,NodeRecordReader.NativeType,NativeId(t.Node))||
                t.NodeExtent.Container!=expectedContainer||t.NodeExtent.Length!=NodeRecordReader.PayloadBytes||
                t.NodeReferenceExtent.Container!=expectedContainer||t.NodeReferenceExtent.Length!=8||
                t.PhysicalExtents.Count is <1 or >4096||t.PhysicalExtents.Any(e=>!ValidExtent(e))||
                !SceneCatalogOccurrenceLedger.TryCompose(t.ContainerWorld,parent,out var world))
                return new(SceneAuthoredPathStatus.Malformed);
            return Finish(t.Terminal,t.Node,t.PhysicalExtents,t.NodeExtent,t.NodeReferenceExtent,world);
        }
        if(terminalDirectory.Identity!=expectedContainer)return new(SceneAuthoredPathStatus.Foreign);
        var frameMatches=terminalDirectory.Objects.Where(f=>f.NativeType==terminal.Type&&f.NativeId==terminal.Id).Take(2).ToArray();
        if(frameMatches.Length!=1)return new(frameMatches.Length==0?SceneAuthoredPathStatus.Missing:SceneAuthoredPathStatus.Ambiguous);
        var frame=frameMatches[0];
        if(!new SceneEntityReader().TryRead(frame,out var entity,out _,token)||entity is null||entity.ClassCount!=4||
            entity.Node is not {ResourceType:NodeRecordReader.NativeType} nodeRef||frame.RawPayload.Length<entity.NextClassOffset+12||
            !frame.RawPayload.Span.Slice(entity.NextClassOffset,8).SequenceEqual("TRANSFOR"u8)||
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frame.RawPayload.Span[(entity.NextClassOffset+8)..])!=2)
            return new(SceneAuthoredPathStatus.Malformed);
        // The caller already holds the qualified hierarchy. No reparsing or extra graph allocation.
        if(nodeRef.Owner!=frame.Identity||nodeRef.Namespace!=IdentifierNamespace.Native||
            !uint.TryParse(nodeRef.Id,NumberStyles.None,CultureInfo.InvariantCulture,out var nodeId))
            return new(SceneAuthoredPathStatus.Malformed);
        var nodes=terminalDirectory.Objects.Where(f=>f.NativeType==NodeRecordReader.NativeType&&f.NativeId==nodeId).Take(2).ToArray();
        if(nodes.Length!=1)return new(nodes.Length==0?SceneAuthoredPathStatus.Missing:SceneAuthoredPathStatus.Ambiguous);
        var nativeNode=nodes[0];
        var graphNodes=terminalHierarchy!.Nodes.Where(n=>n.Identity==nativeNode.Identity).Take(2).ToArray();
        if(graphNodes.Length!=1)return new(graphNodes.Length==0?SceneAuthoredPathStatus.Missing:SceneAuthoredPathStatus.Ambiguous);
        var node=graphNodes[0];
        if(node.Record.PayloadExtent!=nativeNode.PayloadExtent||node.Record.Revision!=evidence.Revision||node.Record.NativeId!=nodeId||
            !Typed(frame.Identity,terminal.Type,terminal.Id)||!Typed(nativeNode.Identity,NodeRecordReader.NativeType,nodeId))
            return new(SceneAuthoredPathStatus.Malformed);
        if(node is not {TransformStatus:SceneTransformStatus.Available,WorldTransform:{ } transform}||
            !SceneTransformMath.TryRead(transform,out var terminalWorld)||
            !SceneCatalogOccurrenceLedger.TryCompose(terminalWorld,parent,out var composed))
            return new(SceneAuthoredPathStatus.Malformed);
        return Finish(frame.Identity,node.Identity,terminalExtents!,node.Record.PayloadExtent,entity.FieldExtents["Node"],composed);

        SceneAuthoredPathResult Finish(ResourceIdentity terminalIdentity,ResourceIdentity nodeIdentity,IReadOnlyList<SourceExtent> extents,
            DecodedExtent nodeExtent,DecodedExtent nodeReference,Matrix4x4 composedWorld)=>
            new(SceneAuthoredPathStatus.QualifiedObservedPath,new(group.Identity,childGuid,path.MeshGuid,evidence.Revision,evidence.SceneOwner,
                Array.AsReadOnly(previous),terminalIdentity,nodeIdentity,composedWorld,group.Source,Array.AsReadOnly(extents.ToArray()),
                nodeExtent,evidence.ScopeComplete,root,accepted.AsReadOnly(),Array.AsReadOnly(path.Entries.ToArray()),nodeReference)
                {MeshGroup=meshGroup.Identity,MeshGroupExtent=meshGroup.Source,RegistryBinding=binding});
        bool InGroup(DecodedExtent e)=>e.Container==group.Identity&&e.Offset>=27&&e.Length>0&&e.Offset<=group.Source.Length-e.Length;
    }

    private static uint NativeId(ResourceIdentity identity)=>uint.TryParse(identity.MemberPath?.Split('/').LastOrDefault(),NumberStyles.None,CultureInfo.InvariantCulture,out var id)?id:0;
    private static bool Typed(ResourceIdentity identity,uint type,uint id)
    {
        var parts=identity.MemberPath?.Split('/');
        return parts is {Length:4}&&parts[0]=="dc-object"&&uint.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out _)&&
            uint.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out var t)&&t==type&&
            uint.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out var i)&&i==id;
    }
    private static bool ValidSha(string? sha)=>sha is {Length:64}&&sha.All(Uri.IsHexDigit);
    private static bool ValidExtent(SourceExtent e)=>e.Offset>=0&&e.Length>0&&e.Offset<=long.MaxValue-e.Length&&ValidSha(e.PayloadSha256);
}
