using Deviant.Assets;
using Deviant.Core;

namespace Deviant.Browser;

public sealed partial class CinematicSequenceSession
{
    public const int MaximumCoverageCheckSpans=64,MaximumCoverageCheckActions=64,MaximumCoverageCheckSeconds=180;
    private sealed record CheckedCandidate(int Action,ResourceIdentity Clip);
    private sealed record CoverageProbeSpan(double Start,double End,CheckedCandidate?[] Candidates,string?[] MissingReasons);
    public sealed record CoverageCheckProgress(int CheckedIntervals,int TotalIntervals);
    public sealed record CoverageCheckedInterval(double Start,double End,IReadOnlyList<bool> Verified,IReadOnlyList<string?> Reasons);
    public sealed record CoverageCheckedRole(string Label,double CandidateSeconds,double VerifiedSeconds,int RejectedSlots,int UnboundSlots);
    public sealed record CoverageCheckResult(int TotalIntervals,int CheckedIntervals,double CandidateCommonSeconds,double VerifiedCommonSeconds,IReadOnlyList<CoverageCheckedRole> Roles,IReadOnlyList<CoverageCheckedInterval> Intervals,string? PartialReason):IDisposable
    {
        internal AssetMemoryBudget.Reservation? Retention {get;init;}
        public void Dispose()=>Retention?.Dispose();
        public bool Complete=>PartialReason is null&&CheckedIntervals==TotalIntervals;
        public int UncheckedIntervals=>TotalIntervals-CheckedIntervals;
        public int RejectedSlots=>Roles.Sum(r=>r.RejectedSlots);
        public int UnboundSlots=>Roles.Sum(r=>r.UnboundSlots);
        public double VerifiedActorSeconds=>Roles.Sum(r=>r.VerifiedSeconds);
    }
    /// <summary>Checks original source stamps, not only currently retained alternate clips.</summary>
    public void EnsureCoverageSourceCurrent()
    {
        ObjectDisposedException.ThrowIf(retention is null,this);
        foreach(var actor in Actors){actor.Request.EnsureCurrent(sessionSource);actor.Clip.EnsureUnchanged();}
    }
    private CoverageProbeSpan[] BuildCoverageCheckPlan()
    {
        // Split only at existing retained, exact half-open boundaries. No new source reads.
        var points=RoleCoverage.SelectMany(s=>new[]{s.Start,s.End}).Concat(lazySpans.SelectMany(s=>new[]{s.Start,s.End}))
            .Append(KnownStart).Append(KnownEnd).Where(t=>t>=KnownStart&&t<=KnownEnd).Distinct().Order().ToArray();
        var plan=new List<CoverageProbeSpan>();
        for(int n=0;n+1<points.Length;n++)
        {
            double start=points[n],end=points[n+1];if(end<=start)continue;
            var initial=RoleCoverage.FirstOrDefault(s=>s.Start<=start&&end<=s.End);
            var lazy=lazySpans.FirstOrDefault(s=>s.Start<=start&&end<=s.End);
            var slots=new CheckedCandidate?[Actors.Count];var reasons=new string?[Actors.Count];
            int?[] actions=[initial?.FirstAction,initial?.SecondAction,initial?.ThirdAction];
            string?[] unavailable=[initial?.FirstUnavailable,initial?.SecondUnavailable,initial?.ThirdUnavailable];
            for(int i=0;i<Actors.Count;i++)
            {
                if(actions[i] is {} action)slots[i]=new(action,Actors[i].Request.Clip);
                else if(lazy?.Candidates[i] is {} candidate)slots[i]=new(candidate.Index,candidate.Request.Clip);
                else reasons[i]=unavailable[i]??"No exact retained actor candidate.";
            }
            plan.Add(new(start,end,slots,reasons));
        }
        return plan.ToArray();
    }
    /// <summary>Optional selected-sequence check. Samples actual isolated source poses, never runtime placement or blends.</summary>
    public async Task<CoverageCheckResult> CheckCoverageAsync(IProgress<CoverageCheckProgress>? progress=null,CancellationToken token=default,
        int maximumSpans=MaximumCoverageCheckSpans,int maximumActions=MaximumCoverageCheckActions)
    {
        if(maximumSpans is <1 or >MaximumCoverageCheckSpans||maximumActions is <1 or >MaximumCoverageCheckActions)throw new ArgumentOutOfRangeException(nameof(maximumSpans));
        ObjectDisposedException.ThrowIf(retention is null,this);
        if(Interlocked.CompareExchange(ref sampling,1,0)!=0)throw new InvalidOperationException("Cutscene coverage and preview sampling must be serialized.");
        AssetMemoryBudget.Reservation? metadata=null;
        try
        {
            ReleaseExperimentalAdmission(); // Strict coverage owns the shared ledger; opt-in poses are never counted.
            EnsureCoverageSourceCurrent();
            metadata=sessionBudget.Reserve(checked(4096L+(RoleCoverage.Count+lazySpans.Count+2L)*1024L+maximumSpans*2048L),"cutscene coverage check metadata");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(MaximumCoverageCheckSeconds));
            var ct=deadline.Token;var plan=BuildCoverageCheckPlan();var checkedSpans=new List<CoverageCheckedInterval>();
            var seen=new HashSet<(int Actor,int Action)>();var candidateSeconds=new double[Actors.Count];var verifiedSeconds=new double[Actors.Count];
            var rejected=new int[Actors.Count];var unbound=new int[Actors.Count];double candidateCommon=0,verifiedCommon=0;string? partial=null;
            foreach(var span in plan)
            {
                double duration=span.End-span.Start;for(int i=0;i<Actors.Count;i++)if(span.Candidates[i] is not null)candidateSeconds[i]+=duration;
                if(span.Candidates.All(c=>c is not null))candidateCommon+=duration;
            }
            progress?.Report(new(0,plan.Length));
            try
            {
                foreach(var span in plan)
                {
                    ct.ThrowIfCancellationRequested();
                    if(checkedSpans.Count>=maximumSpans){partial="Interval limit reached.";break;}
                    var newActions=span.Candidates.Select((c,i)=>(c,i)).Where(x=>x.c is not null).Select(x=>(x.i,x.c!.Action)).Where(a=>!seen.Contains(a)).Distinct().ToArray();
                    if(seen.Count+newActions.Length>maximumActions){partial="Action limit reached.";break;}
                    foreach(var action in newActions)seen.Add(action);
                    var passed=span.Candidates.Select(c=>c is not null).ToArray();var reasons=span.MissingReasons.ToArray();
                    foreach(double time in new[]{span.Start,(span.Start+span.End)*.5,Math.BitDecrement(span.End)})
                    {
                        using var frame=await SampleStoredClockCoreAsync(time-KnownStart,ct,false).ConfigureAwait(false);
                        if(frame.TimelineSeconds!=time||frame.Slots.Count!=Actors.Count)throw new InvalidDataException("Coverage sample clock changed.");
                        for(int i=0;i<Actors.Count;i++)
                        {
                            var slot=frame.Slots[i];var expected=span.Candidates[i];
                            if(expected is null){if(slot is not null)throw new InvalidDataException("Coverage sample has an unqualified actor.");continue;}
                            if(slot is null){passed[i]=false;reasons[i]=frame.UnavailableReasons[i]??"Exact actor pose unavailable.";continue;}
                            if(slot.ActionIndex!=expected.Action||slot.Clip!=expected.Clip||!float.IsFinite(slot.SourceSeconds)||slot.Pose.Primitives.Count==0)
                                throw new InvalidDataException("Coverage sample exact actor or clip identity changed.");
                        }
                    }
                    ct.ThrowIfCancellationRequested();double duration=span.End-span.Start;
                    for(int i=0;i<Actors.Count;i++)
                    {
                        if(passed[i])verifiedSeconds[i]+=duration;
                        else if(span.Candidates[i] is null)unbound[i]++;
                        else rejected[i]++;
                    }
                    if(passed.All(p=>p))verifiedCommon+=duration;
                    checkedSpans.Add(new(span.Start,span.End,Array.AsReadOnly(passed),Array.AsReadOnly(reasons)));
                    progress?.Report(new(checkedSpans.Count,plan.Length));
                }
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){partial=token.IsCancellationRequested?"Cancelled.":"Time limit reached.";}
            // Even a partial result is publishable only for the still-current exact source.
            EnsureCoverageSourceCurrent();
            var roles=Actors.Select((actor,i)=>new CoverageCheckedRole(actor.Label,candidateSeconds[i],verifiedSeconds[i],rejected[i],unbound[i])).ToArray();
            metadata.ReduceTo(checked(4096L+checkedSpans.Count*2048L));
            var result=new CoverageCheckResult(plan.Length,checkedSpans.Count,candidateCommon,verifiedCommon,Array.AsReadOnly(roles),checkedSpans.AsReadOnly(),partial){Retention=metadata};metadata=null;return result;
        }
        catch(ArchiveException e)when(e.Code=="SourceChanged"){verifiedAlternates.Clear();throw;}
        finally{metadata?.Dispose();Volatile.Write(ref sampling,0);}
    }
}
