using System.Globalization;
using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Animation;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public sealed record MovieActorRoleInspection(ResourceIdentity Source,SourceRevision Revision,
    DecodedExtent ActionExtent,DecodedExtent? TrailerExtent,SourceExtent SourceExtent,
    MovieTimelineAction Action,string ActionSha256,string? TrailerSha256,
    MovieAliasResolution PrimaryRole,MovieAliasResolution SecondaryRole,
    ReferenceResolution ClipResolution,ReferenceResolution MotionGraphResolution,
    bool ClipFrameQualified,bool MotionGraphQualified)
{
    /// <summary>Only the stored movie action's named script role and exact clip reference; not a character model binding.</summary>
    public bool RoleReferenceQualified=>PrimaryRole.Status==MovieAliasResolutionStatus.Unique&&ClipFrameQualified;
    public bool CharacterModelIdentityVerified=>false;
}

/// <summary>Read one explicit native play-animation action and optional script-local alias trailer.
/// Never widens an actor role's clip association to every clip in an auxiliary motion graph.</summary>
public sealed class MovieActorRoleInspector
{
    public static ReferenceResolution ResolveVerifiedReference(LocalizationReferenceReadResult table,
        ResourceIdentity source,SourceRevision revision,MovieTypedReference reference,uint expectedType)
    {
        if(table.Source!=source||table.Revision!=revision||table.Status!=LocalizationReferenceReadStatus.Verified||
            reference.Type!=expectedType)return new(ReferenceStatus.Unresolved,[],"No matching qualified source/type.");
        string id=reference.Id.ToString(CultureInfo.InvariantCulture);
        var matches=table.Relationships.Where(r=>r.Source==source&&r.Reference.Owner==source&&r.Reference.Namespace==IdentifierNamespace.Archive&&
            r.Reference.ResourceType==expectedType&&r.Reference.Id==id&&r.Evidence.Verified&&r.Evidence.Source=="COM_CONT v6").ToArray();
        if(matches.Length==0)return new(ReferenceStatus.Missing,[],"Reference absent from the script's exact outer COM_CONT table.");
        if(matches.Length!=1)return new(ReferenceStatus.Ambiguous,matches.SelectMany(r=>r.Resolution.Candidates).Distinct().ToArray(),"Duplicate outer source reference rows.");
        var result=matches[0].Resolution;
        if(result.Status!=ReferenceStatus.Unique)return result;
        if(matches[0].NavigationTarget is not {} target||target.IndexContentId!=revision.IndexContentId||target.MemberPath is not null)
            return new(ReferenceStatus.Unresolved,[],"Target identity does not belong to this archive.");
        return result;
    }

