using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public sealed record MovieTimelineLinkedAction(MovieTimelineAction Action,
    ReferenceResolution? AnimationResolution);
public sealed record MovieTimelineInspection(ResourceIdentity Source, SourceRevision Revision,
    long RangeStart,long RangeEnd,MovieTimelineDocument Document,
    IReadOnlyList<MovieTimelineLinkedAction> Actions);

/// <summary>Inspect an explicit bounded movie range only: no archive scans or guessed record search.</summary>
public sealed class MovieTimelineInspector
{
    public async Task<MovieTimelineInspection> ReadAsync(ArchiveSnapshot snapshot,ResourceIdentity identity,
        long rangeStart,long rangeEnd,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(identity);
        token.ThrowIfCancellationRequested();
        if(identity.IndexContentId!=snapshot.IndexContentId||identity.MemberPath is not null||rangeStart<0||
           rangeEnd<=rangeStart||rangeEnd-rangeStart>MovieTimelineReader.MaximumInputBytes)
            throw new ArgumentException("Invalid explicit movie range or archive resource.");
        var row=snapshot.Records.SingleOrDefault(r=>r.Ordinal==identity.Ordinal);
        if(row is null||row.Type!=MovieTimelineReader.ScriptResourceType||row.Validity!=ResourceValidity.Valid||rangeEnd>row.StoredSize)
            throw new InvalidDataException("Movie range is not inside an available type 4288 script.");
        var resolver=new ArchiveResourceResolver(snapshot);
        var data=await resolver.ReadAsync(identity,rangeStart,checked((int)(rangeEnd-rangeStart)),token).ConfigureAwait(false);
        var document=new MovieTimelineReader().Decode(row.Type,data,0,token);
        if(document.ListEnd!=data.Length)
            throw new InvalidDataException($"Movie list ended at byte {rangeStart+document.ListEnd}; explicit end was {rangeEnd}.");
        var results=new List<MovieTimelineLinkedAction>(document.Actions.Count);
        foreach(var action in document.Actions)
        {
            token.ThrowIfCancellationRequested();
            ReferenceResolution? resolution=null;
            if(action.AnimationReference is { } reference)
            {
                resolution=reference.Type==2033 ?
                    resolver.Resolve(new(IdentifierNamespace.Archive,reference.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        identity,reference.Type)) :
                    new(ReferenceStatus.Unresolved,[],"Unexpected animation type; no target selected.");
            }
            results.Add(new(action,resolution));
        }
        return new(identity,new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp),rangeStart,rangeEnd,
            document,results.AsReadOnly());
    }
}
