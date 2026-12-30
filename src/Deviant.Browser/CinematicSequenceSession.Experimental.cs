using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public sealed partial class CinematicSequenceSession
{
    private sealed record ExperimentalCandidate(double Start,double End,int FirstIndex,int SecondIndex,AuthoredCinematicClipRequest First,AuthoredCinematicClipRequest Second);
    private sealed record ExperimentalAdmission(NativeInlineAnimationClipSession First,NativeInlineAnimationClipSession Second,MovieTimelineAction FirstAction,MovieTimelineAction SecondAction,NativeInlineAnimationClipSession OwnedAlternate,IDisposable Retention):IDisposable
    {public void Dispose(){try{OwnedAlternate.Dispose();}finally{Retention.Dispose();}}}
    private ExperimentalCandidate? experimentalCandidate;
    private int experimentalActor=-1;
    private string? experimentalRefusal;
    private ExperimentalAdmission? experimentalAdmission;
    private IDisposable? experimentalRetention;
    public bool HasExperimentalOverlapCandidate=>experimentalCandidate is not null;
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
        foreach(var c in candidates){for(int i=0;i<Actors.Count;i++){var current=Actors[i].Request;if(!SameActor(current,c.First)||!SameActor(current,c.Second)||(current.Clip!=c.First.Clip&&current.Clip!=c.Second.Clip))continue;
            try{experimentalRetention=sessionBudget.Reserve(256*1024,"experimental overlap exact candidate");}catch(ArchiveException e)when(e.Code=="AssetMemoryLimit"){return;}
            // Coalesce adjacent subintervals for the identical pair only.
            double end=c.End;foreach(var next in candidates.Where(n=>n.FirstIndex==c.FirstIndex&&n.SecondIndex==c.SecondIndex).OrderBy(n=>n.Start)){if(next.Start==end)end=next.End;}
            experimentalCandidate=c with{End=end};experimentalActor=i;return;}}
    }
    private void ReleaseExperimentalAdmission(){experimentalAdmission?.Dispose();experimentalAdmission=null;}
    private void DisposeExperimental(){ReleaseExperimentalAdmission();experimentalRetention?.Dispose();experimentalRetention=null;experimentalCandidate=null;}
    /// <summary>Opt-in isolated joint-only prepared frame. Optional witness is valid only for the synchronous callback; not a renderer, world-placement or scalar receipt.</summary>
    public async Task<Frame> SampleExperimentalStoredClockAsync(double elapsed,CancellationToken token=default,
        Action<NativeAnimationRigBinding.ExperimentalReferenceOverlay>? qualifiedReferenceWitness=null)
    {
        token.ThrowIfCancellationRequested();ObjectDisposedException.ThrowIf(retention is null,this);
        if(Interlocked.CompareExchange(ref sampling,1,0)!=0)throw new InvalidOperationException("Stored cutscene sampling must be serialized.");
        try{
            var baseline=await SampleStoredClockCoreAsync(elapsed,token,true).ConfigureAwait(false);var c=experimentalCandidate;
            if(c is null||baseline.TimelineSeconds<c.Start||baseline.TimelineSeconds>=c.End||baseline.Slots[experimentalActor] is not null)return baseline;
            if(experimentalRefusal is {} refused)return Unavailable(baseline,refused);
            try{
                var actor=Actors[experimentalActor];actor.Request.EnsureCurrent(sessionSource);
                if(experimentalAdmission is null){NativeInlineAnimationClipSession? alternate=null;IDisposable? lease=null;
                    try{lease=sessionBudget.Reserve(256*1024,"experimental admitted action metadata");
                        var a=await c.First.RevalidateExperimentalAsync(sessionSource,sessionBudget,token).ConfigureAwait(false);var b=await c.Second.RevalidateExperimentalAsync(sessionSource,sessionBudget,token).ConfigureAwait(false);
                        if(a.Segment is null||b.Segment is null||a.Decoded is null||b.Decoded is null)throw new InvalidDataException("Experimental action proof unavailable.");
                        var anchor=actor.Clip.ExactInlineSource??throw new InvalidDataException("Experimental strict anchor unavailable.");
                        bool anchorFirst=anchor.Identity==c.First.Clip;if(!anchorFirst&&anchor.Identity!=c.Second.Clip)throw new InvalidDataException("Experimental strict anchor mismatch.");
                        var other=anchorFirst?c.Second:c.First;
                        alternate=await NativeInlineAnimationClipSession.OpenAsync(sessionSource,other.Clip,other.Action.RawClip.Id,sessionBudget,token:token).ConfigureAwait(false);
                        var first=anchorFirst?anchor:alternate;var second=anchorFirst?alternate:anchor;
                        if(actor.Clip.Selector.ContainerOrdinal==first.Identity.Ordinal&&actor.Clip.Selector.InlineSha256!=first.Extent.PayloadSha256||actor.Clip.Selector.ContainerOrdinal==second.Identity.Ordinal&&actor.Clip.Selector.InlineSha256!=second.Extent.PayloadSha256)throw new ArchiveException("SourceChanged","Experimental anchor clip changed.");
                        token.ThrowIfCancellationRequested();experimentalAdmission=new(first,second,a.Decoded with{Index=c.FirstIndex},b.Decoded with{Index=c.SecondIndex},alternate,lease);alternate=null;lease=null;
                    }finally{alternate?.Dispose();lease?.Dispose();}}
                var admitted=experimentalAdmission;using var frameScratch=sessionBudget.Reserve(checked(65536L+actor.Clip.Binding.Joints.Count*512L),"experimental overlay frame state");var overlay=actor.Clip.ReconstructExperimental([(admitted.First,admitted.FirstAction),(admitted.Second,admitted.SecondAction)],baseline.TimelineSeconds,token);
                if(overlay is null)throw new InvalidDataException("Experimental disjoint reference-local overlay unavailable.");
                var pose=actor.Clip.CreateExperimentalFrame(overlay,token);
                try{admitted.First.EnsureUnchanged();admitted.Second.EnsureUnchanged();actor.Request.EnsureCurrent(sessionSource);token.ThrowIfCancellationRequested();qualifiedReferenceWitness?.Invoke(overlay);token.ThrowIfCancellationRequested();
                    var slots=baseline.DetachSlots();var reasons=baseline.UnavailableReasons.ToArray();var primary=overlay.Sources[0];
                    slots[experimentalActor]=new(primary.ActionIndex,primary.SourceSeconds,pose,primary.ClipIdentity){ExperimentalSources=overlay.Sources};reasons[experimentalActor]=null;
                    return new(baseline.TimelineSeconds,slots,reasons,baseline.Timeline,baseline.Stored);
                }catch{pose.Dispose();throw;}
            }catch(Exception e)when(e is not ArchiveException {Code:"SourceChanged"}&&(e is InvalidDataException or IOException||e is ArchiveException {Code:"AssetMemoryLimit"})){ReleaseExperimentalAdmission();
                string reason=e is ArchiveException {Code:"AssetMemoryLimit"}?"Experimental joint-only pose exceeds spare memory.":"Experimental joint-only pose could not be qualified.";
                if(e is InvalidDataException)experimentalRefusal=reason;
                return Unavailable(baseline,reason);}
            catch{ReleaseExperimentalAdmission();baseline.Dispose();throw;}
        }finally{Volatile.Write(ref sampling,0);}
        Frame Unavailable(Frame baseline,string reason)
        {
            var reasons=baseline.UnavailableReasons.ToArray();reasons[experimentalActor]=reason;
            var slots=baseline.DetachSlots();return new(baseline.TimelineSeconds,slots,reasons,baseline.Timeline,baseline.Stored);
        }
    }
}
