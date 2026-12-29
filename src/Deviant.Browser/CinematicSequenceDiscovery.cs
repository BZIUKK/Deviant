using Deviant.Assets;

namespace Deviant.Browser;

/// <summary>Retained exact stored role activity from an already-decoded complete list. No source read, pose or placement claim.</summary>
public readonly record struct CinematicCutsceneActionClock(int ActionIndex,ulong RoleKey,double? Start,double? End,bool DirectSegmentCandidate,CinematicActionReference? ExactRow)
{
    public bool UnknownRole=>RoleKey==0;
    public bool UnknownTiming=>Start is null||End is null;
}
public sealed record CinematicCutsceneActivity(double Start,double End,IReadOnlyList<CinematicCutsceneActionClock> Actions);
public sealed record CinematicSequenceOpportunity(CinematicCutsceneEntry Entry,int MaximumRoles,double OverlapSeconds,double RoleSeconds,double PreviewRoleSeconds);
public sealed record CinematicSequenceDiscoveryResult(IReadOnlyList<CinematicSequenceOpportunity> Ranked,int Visited,int WithActivity,int Qualified,int BoundedOmissions);

/// <summary>Metadata-only candidate ranking. Independent exact model and motion admission is still required on preview.</summary>
public static class CinematicSequenceDiscovery
{
    public const int MaximumResults=128;
    public static CinematicSequenceOpportunity? Describe(CinematicCutsceneEntry entry,Func<CinematicActionReference,ulong?> objectGuid,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!entry.Complete||entry.QualifiedActions>CinematicIntervalSweep.MaximumActions||entry.Activity is not {} activity||activity.Actions.Count!=entry.QualifiedAnimationActions||
            entry.ExactIndexedAnimations.Count!=entry.QualifiedAnimationActions||activity.Actions.Count>CinematicIntervalSweep.MaximumActions)return null;
        var byIndex=new Dictionary<int,ulong>();
        foreach(var action in activity.Actions)
        {
            token.ThrowIfCancellationRequested();
            if(action.DirectSegmentCandidate&&action.RoleKey!=0&&action.ExactRow is {} row&&row.Keys.Primary==action.RoleKey&&entry.ExactIndexedAnimations.Any(r=>ReferenceEquals(r,row))&&objectGuid(row) is {} guid&&guid!=0)
                byIndex.TryAdd(action.ActionIndex,guid);
        }
        if(byIndex.Values.Distinct().Take(2).Count()<2)return null;
        var intervals=CinematicIntervalSweep.Plan(activity.Actions.Select(a=>new CinematicIntervalSweep.Action(a.ActionIndex,a.RoleKey,a.Start,a.End)).ToArray(),activity.Start,activity.End,token);
        int max=0;double overlap=0,roleSeconds=0,previewRoleSeconds=0;
        foreach(var interval in intervals)
        {
            token.ThrowIfCancellationRequested();int count=interval.UniqueActions.Values.Where(byIndex.ContainsKey).Select(i=>byIndex[i]).Distinct().Count();
            max=Math.Max(max,count);if(count>=2){overlap+=interval.End-interval.Start;roleSeconds+=(interval.End-interval.Start)*count;previewRoleSeconds+=(interval.End-interval.Start)*Math.Min(count,3);}
        }
        return max>=2&&overlap>0?new(entry,max,overlap,roleSeconds,previewRoleSeconds):null;
    }
    public static CinematicSequenceDiscoveryResult Rank(IReadOnlyList<CinematicCutsceneEntry> entries,Func<CinematicActionReference,ulong?> objectGuid,AssetMemoryBudget memory,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(entries.Count>CinematicCutsceneCatalog.MaximumLists)throw new InvalidDataException("Cutscene discovery scope exceeds retained list cap.");
        using var scratch=memory.Reserve(4L*1024*1024,"bounded retained cutscene overlap discovery");
        var ranked=new List<CinematicSequenceOpportunity>();int visited=0,withActivity=0,qualified=0,omissions=0;
        foreach(var entry in entries)
        {
            token.ThrowIfCancellationRequested();visited++;if(entry.Activity is null)continue;withActivity++;
            try
            {
                if(Describe(entry,objectGuid,token) is not {} candidate)continue;qualified++;ranked.Add(candidate);
                if(ranked.Count>MaximumResults){ranked.Sort(Compare);ranked.RemoveAt(ranked.Count-1);}
            }
            catch(InvalidDataException){omissions++;}
        }
        ranked.Sort(Compare);return new(ranked.AsReadOnly(),visited,withActivity,qualified,omissions);
    }
    private static int Compare(CinematicSequenceOpportunity a,CinematicSequenceOpportunity b)
    {
        // Long usable spans rank above one-frame crowd actions. The actual viewer supports at most three roles.
        int c=b.PreviewRoleSeconds.CompareTo(a.PreviewRoleSeconds);if(c!=0)return c;
        c=b.OverlapSeconds.CompareTo(a.OverlapSeconds);if(c!=0)return c;
        c=Math.Min(b.MaximumRoles,3).CompareTo(Math.Min(a.MaximumRoles,3));if(c!=0)return c;
        c=a.Entry.Script.Ordinal.CompareTo(b.Entry.Script.Ordinal);return c!=0?c:a.Entry.ListStart.CompareTo(b.Entry.ListStart);
    }
}
