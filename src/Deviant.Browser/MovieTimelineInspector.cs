using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public sealed record MovieTimelineLinkedAction(MovieTimelineAction Action,
    ReferenceResolution? AnimationResolution)
{
    public ReferenceResolution? SoundResolution { get; init; }
    public ReferenceResolution? ParameterRtpcResolution { get; init; }
    public ReferenceResolution? ParameterEntityComponentResolution { get; init; }
    public MovieAliasResolution? PrimaryAlias { get; init; }
    public MovieAliasResolution? SecondaryAlias { get; init; }
}
public sealed record MovieTimelineInspection(ResourceIdentity Source, SourceRevision Revision,
    long RangeStart,long RangeEnd,MovieTimelineDocument Document,
    IReadOnlyList<MovieTimelineLinkedAction> Actions)
{
    public MovieAliasEvidence? AliasEvidence { get; init; }
}

/// <summary>Inspect an explicit bounded movie range only: no archive scans or guessed record search.</summary>
public sealed class MovieTimelineInspector
{
    public async Task<MovieTimelineInspection> ReadAsync(ArchiveSnapshot snapshot,ResourceIdentity identity,
        long rangeStart,long rangeEnd,CancellationToken token=default,bool allowPrefix=false)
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
        var reader=new MovieTimelineReader();
        var document=allowPrefix?reader.DecodePrefix(row.Type,data,0,token):reader.Decode(row.Type,data,0,token);
        if(!allowPrefix&&document.ListEnd!=data.Length)
            throw new InvalidDataException($"Movie list ended at byte {rangeStart+document.ListEnd}; explicit end was {rangeEnd}.");
        var revision=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
        MovieAliasEvidence? aliases=null;
        var verifiedEnd=rangeStart+document.ListEnd;
        var remaining=row.StoredSize-verifiedEnd;
        if(document.Complete&&remaining>0&&remaining<=MovieTimelineReader.MaximumInputBytes)
        {
            try
            {
                var trailer=await resolver.ReadAsync(identity,verifiedEnd,checked((int)remaining),token).ConfigureAwait(false);
                var volume=snapshot.Volumes.Single(v=>v.Package==row.Package);
                aliases=MovieAliasEvidenceReader.ReadTrailer(trailer,identity,revision,verifiedEnd,[new SourceExtent(volume.RelativeName,row.Offset,row.StoredSize)],token);
            }
            catch(Exception error) when(error is IOException or ArchiveException)
            {
                aliases=new(false,"Optional alias trailer unavailable: "+error.Message,[]);
            }
        }
        ReferenceResolution? Typed(MovieTypedReference value)=>value.Type!=0&&value.Id!=0?
            resolver.Resolve(new(IdentifierNamespace.Archive,value.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),identity,value.Type)):null;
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
            results.Add(new(action,resolution)
            {
                SoundResolution=action.SoundControl is {} sound?Typed(sound.SourceReference):null,
                ParameterRtpcResolution=action.ParameterControl is {} parameter?Typed(parameter.SoundRtpc):null,
                ParameterEntityComponentResolution=action.ParameterControl is {} parameter2?Typed(parameter2.EntityAsSoundComponent):null,
                PrimaryAlias=action.StoredAliasKeys is {} keys?aliases?.Resolve(keys.Primary):null,
                SecondaryAlias=action.StoredAliasKeys is {} keys2?aliases?.Resolve(keys2.Secondary):null
            });
        }
        return new(identity,new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp),rangeStart,rangeEnd,
            document,results.AsReadOnly()){AliasEvidence=aliases};
    }
}
