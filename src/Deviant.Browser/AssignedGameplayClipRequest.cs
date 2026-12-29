using Deviant.Assets;
using Deviant.Core;

namespace Deviant.Browser;

/// <summary>One selected graph row and its explicitly chosen, verified catalog-source model.
/// Graph assignment is not proof of individual in-game clip playback.</summary>
public sealed record AssignedGameplayClipRequest(SourceRevision Revision, GameplayAssignedModel Model,
    uint RowIndex, string StoredGraphLabel, ResourceIdentity Clip, CompatibleArchiveClipSelector Selector)
{
    public string DisplayName => $"{StoredGraphLabel} - {Model.ModelLabel} (assigned graph; offline preview)";
    public string ExportClipName => !string.IsNullOrWhiteSpace(StoredGraphLabel) &&
        !StoredGraphLabel.Any(char.IsControl) && System.Text.Encoding.UTF8.GetByteCount(StoredGraphLabel)<=1024
        ? StoredGraphLabel : $"Archive clip {Selector.ContainerOrdinal}:{Selector.NativeId}";

    public string ExportFileLabel=>$"{Model.StoredHeadContext?.DisplayName??($"Character {Model.SkeletonId}")} - {ExportClipName}";

    public async Task<AssignedGameplayClipRequest> RevalidateAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,
        CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(budget);token.ThrowIfCancellationRequested();
        if(Revision!=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp)||
            Model.Catalog.IndexContentId!=Revision.IndexContentId||Model.SourceRig.IndexContentId!=Revision.IndexContentId||
            Model.Graph.IndexContentId!=Revision.IndexContentId||Clip.IndexContentId!=Revision.IndexContentId||
            Clip.Ordinal!=Selector.ContainerOrdinal||Clip.MemberPath!=Selector.ExactMemberPath)
            throw new InvalidDataException("The selected named clip or model belongs to another archive revision.");
        var assignments=await GameplayAssignmentEvidence.ReadAsync(snapshot,budget,token,(Model.CatalogId,Model.DatabaseId)).ConfigureAwait(false);
        var model=assignments.Assignments.Where(a=>a.Catalog==Model.Catalog&&a.SourceRig==Model.SourceRig&&
            a.Graph==Model.Graph&&a.Database==Model.Database&&string.Equals(a.GraphSha256,Model.GraphSha256,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if(model.Length!=1)throw new InvalidDataException("The selected source model's graph assignment is missing or ambiguous.");
        var graph=await new GameplayAnimationGraphInspector().ReadAsync(snapshot,model[0].Graph.Ordinal,budget,token).ConfigureAwait(false);
        if(graph.Revision!=Revision||graph.Source!=Model.Graph||
            !string.Equals(graph.GraphSha256,Model.GraphSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected gameplay graph changed.");
        var rows=graph.Rows.Where(r=>r.Label.GraphRowIndex==RowIndex&&r.Label.StoredName==StoredGraphLabel&&
            r.ClipIdentity==Clip&&r.Selector==Selector).Take(2).ToArray();
        if(rows.Length!=1)throw new InvalidDataException("The selected named clip row is missing or ambiguous.");
        if(!CanAttemptPlayback(rows[0]))
            throw new InvalidDataException("This exact clip has no supported timing and primary-track summary.");
        token.ThrowIfCancellationRequested();
        // Name is optional; use only the freshly qualified model name.
        return this with {Model=model[0]};
    }

    public static bool CanAttemptPlayback(GameplayAnimationGraphRow row)=>
        row.Selector is {ExactMemberPath:not null}&&row.DurationSeconds is {} duration&&float.IsFinite(duration)&&duration>0&&
        row.FrameCount is >=2&&row.PrimaryTrackRows is >0;
}
