using System.Windows;
using Deviant.Browser;

namespace Deviant.Desktop;
public partial class MovieActorRoleView
{
    private CinematicRigCompatibilityIndex? rigCompatibilityIndex;
    public CinematicRigCompatibilityIndex? CurrentRigCompatibilityIndex=>rigCompatibilityIndex;
    private async void IndexRigCompatibility_Click(object sender,RoutedEventArgs e)=>await LoadRigCompatibilityAsync();
    public async Task LoadRigCompatibilityAsync(CancellationToken token=default)
    {
        if(!bulkMode||bulkIndex is not {} cinematic||registryRoleIndex is not {} registry||snapshot is not {} source||budget is not {} memory||cancellation is not null||token.IsCancellationRequested)return;
        if(rigCompatibilityIndex is not null){RefreshBulk();return;}
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);var current=generation;UpdateButtons();
        RoleStatus.Text="Checking only exact authored clip/model pairs against native primary rig keys; no geometry or playback.";
        var progress=new Progress<SceneGameObjectRegistryProgress>(p=>{if(current==generation&&!own.IsCancellationRequested)RoleStatus.Text=$"{p.Stage} {p.Completed:N0}/{p.Total:N0}";});
        var work=Task.Run(()=>CinematicRigCompatibilityIndex.ReadAsync(source,cinematic,registry,memory,own.Token,progress),own.Token);active.Add(work);
        CinematicRigCompatibilityIndex? candidate=null;
        try
        {
            candidate=await work;own.Token.ThrowIfCancellationRequested();
            if(current!=generation||!ReferenceEquals(source,snapshot)||!ReferenceEquals(cinematic,bulkIndex)||!ReferenceEquals(registry,registryRoleIndex))return;
            rigCompatibilityIndex=candidate;candidate=null;RefreshBulk();
        }
        catch(OperationCanceledException){if(current==generation)RoleStatus.Text="Primary rig-key inspection cancelled; no partial result published.";}
        catch(Exception error){if(current==generation)RoleStatus.Text=$"Primary rig-key inspection unavailable: {error.Message}";}
        finally{candidate?.Dispose();active.Remove(work);if(current==generation){cancellation=null;UpdateButtons();}own.Dispose();}
    }
    private void UpdateRigCompatibilityButton()
    {if(IndexRigCompatibility is not null)IndexRigCompatibility.IsEnabled=bulkMode&&bulkIndex is not null&&registryRoleIndex is not null&&snapshot is not null&&cancellation is null&&rigCompatibilityIndex is null;}
    private void ReleaseRigCompatibility(){rigCompatibilityIndex?.Dispose();rigCompatibilityIndex=null;}
    private CinematicRigCompatibility? RigResult(CinematicActionReference action)=>registryRoleIndex is {} registry?rigCompatibilityIndex?.ForAction(action,registry):null;
    private string RigSummary()
    {
        if(rigCompatibilityIndex is not {} index)return " Primary rig-key correspondence is opt-in.";
        var matches=index.Results.Count(r=>r.Status==CinematicRigKeyStatus.PrimaryKeysMatch);
        return $" Primary-key metadata: {matches:N0} matches / {index.Visited:N0} visited of {index.Candidates:N0} authored variant pairs. Playback not verified."+(index.LimitDiagnostic is {} limit?$" Partial: {limit}":"");
    }
    private static string RigProvenance(CinematicRigCompatibility? r)
    {
        if(r is null)return "Primary key correspondence not checked or outside inspected pairs.";
        return $"Authored clip/model primary-key check: {r.Status}; exact catalog archive {r.Pair.Catalog.Ordinal}, model archive {r.Pair.Container.Ordinal}, rig native ID {r.Pair.RigId}; {r.Actions} action uses.\n"+
            $"Primary tracks {r.PrimaryTracks}; nonroot {r.NonRootKeys}; missing {r.MissingKeys}; ambiguous {r.AmbiguousKeys}. Track flag bytes {(r.TrackFlagsQualified?"qualified":"unknown")}; root-relative flag {r.RootRelativeFlag?.ToString()??"unknown"}.\n"+
            (r.ClipKeyExtent is {} key?$"Exact clip key table {key.Offset}+{key.Length}; skeleton {r.SkeletonIdentity?.MemberPath} at {r.SkeletonExtent?.Offset}+{r.SkeletonExtent?.Length}; node array {r.NodeArrayIdentity?.MemberPath} at {r.NodeArrayExtent?.Offset}+{r.NodeArrayExtent?.Length}.\n":"")+r.Diagnostic+" No verified playback, pose, or deformation.";
    }
}
