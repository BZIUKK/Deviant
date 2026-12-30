using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public sealed partial class CinematicSequenceSession
{
    private sealed record ExperimentalCandidate(double Start,double End,int FirstIndex,int SecondIndex,AuthoredCinematicClipRequest First,AuthoredCinematicClipRequest Second);
    public sealed record ExperimentalOverlapInterval(int ActorIndex,int FirstAction,int SecondAction,double Start,double End);
    private sealed record ScheduledExperimental(ExperimentalOverlapInterval Interval,ExperimentalCandidate Candidate);
    private sealed record ExperimentalAdmission(ScheduledExperimental Scheduled,NativeInlineAnimationClipSession First,NativeInlineAnimationClipSession Second,MovieTimelineAction FirstAction,MovieTimelineAction SecondAction,NativeInlineAnimationClipSession OwnedAlternate,IDisposable Retention):IDisposable
    {public void Dispose(){try{OwnedAlternate.Dispose();}finally{Retention.Dispose();}}}
    private IReadOnlyList<ScheduledExperimental> experimentalCandidates=[];
    private readonly Dictionary<ExperimentalOverlapInterval,string> experimentalRefusals=[];
    private readonly Dictionary<int,ExperimentalAdmission> experimentalAdmissions=[];
    private IDisposable? experimentalRetention;
    public bool HasExperimentalOverlapCandidate=>experimentalCandidates.Count!=0;
    public IReadOnlyList<ExperimentalOverlapInterval> ExperimentalOverlapCandidates=>experimentalCandidates.Select(c=>c.Interval).ToArray();
    public const int MaximumExperimentalActors=2;
    // Metadata-only selection; independent actor pairs in stable order, capped globally. Never infer a
    // pose from duplicate/overlapping declarations for a single actor.
    public static ExperimentalOverlapInterval? ChooseExperimentalOverlap(IReadOnlyList<ExperimentalOverlapInterval> candidates,double time,IReadOnlyList<bool> blankActors,CancellationToken token=default)=>
        ChooseExperimentalOverlaps(candidates,time,blankActors,token).FirstOrDefault();
    public static IReadOnlyList<ExperimentalOverlapInterval> ChooseExperimentalOverlaps(IReadOnlyList<ExperimentalOverlapInterval> candidates,double time,IReadOnlyList<bool> blankActors,CancellationToken token=default,
        IReadOnlyCollection<ExperimentalOverlapInterval>? rememberedContentRefusals=null)=>
        SelectUnrefused(UniqueActiveExperimentalOverlaps(candidates,time,blankActors,token),rememberedContentRefusals);
    private static IReadOnlyList<ExperimentalOverlapInterval> SelectUnrefused(IReadOnlyList<ExperimentalOverlapInterval> unique,IReadOnlyCollection<ExperimentalOverlapInterval>? refused)=>
        unique.Where(c=>refused?.Contains(c)!=true).Take(MaximumExperimentalActors).ToArray();
    private static IReadOnlyList<ExperimentalOverlapInterval> UniqueActiveExperimentalOverlaps(IReadOnlyList<ExperimentalOverlapInterval> candidates,double time,IReadOnlyList<bool> blankActors,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(candidates.Count>32||blankActors.Count is <1 or >3||!double.IsFinite(time))return [];
        var active=new List<ExperimentalOverlapInterval>();
        foreach(var candidate in candidates){token.ThrowIfCancellationRequested();if(candidate is null||candidate.ActorIndex<0||candidate.ActorIndex>=blankActors.Count||candidate.FirstAction<0||candidate.SecondAction<=candidate.FirstAction||!double.IsFinite(candidate.Start)||!double.IsFinite(candidate.End)||candidate.Start<0||candidate.End<=candidate.Start)return [];
            if(blankActors[candidate.ActorIndex]&&candidate.Start<=time&&time<candidate.End)active.Add(candidate);}
        return active.GroupBy(c=>c.ActorIndex).Where(g=>g.Count()==1).Select(g=>g.Single()).OrderBy(c=>c.ActorIndex).ThenBy(c=>c.FirstAction).ToArray();
    }
    public int RetainedExperimentalAlternateCount=>experimentalAdmissions.Count;
    public int ExperimentalAlternateOpenCount {get;private set;}
    internal static bool CertainPair(MovieTimelineAction a,MovieTimelineAction b,double start,double end)=>
        a.Index!=b.Index&&a.AnimationReference is {Type:2033} one&&b.AnimationReference is {Type:2033} two&&one!=two&&
        a.StoredAliasKeys?.Primary is ulong key&&key!=0&&b.StoredAliasKeys?.Primary==key&&
        a.PhysicalTiming.StartSeconds is double sa&&a.PhysicalTiming.EndSeconds is double ea&&sa<=start&&ea>=end&&
        b.PhysicalTiming.StartSeconds is double sb&&b.PhysicalTiming.EndSeconds is double eb&&sb<=start&&eb>=end&&
        AuthoredCinematicSegmentSpec.FromAction(a) is not null&&AuthoredCinematicSegmentSpec.FromAction(b) is not null;
    private static ExperimentalCandidate[] FindExperimentalCandidates(CinematicSequenceRequest request,MovieTimelineDocument doc,IReadOnlyList<CinematicIntervalSweep.Interval> plan,CancellationToken token)
    {
        var map=new Dictionary<int,AuthoredCinematicClipRequest>();
        foreach(var row in request.ExperimentalCandidates){token.ThrowIfCancellationRequested();var action=doc.Actions.SingleOrDefault(a=>a.StartOffset==row.Action.ActionStart&&a.EndOffset==row.Action.ActionEnd&&a.AnimationReference==row.Action.RawClip&&a.StoredAliasKeys==row.Action.Keys&&Hash(a.EncodedAction.Span)==row.Action.ActionSha256);if(action is not null)map.TryAdd(action.Index,row);}
        var result=new List<ExperimentalCandidate>();
        foreach(var interval in plan){token.ThrowIfCancellationRequested();if(interval.UnknownRoleActive)continue;
            foreach(var role in interval.AmbiguousRoles){if(interval.OverlapReasons.GetValueOrDefault(role)==CinematicIntervalSweep.OverlapKind.UncertainInterval)continue;var members=doc.Actions.Where(a=>a.AnimationReference is not null&&a.StoredAliasKeys?.Primary==role&&
                (a.PhysicalTiming.StartSeconds is not double sa||sa<interval.End)&&(a.PhysicalTiming.EndSeconds is not double ea||ea>interval.Start)).Take(3).ToArray();
                if(members.Length!=2||!CertainPair(members[0],members[1],interval.Start,interval.End)||!map.TryGetValue(members[0].Index,out var a)||!map.TryGetValue(members[1].Index,out var b)||!SameActor(a,b))continue;
                // Require supported profile metadata and one current strict source as an anchor. Actual masks and target selectors are validated on opt-in.
                if(members.Any(m=>m.AnimationPlaybackProfile is not {MetadataQualified:true,AnimMask:0 or 2 or 8,Mirror:0,Absolute:0} p||p.HasGraphReference||p.HasAdditiveReference||p.HasStoredTransition||p.EnableBlendMask!=0))continue;
                if(!AuthoredCinematicClipRequest.CanAttempt(a.Role,a.Evidence)&&!AuthoredCinematicClipRequest.CanAttempt(b.Role,b.Evidence))continue;
                if(result.Count>=32)return result.ToArray();result.Add(new(interval.Start,interval.End,members[0].Index,members[1].Index,a,b));
            }
        }
        return result.ToArray();
    }
    private void PrepareExperimental(ExperimentalCandidate[] candidates)
    {
        var planned=new List<ScheduledExperimental>();
        foreach(var c in candidates.OrderBy(c=>c.Start).ThenBy(c=>c.FirstIndex))
        {
            for(int i=0;i<Actors.Count;i++)
            {
                var current=Actors[i].Request;if(!SameActor(current,c.First)||!SameActor(current,c.Second)||(current.Clip!=c.First.Clip&&current.Clip!=c.Second.Clip))continue;
                var prior=planned.FindIndex(p=>p.Interval.ActorIndex==i&&p.Interval.FirstAction==c.FirstIndex&&p.Interval.SecondAction==c.SecondIndex&&p.Interval.End==c.Start);
                if(prior>=0){var existing=planned[prior];planned[prior]=existing with{Interval=existing.Interval with{End=c.End}};continue;}
                if(planned.Count>=32)break;
                planned.Add(new(new(i,c.FirstIndex,c.SecondIndex,c.Start,c.End),c));
            }
        }
        if(planned.Count==0)return;
        try{experimentalRetention=sessionBudget.Reserve(checked(65536+planned.Count*8192L),"experimental overlap exact candidates");}
        catch(ArchiveException e)when(e.Code=="AssetMemoryLimit"){return;}
        experimentalCandidates=planned.AsReadOnly();
    }
    private void ReleaseExperimentalAdmission(int actor){if(experimentalAdmissions.Remove(actor,out var admission))admission.Dispose();}
    private void ReleaseExperimentalAdmission(){foreach(int actor in experimentalAdmissions.Keys.ToArray())ReleaseExperimentalAdmission(actor);}
    private void DisposeExperimental(){ReleaseExperimentalAdmission();experimentalRetention?.Dispose();experimentalRetention=null;experimentalCandidates=[];experimentalRefusals.Clear();}
    /// <summary>Opt-in isolated joint-only prepared frame. Optional witness is valid only for the synchronous callback; not a renderer, world-placement or scalar receipt.</summary>
    public async Task<Frame> SampleExperimentalStoredClockAsync(double elapsed,CancellationToken token=default,
        Action<NativeAnimationRigBinding.ExperimentalReferenceOverlay>? qualifiedReferenceWitness=null,bool inPlace=true)
    {
        token.ThrowIfCancellationRequested();ObjectDisposedException.ThrowIf(retention is null,this);
        if(Interlocked.CompareExchange(ref sampling,1,0)!=0)throw new InvalidOperationException("Stored cutscene sampling must be serialized.");
        Frame? baseline=null;SlotFrame?[]? ownedSlots=null;
        try{
            // A single-actor preview can alternate between one experimental source and one strict lazy source.
            // Release the other kind before any admission, rather than holding two alternates for one rig.
            if(Actors.Count==1)
            {
                double time=elapsed==KnownDuration?KnownEnd:Math.Clamp(KnownStart+elapsed,KnownStart,KnownEnd);
                if(UniqueActiveExperimentalOverlaps(ExperimentalOverlapCandidates,time,[true],token).Count!=0)Actors[0].ReleaseAlternate();else ReleaseExperimentalAdmission();
            }
            baseline=await SampleStoredClockCoreAsync(elapsed,token,true,inPlace).ConfigureAwait(false);
            // Ambiguity is resolved before consulting refusals. A remembered refusal does not occupy an admission slot.
            var unique=UniqueActiveExperimentalOverlaps(ExperimentalOverlapCandidates,baseline.TimelineSeconds,baseline.Slots.Select(slot=>slot is null).ToArray(),token);
            var selected=SelectUnrefused(unique,experimentalRefusals.Keys);
            // Evict inactive sources before admitting a new actor. One alternate per actor, at most two total.
            foreach(int actor in experimentalAdmissions.Keys.Where(i=>!selected.Any(c=>c.ActorIndex==i)).ToArray())ReleaseExperimentalAdmission(actor);
            if(unique.Count==0){var unchanged=baseline;baseline=null;return unchanged;}
            var reasons=baseline.UnavailableReasons.ToArray();ownedSlots=baseline.DetachSlots();
            foreach(var candidate in unique)
            {
                if(experimentalRefusals.TryGetValue(candidate,out var remembered))reasons[candidate.ActorIndex]=remembered;
                else if(!selected.Contains(candidate))reasons[candidate.ActorIndex]="Other overlap candidate not evaluated (two experimental actors maximum).";
            }
            foreach(var chosen in selected)
            {
                token.ThrowIfCancellationRequested();int actorIndex=chosen.ActorIndex;
                var scheduled=experimentalCandidates.Single(c=>c.Interval==chosen);var c=scheduled.Candidate;
                if(experimentalRefusals.TryGetValue(chosen,out var refused)){ReleaseExperimentalAdmission(actorIndex);reasons[actorIndex]=refused;continue;}
                try{
                    var actor=Actors[actorIndex];actor.Request.EnsureCurrent(sessionSource);
                    var prior=experimentalAdmissions.GetValueOrDefault(actorIndex);
                    if(prior?.Scheduled!=scheduled)
                    {
                        var anchor=actor.Clip.ExactInlineSource??throw new InvalidDataException("Experimental strict anchor unavailable.");
                        bool anchorFirst=anchor.Identity==c.First.Clip;if(!anchorFirst&&anchor.Identity!=c.Second.Clip)throw new InvalidDataException("Experimental strict anchor mismatch.");
                        var other=anchorFirst?c.Second:c.First;
                        bool reuse=prior is not null&&prior.Scheduled.Interval.ActorIndex==actorIndex&&prior.OwnedAlternate.Identity==other.Clip&&prior.OwnedAlternate.NativeId==other.Action.RawClip.Id;
                        if(!reuse)ReleaseExperimentalAdmission(actorIndex);
                        NativeInlineAnimationClipSession? alternate=null;IDisposable? lease=null;
                        try{
                            if(!reuse){if(experimentalAdmissions.Count>=MaximumExperimentalActors)throw new InvalidDataException("Experimental actor admission limit.");lease=sessionBudget.Reserve(256*1024,"experimental admitted action metadata");}
                            var a=await c.First.RevalidateExperimentalAsync(sessionSource,sessionBudget,token).ConfigureAwait(false);var b=await c.Second.RevalidateExperimentalAsync(sessionSource,sessionBudget,token).ConfigureAwait(false);
                            if(a.Segment is null||b.Segment is null||a.Decoded is null||b.Decoded is null)throw new InvalidDataException("Experimental action proof unavailable.");
                            if(!reuse){alternate=await NativeInlineAnimationClipSession.OpenAsync(sessionSource,other.Clip,other.Action.RawClip.Id,sessionBudget,token:token).ConfigureAwait(false);ExperimentalAlternateOpenCount++;}
                            var nextAlternate=reuse?prior!.OwnedAlternate:alternate!;
                            anchor.EnsureUnchanged();nextAlternate.EnsureUnchanged();
                            var first=anchorFirst?anchor:nextAlternate;var second=anchorFirst?nextAlternate:anchor;
                            if(actor.Clip.Selector.ContainerOrdinal==first.Identity.Ordinal&&actor.Clip.Selector.InlineSha256!=first.Extent.PayloadSha256||actor.Clip.Selector.ContainerOrdinal==second.Identity.Ordinal&&actor.Clip.Selector.InlineSha256!=second.Extent.PayloadSha256)throw new ArchiveException("SourceChanged","Experimental anchor clip changed.");
                            token.ThrowIfCancellationRequested();
                            experimentalAdmissions[actorIndex]=new(scheduled,first,second,a.Decoded with{Index=c.FirstIndex},b.Decoded with{Index=c.SecondIndex},nextAlternate,reuse?prior!.Retention:lease!);alternate=null;lease=null;
                        }finally{alternate?.Dispose();lease?.Dispose();}
                    }
                    var admitted=experimentalAdmissions[actorIndex];using var frameScratch=sessionBudget.Reserve(checked(65536L+actor.Clip.Binding.Joints.Count*512L),"experimental overlay frame state");
                    var overlay=actor.Clip.ReconstructExperimental([(admitted.First,admitted.FirstAction),(admitted.Second,admitted.SecondAction)],baseline.TimelineSeconds,token);
                    if(overlay is null)throw new InvalidDataException("Experimental disjoint reference-local overlay unavailable.");
                    var pose=actor.Clip.CreateExperimentalFrame(overlay,token,inPlace);
                    try{admitted.First.EnsureUnchanged();admitted.Second.EnsureUnchanged();actor.Request.EnsureCurrent(sessionSource);token.ThrowIfCancellationRequested();qualifiedReferenceWitness?.Invoke(overlay);token.ThrowIfCancellationRequested();
                        var primary=overlay.Sources[0];ownedSlots[actorIndex]=new(primary.ActionIndex,primary.SourceSeconds,pose,primary.ClipIdentity){ExperimentalSources=overlay.Sources};reasons[actorIndex]=null;
                    }catch{pose.Dispose();throw;}
                }catch(Exception e)when(e is not ArchiveException {Code:"SourceChanged"}&&(e is InvalidDataException or IOException||e is ArchiveException {Code:"AssetMemoryLimit"}))
                {
                    ReleaseExperimentalAdmission(actorIndex);
                    string reason=e is ArchiveException {Code:"AssetMemoryLimit"}?"Experimental joint-only pose exceeds spare memory.":"Experimental joint-only pose could not be qualified.";
                    if(e is InvalidDataException)experimentalRefusals[chosen]=reason;
                    reasons[actorIndex]=reason;
                }
            }
            // Publish only after every included exact role has a current receipt. Independent refusals stay blank.
            token.ThrowIfCancellationRequested();foreach(var actor in Actors){actor.Request.EnsureCurrent(sessionSource);actor.Clip.EnsureUnchanged();}
            foreach(var admitted in experimentalAdmissions.Values){admitted.First.EnsureUnchanged();admitted.Second.EnsureUnchanged();}
            token.ThrowIfCancellationRequested();var result=new Frame(baseline.TimelineSeconds,ownedSlots,reasons,baseline.Timeline,baseline.Stored);ownedSlots=null;return result;
        }
        catch{ReleaseExperimentalAdmission();throw;}
        finally{if(ownedSlots is not null)foreach(var slot in ownedSlots)slot?.Pose.Dispose();baseline?.Dispose();Volatile.Write(ref sampling,0);}
    }
}