    public async Task<MovieActorRoleInspection> ReadAsync(ArchiveSnapshot snapshot,ResourceIdentity identity,
        int actionStart,int actionEnd,int? trailerStart,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(identity);token.ThrowIfCancellationRequested();
        if(identity.IndexContentId!=snapshot.IndexContentId||identity.MemberPath is not null||actionStart<0||actionEnd<=actionStart||
            trailerStart is int trailer&&trailer<actionEnd)throw new ArgumentException("Invalid explicit movie action/trailer extent.");
        var row=snapshot.Records.SingleOrDefault(r=>r.Ordinal==identity.Ordinal);
        if(row is null||row.Type!=MovieTimelineReader.ScriptResourceType||row.Validity!=ResourceValidity.Valid||row.StoredSize>MovieTimelineReader.MaximumInputBytes||
            actionEnd>row.StoredSize||trailerStart is int start&&start>=row.StoredSize)
            throw new InvalidDataException("Action is not inside a bounded available type4288 script.");
        var resolver=new ArchiveResourceResolver(snapshot);var revision=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);
        var bytes=await resolver.ReadAsync(identity,0,checked((int)row.StoredSize),token).ConfigureAwait(false);
        var action=new MovieTimelineReader().DecodeAction(row.Type,bytes,actionStart,token);
        if(action.EndOffset!=actionEnd||action.ClassId!=0xfba||action.AnimationReference is null||action.StoredAliasKeys is null)
            throw new InvalidDataException("Explicit range does not describe one complete play-animation action.");
        var sourceExtent=new SourceExtent(row.VolumeName,row.Offset,row.StoredSize,Hash(bytes));
        var actionHash=Hash(bytes.AsSpan(actionStart,actionEnd-actionStart));
        var aliases=trailerStart is int at?MovieAliasEvidenceReader.ReadTrailer(bytes.AsMemory(at),identity,revision,at,[sourceExtent],token):
            new MovieAliasEvidence(false,"No explicit script-local alias trailer.",[]);
        var keys=action.StoredAliasKeys.Value;
        using var references=new LocalizationReferenceReader();
        var table=await references.ReadAsync(snapshot,identity,token).ConfigureAwait(false);
        var clip=ResolveVerifiedReference(table,identity,revision,action.AnimationReference.Value,AnimationDataReader.ResourceType);
        var graph=action.MotionGraphSource is {} graphPair?ResolveVerifiedReference(table,identity,revision,graphPair,GameplayAnimationGraphReader.ResourceType):
            new ReferenceResolution(ReferenceStatus.Unresolved,[],"No stored MotionGraphSource.");
        bool clipQualified=false,graphQualified=false;var sourcePackages=new HashSet<uint>{row.Package};
        if(clip.Status==ReferenceStatus.Unique&&clip.Candidates.Count==1)
        {
            var target=clip.Candidates[0];var targetRow=snapshot.Records.SingleOrDefault(r=>r.Ordinal==target.Ordinal);
            if(targetRow is {Type:AnimationDataReader.ResourceType,Validity:ResourceValidity.Valid}&&targetRow.Id==action.AnimationReference.Value.Id&&
                targetRow.StoredSize>=0&&targetRow.StoredSize<=AnimationDataReader.MaximumResourceBytes)
            {
                sourcePackages.Add(targetRow.Package);var data=await resolver.ReadAsync(target,0,(int)targetRow.StoredSize,token).ConfigureAwait(false);
                clipQualified=new AnimationDataReader().Decode(data,target,revision,new(targetRow.VolumeName,targetRow.Offset,targetRow.StoredSize),
                    AnimationReadProfile.FramedRecords,token).Value is not null;
            }
        }
        if(graph.Status==ReferenceStatus.Unique&&graph.Candidates.Count==1&&action.MotionGraphSource is {} storedGraph)
        {
            var target=graph.Candidates[0];var targetRow=snapshot.Records.SingleOrDefault(r=>r.Ordinal==target.Ordinal);
            if(targetRow is {Type:GameplayAnimationGraphReader.ResourceType,Validity:ResourceValidity.Valid}&&targetRow.Id==storedGraph.Id&&
                targetRow.StoredSize>=0&&targetRow.StoredSize<=GameplayAnimationGraphReader.MaximumBytes)
            {
                sourcePackages.Add(targetRow.Package);var data=await resolver.ReadAsync(target,0,(int)targetRow.StoredSize,token).ConfigureAwait(false);
                try{_=GameplayAnimationGraphReader.Decode(data,token);graphQualified=true;}
                catch(InvalidDataException){/* Optional unsupported graph framing does not erase the exact raw reference or clip. */}
            }
        }
        token.ThrowIfCancellationRequested();var revisions=new FileRevisionProvider();
        if(revisions.Capture(snapshot.IndexPath)!=snapshot.IndexStamp||snapshot.Volumes.Where(v=>sourcePackages.Contains(v.Package)).Any(v=>revisions.Capture(v.FilePath)!=v.Stamp))
            throw new ArchiveException("SourceChanged","Movie source changed during role inspection.");
        return new(identity,revision,new(identity,actionStart,actionEnd-actionStart),
            trailerStart is int pos?new(identity,pos,bytes.Length-pos):null,sourceExtent,action,actionHash,
            trailerStart is int hashAt?Hash(bytes.AsSpan(hashAt)):null,aliases.Resolve(keys.Primary),aliases.Resolve(keys.Secondary),clip,graph,clipQualified,graphQualified);
        static string Hash(ReadOnlySpan<byte> data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }
}
