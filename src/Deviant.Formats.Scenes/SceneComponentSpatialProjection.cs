using System.Numerics;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

/// <summary>Stored native edge with both endpoints independently bound to exact scene node positions.</summary>
public sealed record SceneReferenceArrow(ResourceIdentity SourceNode, ResourceIdentity SourceEntity,
    ResourceIdentity TargetNode, ResourceIdentity TargetMember, SourceRevision Revision,
    string Field, ResourceReference Reference, DecodedExtent Extent, Vector3 SourcePosition, Vector3 TargetPosition);

public sealed record SceneReferenceArrowResult(IReadOnlyList<SceneReferenceArrow> Edges, int OmittedCount);

public static class SceneComponentSpatialProjection
{
    public const int MaximumArrows = 16;
    public static SceneReferenceArrowResult Build(SceneSectionDocument section,SceneComponentInspector inspector,
        ResourceIdentity sourceNode,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(section);ArgumentNullException.ThrowIfNull(inspector);
        ArgumentNullException.ThrowIfNull(sourceNode);token.ThrowIfCancellationRequested();
        if (section.SourceContainer != inspector.ContainerIdentity || section.Revision != inspector.Revision ||
            sourceNode.IndexContentId != section.SourceContainer.IndexContentId ||
            sourceNode.Ordinal != section.SourceContainer.Ordinal || sourceNode.MemberPath is null)
            return new([],0);
        var nodes = section.Hierarchy.Nodes.GroupBy(n=>n.Identity).Where(g=>g.Count()==1)
            .ToDictionary(g=>g.Key,g=>g.Single());
        if (!nodes.TryGetValue(sourceNode,out var source) || !TryPosition(source,out var from))
            return new([],0);

        var result = new List<SceneReferenceArrow>();
        var seen = new HashSet<(ResourceIdentity SourceMember,string Field,ResourceIdentity TargetMember)>();
        var targetNodes = new Dictionary<ResourceIdentity,ResourceIdentity?>();
        int omitted=0;
        foreach (var card in inspector.ReadNode(sourceNode,token))
        {
            token.ThrowIfCancellationRequested();
            if (card.Revision != section.Revision || card.Entity is null) continue;
            // ReadNode is already scoped, but retain the original explicit Node evidence as the arrow source.
            if (!card.References.Any(edge=>edge.Field=="Node" && edge.Resolution is {Status:ReferenceStatus.Unique,Candidates.Count:1}
                && edge.Resolution.Candidates[0]==sourceNode)) continue;
            foreach (var edge in card.References)
            {
                token.ThrowIfCancellationRequested();
                if (edge.Field=="Node" || edge.Source!=card.Identity || edge.Reference is not {Namespace:IdentifierNamespace.Native} reference ||
                    edge.Resolution is not {Status:ReferenceStatus.Unique,Candidates.Count:1}) continue;
                var target = edge.Resolution.Candidates[0];
                if (!seen.Add((edge.Source,edge.Field,target))) continue;
                if (!targetNodes.TryGetValue(target,out var targetNode))
                {
                    targetNode = null;
                    if (nodes.ContainsKey(target) && reference.ResourceType==NodeRecordReader.NativeType)
                        targetNode=target;
                    else
                    {
                        // A non-node native member becomes spatial ONLY through its own verified ENTITY Node field.
                        var targetCard=inspector.ReadEntity(target,token);
                        var binding=targetCard.References.SingleOrDefault(item=>item.Field=="Node");
                        if (binding is { Reference.ResourceType:NodeRecordReader.NativeType,
                            Resolution:{Status:ReferenceStatus.Unique,Candidates.Count:1} })
                            targetNode=binding.Resolution.Candidates[0];
                    }
                    targetNodes.Add(target,targetNode);
                }
                if (targetNode is null || targetNode==sourceNode || !nodes.TryGetValue(targetNode,out var targetRecord) ||
                    !TryPosition(targetRecord,out var to) || from==to) continue;
                if(result.Count>=MaximumArrows){omitted++;continue;}
                result.Add(new(sourceNode,card.Identity,targetNode,target,section.Revision,edge.Field,reference,edge.Extent,from,to));
            }
        }
        return new(result.AsReadOnly(),omitted);
    }

    private static bool TryPosition(SceneHierarchyNode node,out Vector3 position)
    {
        position=default;
        if(node.TransformStatus!=SceneTransformStatus.Available || node.WorldTransform is null ||
            !SceneTransformMath.TryRead(node.WorldTransform,out var matrix) ||
            matrix.M14!=0 || matrix.M24!=0 || matrix.M34!=0 || matrix.M44!=1) return false;
        position=matrix.Translation;
        return float.IsFinite(position.X)&&float.IsFinite(position.Y)&&float.IsFinite(position.Z);
    }
}