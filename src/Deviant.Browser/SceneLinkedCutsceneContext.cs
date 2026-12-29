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
        if(new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)!=Revision||resident?.CatalogOccurrenceEvidence is not {} evidence||resident.Revision!=Revision||
            evidence.Revision!=Revision||evidence.SceneOwner!=SceneOwner||resident.IncompletePreviewReason is not null||
            evidence.Candidates.Count==0||evidence.Candidates.Count>128||
            evidence.Candidates.Any(c=>c.SceneOwner!=SceneOwner||c.Revision!=Revision||!resident.SourceExtents.Contains(c.CatalogTableExtent)))return context;
        // Only reliable current metadata stamps; no resource reads, reload, or archive traversal.
        // If a stamp cannot qualify, omit the optional count; scene-link identity still stands.
        try
        {
            var provider=new FileRevisionProvider();
            if(!snapshot.IndexStamp.Reliable||provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp)return context;
            foreach(var relative in resident.SourceExtents.Select(e=>e.RelativeSource).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var volumes=snapshot.Volumes.Where(v=>StringComparer.OrdinalIgnoreCase.Equals(v.RelativeName,relative)).Take(2).ToArray();
                if(volumes.Length!=1||!volumes[0].Stamp.Reliable||provider.Capture(volumes[0].FilePath)!=volumes[0].Stamp)return context;
            }
            return context with{InspectedCatalogPlacements=evidence.Candidates.Count,FullCatalogScope=evidence.ScopeComplete};
        }
        catch(IOException){return context;}
        catch(UnauthorizedAccessException){return context;}
    }
    private static string FriendlyName(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl))return "Selected scene";
        string value=name.Trim();if(value.Length>128)value=value[..128];
        if(value.Any(char.IsLetter)&&!value.Any(char.IsLower))value=CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value.Replace('_',' ').ToLowerInvariant());
        return value;
    }
}
