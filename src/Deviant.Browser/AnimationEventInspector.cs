using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Animation;

namespace Deviant.Browser;

public enum AnimationEventInspectionStatus { Available, NoReference, Missing, Ambiguous, Unsupported, Malformed }
public sealed record AnimationEventInspection(AnimationEventInspectionStatus Status,
    ResourceIdentity Source, SourceRevision Revision, ResourceIdentity? Target,
    AnimationEventDocument? Document, string Message);

/// <summary>Read-only typed archive link and qualified event frame lookup.</summary>
public sealed class AnimationEventInspector
{
    public static (AnimationEventInspectionStatus Status, ResourceIdentity? Target) SelectTarget(
        LocalizationReferenceReadResult references)
    {
        ArgumentNullException.ThrowIfNull(references);
        if (references.Status != LocalizationReferenceReadStatus.Verified)
            return (AnimationEventInspectionStatus.Unsupported,null);
        var events = references.Relationships.Where(r => r.Reference.ResourceType == AnimationEventsReader.NativeType).ToArray();
        if (events.Length == 0) return (AnimationEventInspectionStatus.NoReference,null);
        if (events.Length != 1 || events[0].Resolution.Status == ReferenceStatus.Ambiguous)
            return (AnimationEventInspectionStatus.Ambiguous,null);
        if(events[0].Resolution.Status == ReferenceStatus.Missing)
            return (AnimationEventInspectionStatus.Missing,null);
        var row=events[0];
        if(row.Source != references.Source || row.Reference.Owner != references.Source ||
           row.Reference.Namespace != IdentifierNamespace.Archive || row.NavigationTarget is not { } target ||
           target.IndexContentId != references.Revision.IndexContentId || target.MemberPath is not null)
            return (AnimationEventInspectionStatus.Unsupported,null);
        return (AnimationEventInspectionStatus.Available,target);
    }

    public async Task<AnimationEventInspection> ReadAsync(ArchiveSnapshot snapshot, ResourceIdentity identity,
        CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(snapshot); ArgumentNullException.ThrowIfNull(identity);
        token.ThrowIfCancellationRequested();
        var revision = new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
        if(identity.IndexContentId != revision.IndexContentId || identity.MemberPath is not null ||
           snapshot.Records.SingleOrDefault(r=>r.Ordinal==identity.Ordinal) is not { Type: 2033, Validity: ResourceValidity.Valid })
            return Result(AnimationEventInspectionStatus.Unsupported,null,null,"Source is not an available archive animation.");
        using var reader=new LocalizationReferenceReader();
        LocalizationReferenceReadResult references;
        try { references=await reader.ReadAsync(snapshot,identity,token).ConfigureAwait(false); }
        catch (ArchiveException e) when(e.Code=="UnsupportedReferenceContainerVersion")
        { return Result(AnimationEventInspectionStatus.Unsupported,null,null,e.Message); }
        if(references.Source != identity || references.Revision != revision)
            throw new InvalidDataException("Reference source revision changed.");
        var (status,target)=SelectTarget(references);
        if(status != AnimationEventInspectionStatus.Available || target is null)
            return Result(status,target,null,status switch {
                AnimationEventInspectionStatus.NoReference => "No explicit type 2212 reference.",
                AnimationEventInspectionStatus.Missing => "Referenced event resource is missing.",
                AnimationEventInspectionStatus.Ambiguous => "Event reference is ambiguous; no target selected.",
                _ => "No qualified event reference table."
            });
        var row=snapshot.Records.SingleOrDefault(r=>r.Ordinal==target.Ordinal);
        if(row is null || row.Type!=AnimationEventsReader.NativeType || row.Validity!=ResourceValidity.Valid ||
           row.StoredSize<0 || row.StoredSize>AnimationEventsReader.MaximumFrameBytes)
            return Result(AnimationEventInspectionStatus.Unsupported,target,null,"Target has no qualified event source extent.");
        var bytes=await new ArchiveResourceResolver(snapshot).ReadAsync(target,0,checked((int)row.StoredSize),token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        AnimationEventDocument document;
        try { document=new AnimationEventsReader().Decode(row.Type,bytes,token); }
        catch (InvalidDataException error) { return Result(AnimationEventInspectionStatus.Malformed,target,null,error.Message); }
        return Result(AnimationEventInspectionStatus.Available,target,document,"Native ordering key only; event meanings and time units are unknown.");

        AnimationEventInspection Result(AnimationEventInspectionStatus s,ResourceIdentity? t,AnimationEventDocument? doc,string message)
            => new(s,identity,revision,t,doc,message);
    }
}
