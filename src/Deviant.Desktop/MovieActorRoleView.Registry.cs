using System.Globalization;
using System.Windows;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;
public partial class MovieActorRoleView
{
    private CinematicRegistryRoleIndex? registryRoleIndex;
    public CinematicRegistryRoleIndex? CurrentRegistryRoleIndex=>registryRoleIndex;
    private async void IndexRegistryRoles_Click(object sender,RoutedEventArgs e)=>await LoadRegistryRolesAsync();
    public async Task LoadRegistryRolesAsync(CancellationToken token=default)
    {
        if(!bulkMode||bulkIndex is not {} cinematic||snapshot is not {} source||budget is not {} memory||cancellation is not null||token.IsCancellationRequested)return;
        if(registryRoleIndex is {} existing){try{existing.EnsureCurrent(source);RefreshBulk();return;}catch(ArchiveException){ReleaseRegistryRoles();}}
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);var current=generation;UpdateButtons();RoleStatus.Text="Resolving stored role ObjectId/Context and authored character catalog metadata; no geometry.";
        var progress=new Progress<SceneGameObjectRegistryProgress>(p=>{if(current==generation&&!own.IsCancellationRequested)RoleStatus.Text=$"{p.Stage} {p.Completed:N0}/{p.Total:N0}";});
        var work=Task.Run(()=>CinematicRegistryRoleIndex.ReadAsync(source,cinematic,memory,own.Token,progress),own.Token);active.Add(work);
        CinematicRegistryRoleIndex? candidate=null;
        try
        {
            candidate=await work;own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(source,snapshot)||!ReferenceEquals(cinematic,bulkIndex))return;
            registryRoleIndex=candidate;candidate=null;RefreshBulk();
        }
        catch(OperationCanceledException){if(current==generation)RoleStatus.Text="Stored character catalog resolution cancelled; no partial result retained.";}
        catch(Exception error){if(current==generation)RoleStatus.Text=$"Stored character catalog resolution unavailable: {error.Message}";}
        finally{candidate?.Dispose();active.Remove(work);if(current==generation){cancellation=null;UpdateButtons();}own.Dispose();}
    }
    private void ReleaseRegistryRoles(){ReleaseRigCompatibility();registryRoleIndex?.Dispose();registryRoleIndex=null;}
    private void UpdateRegistryRoleButton(){if(IndexRegistryRoles is not null)IndexRegistryRoles.IsEnabled=bulkMode&&bulkIndex is not null&&snapshot is not null&&cancellation is null&&registryRoleIndex is null;UpdateRigCompatibilityButton();}
    private static bool RegistryMatches(CinematicRegistryRoleEvidence? r,string term)
    {
        if(r is null||term.Length==0)return false;
        return (r.DeclarationLabel?.Contains(term,StringComparison.OrdinalIgnoreCase)??false)||(r.ChildPath?.Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
            (r.ObjectGuid?.ToString("X16").Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
            (r.StoredCharacterCatalog?.CatalogId.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
            (r.Model?.Container?.Ordinal.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)??false)||
            (r.AuthoredPath.Evidence?.Root?.Scene.Scene.Ordinal.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)??false);
    }
    private static string RegistryProvenance(CinematicRegistryRoleEvidence? r)
    {
        if(r is null)return "Stored registry resolution not indexed or unavailable.";
        var text=new System.Text.StringBuilder();
        text.AppendLine($"Stored registry resolution: {r.Status}; {r.DeclarationLabel??"(unqualified)"}; {r.Actions} actions share this exact script-role key.");
        if(r.Status==GameObjectRegistryStatus.Unique)
        {
            text.AppendLine($"Registry GUID 0x{r.ObjectGuid:X16}; group archive {r.Group?.Ordinal}; collection archive {r.Collection?.Ordinal}; stored Guid extent {r.GuidExtent?.Offset}+{r.GuidExtent?.Length}.");
            if(r.UsedNegativeMarkerCoverage)text.AppendLine("Unique within qualified full-width Guid profile and negative marker scope.");
            if(r.ChildPath is {} path)text.AppendLine($"Stored dynamic child path {path}; native NODE binding unresolved.");
            if(r.AuthoredPath.Evidence is {} authored)
                text.AppendLine($"Stored typed authored path: {authored.Path.Entries.Count} entries. "+
                    (authored.Root is {} root?$"Exact stored scene section {root.Scene.Scene.Ordinal}; ":"Scene root unverified; ")+
                    "runtime actor placement unverified.");
            else if(r.AuthoredPath.Status is not CinematicAuthoredPathStatus.Absent&&r.ChildPath is not null)
                text.AppendLine($"Typed authored path: {r.AuthoredPath.Status}; no placement inferred.");
            if(r.StoredCharacterCatalog is {} c)
            {
                text.AppendLine($"Authored GC_CHARACTER Catalog 3:{c.CatalogId}; type/id bytes {c.TypeExtent.Offset}/{c.IdExtent.Offset}. Not runtime performer selection.");
                if(r.Model is {} m)
                {
                    text.AppendLine($"Exact catalog archive {m.Catalog?.Ordinal}; container archive {m.Container?.Ordinal}; stored catalog pair extent {m.CatalogPairExtent?.Offset}+{m.CatalogPairExtent?.Length}.");
                    if(m.DirectoryQualified)text.AppendLine($"Exact DC_INFO directory {m.DirectoryExtent!.Offset}+{m.DirectoryExtent.Length}; SKELETON IDs [{string.Join(", ",m.SkeletonIds)}], NODEAR IDs [{string.Join(", ",m.NodeArrayIds)}]; nodes {m.NodeCount}, meshes {m.MeshCount}. Native directory context only, no verified clip-to-rig match.");
                    text.AppendLine(m.Diagnostic);
                }
            }
            else text.AppendLine("No qualified authored character catalog; model mapping unresolved.");
        }
        return text.ToString();
    }
}
