using Deviant.Core;
using Deviant.Assets;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

/// <summary>Friendly inspector status for an exact stored script target, never runtime activation.
/// The caller must revalidate its current registry selection/scene before invoking.</summary>
public sealed record SceneStoredTargetPresentation(string Text,string? RenderTreeKey)
{
    public static SceneStoredTargetPresentation Unknown {get;}=new("Stored script target not yet verified in this loaded view.",null);
    public static SceneStoredTargetPresentation Create(SceneScriptGameObjectLink link,SceneLoadedSection section,
        ArchiveSnapshot snapshot,RenderAssetSnapshot? resident)
    {
        if(link.RegistryStatus!=GameObjectRegistryStatus.Unique||link.Group is not {} group||link.Root is not {} root||
            link.Declaration is not {} child||child.AuthoredPath is not {} authored||link.RootDeclaration?.Guid!=authored.MeshGuid||
            link.Alias.NestedKey is not {Status:MovieAliasNestedKeyStatus.Unique,Key:{} key,Context:{} aliasContext}||key!=child.Guid||
            aliasContext.Identifier!=0||aliasContext.ValueOffset is null||!(aliasContext.Status==MovieAliasTargetContextStatus.Numeric||aliasContext.Status==MovieAliasTargetContextStatus.Text&&aliasContext.StoredText=="")||
            link.Revision!=group.Revision||!group.Objects.Contains(child)||resident?.CatalogOccurrenceEvidence is not {} evidence||
            resident.IncompletePreviewReason is not null||evidence.Capped||evidence.AuthoredTerminalsCapped)
            return Unknown;
        try
        {
            // The existing scene-context gate checks current, reliable index and volume stamps
            // and requires exact resident catalog source extents, without reading any payload.
            var context=SceneLinkedCutsceneContext.Create(link,section,snapshot);
            if(!SceneLinkedCutsceneContext.HasCurrentEvidence(snapshot,resident,context.SceneOwner,context.Revision))return Unknown;
            var result=SceneAuthoredPathProjection.Project(group,child.Guid,root,evidence);
            if(result.Receipt is not {} receipt||receipt.TerminalExtents.Any(e=>!resident.SourceExtents.Contains(e)))return Unknown;
            var expectedKey=string.Join(">",receipt.InstancePath.Select(i=>i.Key).Append(receipt.Node.Key));
            var matches=resident.Hierarchy.Where(n=>n.Key==expectedKey&&n.Node==receipt.Node&&n.World==receipt.StoredWorld).Take(2).ToArray();
            var treeKey=matches.Length==1?expectedKey:null;
            var p=receipt.StoredWorld.Translation;
            var position=FormattableString.Invariant($"({p.X:0.###}, {p.Y:0.###}, {p.Z:0.###})");
            return new($"Stored script target found in this loaded view. Stored transform: {position}."+
                (treeKey is null?" No matching rendered tree item.":" Matching scene tree item available.")+
                " Runtime activation and actor placement unverified.",treeKey);
        }
        catch(InvalidDataException){return Unknown;}
        catch(ArgumentException){return Unknown;}
    }
}
