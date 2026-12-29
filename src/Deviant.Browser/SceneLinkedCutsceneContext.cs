using System.Globalization;
using Deviant.Assets;
using Deviant.Core;

namespace Deviant.Browser;

/// <summary>Compact navigation context, not an actor-to-node assignment. Optional counts describe
/// the settled scene snapshot inspected at navigation, never inferred runtime placement.</summary>
public sealed record SceneLinkedCutsceneContext(ResourceIdentity SceneOwner,SourceRevision Revision,string SceneName,
    int? InspectedCatalogPlacements=null,bool FullCatalogScope=false)
{
    public string DisplayText=>"Linked scene: "+FriendlyName(SceneName)+". Actor placement unverified."+
        (InspectedCatalogPlacements is int count?$" {count:N0} stored catalog {(count==1?"placement":"placements")} inspected in the {(FullCatalogScope?"scene":"loaded view")}.":"");
    public static SceneLinkedCutsceneContext Create(SceneScriptGameObjectLink link,SceneLoadedSection section,
        ArchiveSnapshot snapshot,RenderAssetSnapshot? resident=null)
    {
        if(section.Result.Value is not {} scene||link.Root is not {} root||root.Scene!=scene.SourceContainer||
            scene.Revision!=link.Revision||section.Result.Revision!=link.Revision||
            new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)!=link.Revision)
            throw new InvalidDataException("Selected linked scene does not match the exact script owner and archive revision.");
        return new SceneLinkedCutsceneContext(root.Scene,link.Revision,FriendlyName(section.Descriptor.Label)).WithResident(snapshot,resident);
    }
    public SceneLinkedCutsceneContext WithResident(ArchiveSnapshot snapshot,RenderAssetSnapshot? resident)
    {
        var context=this with{InspectedCatalogPlacements=null,FullCatalogScope=false};
        if(resident?.CatalogOccurrenceEvidence is not {} evidence||evidence.TargetedOnly||
            !HasCurrentEvidence(snapshot,resident,SceneOwner,Revision))return context;
        return context with{InspectedCatalogPlacements=evidence.Candidates.Count,FullCatalogScope=evidence.ScopeComplete};
    }

    /// <summary>Reliable current resident evidence required by both exact target inspection
    /// and the generic catalog summary. A targeted subset never becomes a generic scene count.</summary>
    internal static bool HasCurrentEvidence(ArchiveSnapshot snapshot,RenderAssetSnapshot? resident,ResourceIdentity sceneOwner,SourceRevision revision)
    {
        if(new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)!=revision||resident?.CatalogOccurrenceEvidence is not {} evidence||resident.Revision!=revision||
            evidence.Revision!=revision||evidence.SceneOwner!=sceneOwner||resident.IncompletePreviewReason is not null||
            evidence.Candidates.Count==0||evidence.Candidates.Count>128||
            evidence.Candidates.Any(c=>c.SceneOwner!=sceneOwner||c.Revision!=revision||!resident.SourceExtents.Contains(c.CatalogTableExtent)))return false;
        // Only reliable current metadata stamps; no resource reads, reload, or archive traversal.
        try
        {
            var provider=new FileRevisionProvider();
            if(!snapshot.IndexStamp.Reliable||provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp)return false;
            foreach(var relative in resident.SourceExtents.Select(e=>e.RelativeSource).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var volumes=snapshot.Volumes.Where(v=>StringComparer.OrdinalIgnoreCase.Equals(v.RelativeName,relative)).Take(2).ToArray();
                if(volumes.Length!=1||!volumes[0].Stamp.Reliable||provider.Capture(volumes[0].FilePath)!=volumes[0].Stamp)return false;
            }
            return true;
        }
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    private static string FriendlyName(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl))return "Selected scene";
        string value=name.Trim();if(value.Length>128)value=value[..128];
        if(value.Any(char.IsLetter)&&!value.Any(char.IsLower))value=CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Replace('_',' ').ToLowerInvariant());
        return value;
    }
}
