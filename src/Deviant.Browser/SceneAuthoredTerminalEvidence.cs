using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Deviant.Assets;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

/// <summary>Compact, pointer-free exact terminal witness captured from a fully parsed directory
/// and hierarchy. No mesh, runtime registration or raw native payload is retained.</summary>
public sealed record SceneAuthoredTerminalEvidence(ResourceIdentity Container,SourceRevision Revision,
    IReadOnlyList<ResourceIdentity> InstancePath,ResourceIdentity Terminal,uint NativeId,ResourceIdentity Node,
    Matrix4x4 ContainerWorld,DecodedExtent NodeExtent,DecodedExtent NodeReferenceExtent,IReadOnlyList<SourceExtent> PhysicalExtents)
{
    internal static (SceneAuthoredPathStatus Status,SceneAuthoredTerminalEvidence? Evidence) Read(
        NativeObjectDirectoryDocument directory,NativeObjectFrame frame,NativeReferenceResolver resolver,
        IReadOnlyDictionary<ResourceIdentity,SceneHierarchyNode> nodes,IReadOnlyList<ResourceIdentity> path,
        IReadOnlyList<SourceExtent> extents,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(frame.NativeType!=2064||frame.NativeId==0||frame.Identity.IndexContentId!=directory.Revision.IndexContentId||
            frame.Identity.Ordinal!=directory.Identity.Ordinal||frame.Identity.MemberPath is null)
            return (SceneAuthoredPathStatus.Malformed,null);
        var terminal=resolver.Resolve(new(IdentifierNamespace.Native,frame.NativeId.ToString(CultureInfo.InvariantCulture),frame.Identity,2064));
        if(terminal.Status!=ReferenceStatus.Unique||terminal.Candidates[0]!=frame.Identity)
            return (terminal.Status==ReferenceStatus.Ambiguous?SceneAuthoredPathStatus.Ambiguous:SceneAuthoredPathStatus.Missing,null);
        if(!new SceneEntityReader().TryRead(frame,out var entity,out _,token)||entity is null||entity.ClassCount!=4||
            entity.Node is not {ResourceType:NodeRecordReader.NativeType} nodeRef||frame.RawPayload.Length<entity.NextClassOffset+12||
            !frame.RawPayload.Span.Slice(entity.NextClassOffset,8).SequenceEqual("TRANSFOR"u8)||
            BinaryPrimitives.ReadUInt32LittleEndian(frame.RawPayload.Span[(entity.NextClassOffset+8)..])!=2||
            nodeRef.Owner!=frame.Identity||nodeRef.Namespace!=IdentifierNamespace.Native||
            !uint.TryParse(nodeRef.Id,NumberStyles.None,CultureInfo.InvariantCulture,out var nodeId)||nodeId==0)
            return (SceneAuthoredPathStatus.Malformed,null);
        var target=resolver.Resolve(nodeRef);
        if(target.Status!=ReferenceStatus.Unique)
            return (target.Status==ReferenceStatus.Ambiguous?SceneAuthoredPathStatus.Ambiguous:SceneAuthoredPathStatus.Missing,null);
        if(!nodes.TryGetValue(target.Candidates[0],out var node))return (SceneAuthoredPathStatus.Missing,null);
        if(node.Record.Revision!=directory.Revision||node.Record.NativeId!=nodeId||
            node.Record.PayloadExtent.Container.Ordinal!=directory.Identity.Ordinal||node.Record.PayloadExtent.Length!=NodeRecordReader.PayloadBytes||
            node is not {TransformStatus:SceneTransformStatus.Available,WorldTransform:{ } transform}||
            !SceneTransformMath.TryRead(transform,out var world)||!SceneCatalogOccurrenceLedger.TryCompose(world,Matrix4x4.Identity,out _))
            return (SceneAuthoredPathStatus.Malformed,null);
        return (SceneAuthoredPathStatus.QualifiedObservedPath,new(directory.Identity,directory.Revision,path,frame.Identity,frame.NativeId,
            node.Identity,world,node.Record.PayloadExtent,entity.FieldExtents["Node"],extents));
    }
}
