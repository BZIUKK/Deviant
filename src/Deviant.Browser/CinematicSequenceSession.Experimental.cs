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
    private ExperimentalAdmission? experimentalAdmission;
    private IDisposable? experimentalRetention;
    public bool HasExperimentalOverlapCandidate=>experimentalCandidates.Count!=0;
    public IReadOnlyList<ExperimentalOverlapInterval> ExperimentalOverlapCandidates=>experimentalCandidates.Select(c=>c.Interval).ToArray();
    // Metadata-only selection; one deterministic candidate per clock instant. Do not depend on seek history,
    // and refuse duplicate/overlapping pair declarations on one actor instead of choosing a guessed composition.
    public static ExperimentalOverlapInterval? ChooseExperimentalOverlap(IReadOnlyList<ExperimentalOverlapInterval> candidates,double time,IReadOnlyList<bool> blankActors,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(candidates.Count>32||blankActors.Count is <2 or >3||!double.IsFinite(time))return null;
        var active=new List<ExperimentalOverlapInterval>();
        foreach(var candidate in candidates){token.ThrowIfCancellationRequested();if(candidate is null||candidate.ActorIndex<0||candidate.ActorIndex>=blankActors.Count||candidate.FirstAction<0||candidate.SecondAction<=candidate.FirstAction||!double.IsFinite(candidate.Start)||!double.IsFinite(candidate.End)||candidate.Start<0||candidate.End<=candidate.Start)return null;
            if(blankActors[candidate.ActorIndex]&&candidate.Start<=time&&time<candidate.End)active.Add(candidate);}
        return active.GroupBy(c=>c.ActorIndex).Where(g=>g.Count()==1).Select(g=>g.Single()).OrderBy(c=>c.ActorIndex).ThenBy(c=>c.FirstAction).FirstOrDefault();
    }
    public int RetainedExperimentalAlternateCount=>experimentalAdmission is null?0:1;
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
    private void ReleaseExperimentalAdmission(){experimentalAdmission?.Dispose();experimentalAdmission=null;}
    private void DisposeExperimental(){ReleaseExperimentalAdmission();experimentalRetention?.Dispose();experimentalRetention=null;experimentalCandidates=[];experimentalRefusals.Clear();}
    /// <summary>Opt-in isolated joint-only prepared frame. Optional witness is valid only for the synchronous callback; not a renderer, world-placement or scalar receipt.</summary>
    public async Task<Frame> SampleExperimentalStoredClockAsync(double elapsed,CancellationToken token=default,
        Action<NativeAnimationRigBinding.ExperimentalReferenceOverlay>? qualifiedReferenceWitness=null)
    {
        token.ThrowIfCancellationRequested();ObjectDisposedException.ThrowIf(retention is null,this);
        if(Interlocked.CompareExchange(ref sampling,1,0)!=0)throw new InvalidOperationException("Stored cutscene sampling must be serialized.");
        try{
            var baseline=await SampleStoredClockCoreAsync(elapsed,token,true).ConfigureAwait(false);
            ExperimentalOverlapInterval? chosen;
            try{chosen=ChooseExperimentalOverlap(ExperimentalOverlapCandidates,baseline.TimelineSeconds,baseline.Slots.Select(slot=>slot is null).ToArray(),token);}
            catch{ReleaseExperimentalAdmission();baseline.Dispose();throw;}
            if(chosen is null){ReleaseExperimentalAdmission();return baseline;}
            var scheduled=experimentalCandidates.Single(c=>c.Interval==chosen);var c=scheduled.Candidate;int experimentalActor=chosen.ActorIndex;
            if(experimentalRefusals.TryGetValue(chosen,out var refused)){ReleaseExperimentalAdmission();return Unavailable(baseline,chosen,refused);}
            try{
                var actor=Actors[experimentalActor];actor.Request.EnsureCurrent(sessionSource);
                if(experimentalAdmission?.Scheduled!=scheduled)
                {
                    var anchor=actor.Clip.ExactInlineSource??throw new InvalidDataException("Experimental strict anchor unavailable.");
                    bool anchorFirst=anchor.Identity==c.First.Clip;if(!anchorFirst&&anchor.Identity!=c.Second.Clip)throw new InvalidDataException("Experimental strict anchor mismatch.");
                    var other=anchorFirst?c.Second:c.First;var prior=experimentalAdmission;
                    bool reuse=prior is not null&&prior.Scheduled.Interval.ActorIndex==experimentalActor&&prior.OwnedAlternate.Identity==other.Clip&&prior.OwnedAlternate.NativeId==other.Action.RawClip.Id;
                    if(!reuse)ReleaseExperimentalAdmission();
                    NativeInlineAnimationClipSession? alternate=null;IDisposable? lease=null;
                    try{
                        // Every authored occurrence is independently revalidated. Only the immutable exact
                        // alternate payload lease may be reused between adjacent (or backward) same-source pairs.
                        if(!reuse)lease=sessionBudget.Reserve(256*1024,"experimental admitted action metadata");
                        var a=await c.First.RevalidateExperimentalAsync(sessionSource,sessionBudget,token).ConfigureAwait(false);var b=await c.Second.RevalidateExperimentalAsync(sessionSource,sessionBudget,token).ConfigureAwait(false);
                        if(a.Segment is null||b.Segment is null||a.Decoded is null||b.Decoded is null)throw new InvalidDataException("Experimental action proof unavailable.");
                        if(!reuse){alternate=await NativeInlineAnimationClipSession.OpenAsync(sessionSource,other.Clip,other.Action.RawClip.Id,sessionBudget,token:token).ConfigureAwait(false);ExperimentalAlternateOpenCount++;}
                        var nextAlternate=reuse?prior!.OwnedAlternate:alternate!;
                        anchor.EnsureUnchanged();nextAlternate.EnsureUnchanged();
                        var first=anchorFirst?anchor:nextAlternate;var second=anchorFirst?nextAlternate:anchor;
                        if(actor.Clip.Selector.ContainerOrdinal==first.Identity.Ordinal&&actor.Clip.Selector.InlineSha256!=first.Extent.PayloadSha256||actor.Clip.Selector.ContainerOrdinal==second.Identity.Ordinal&&actor.Clip.Selector.InlineSha256!=second.Extent.PayloadSha256)throw new ArchiveException("SourceChanged","Experimental anchor clip changed.");
                        token.ThrowIfCancellationRequested();
                        experimentalAdmission=new(scheduled,first,second,a.Decoded with{Index=c.FirstIndex},b.Decoded with{Index=c.SecondIndex},nextAlternate,reuse?prior!.Retention:lease!);alternate=null;lease=null;
                    }finally{alternate?.Dispose();lease?.Dispose();}
                }
                var admitted=experimentalAdmission;using var frameScratch=sessionBudget.Reserve(checked(65536L+actor.Clip.Binding.Joints.Count*512L),"experimental overlay frame state");var overlay=actor.Clip.ReconstructExperimental([(admitted.First,admitted.FirstAction),(admitted.Second,admitted.SecondAction)],baseline.TimelineSeconds,token);
                if(overlay is null)throw new InvalidDataException("Experimental disjoint reference-local overlay unavailable.");
                var pose=actor.Clip.CreateExperimentalFrame(overlay,token);
                try{admitted.First.EnsureUnchanged();admitted.Second.EnsureUnchanged();actor.Request.EnsureCurrent(sessionSource);token.ThrowIfCancellationRequested();qualifiedReferenceWitness?.Invoke(overlay);token.ThrowIfCancellationRequested();
                    var reasons=Reasons(baseline,chosen);var slots=baseline.DetachSlots();var primary=overlay.Sources[0];
                    slots[experimentalActor]=new(primary.ActionIndex,primary.SourceSeconds,pose,primary.ClipIdentity){ExperimentalSources=overlay.Sources};reasons[experimentalActor]=null;
                    return new(baseline.TimelineSeconds,slots,reasons,baseline.Timeline,baseline.Stored);
                }catch{pose.Dispose();throw;}
            }catch(Exception e)when(e is not ArchiveException {Code:"SourceChanged"}&&(e is InvalidDataException or IOException||e is ArchiveException {Code:"AssetMemoryLimit"})){ReleaseExperimentalAdmission();
                string reason=e is ArchiveException {Code:"AssetMemoryLimit"}?"Experimental joint-only pose exceeds spare memory.":"Experimental joint-only pose could not be qualified.";
                if(e is InvalidDataException)experimentalRefusals[chosen]=reason;
                return Unavailable(baseline,chosen,reason);}
            catch{ReleaseExperimentalAdmission();baseline.Dispose();throw;}
        }finally{Volatile.Write(ref sampling,0);}
        string?[] Reasons(Frame baseline,ExperimentalOverlapInterval chosen)
        {
            var reasons=baseline.UnavailableReasons.ToArray();
            foreach(var candidate in experimentalCandidates.Select(p=>p.Interval))
                if(candidate.ActorIndex!=chosen.ActorIndex&&candidate.Start<=baseline.TimelineSeconds&&baseline.TimelineSeconds<candidate.End&&baseline.Slots[candidate.ActorIndex] is null)
                    reasons[candidate.ActorIndex]="Other overlap candidate not evaluated (one experimental actor at a time).";
            return reasons;
        }
        Frame Unavailable(Frame baseline,ExperimentalOverlapInterval chosen,string reason)
        {
            var reasons=Reasons(baseline,chosen);reasons[chosen.ActorIndex]=reason;
            var slots=baseline.DetachSlots();return new(baseline.TimelineSeconds,slots,reasons,baseline.Timeline,baseline.Stored);
        }
    }
}
