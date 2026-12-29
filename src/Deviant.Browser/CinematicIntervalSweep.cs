namespace Deviant.Browser;

/// <summary>Exact stored animation activity by raw role key, without blend or runtime selection inference.</summary>
public static class CinematicIntervalSweep
{
    public const int MaximumActions=512,MaximumBoundaries=1026,MaximumRetainedRoleEntries=16384;
    public sealed record Action(int Index,ulong RoleKey,double? Start,double? End);
    public sealed record Interval(double Start,double End,IReadOnlyDictionary<ulong,int> UniqueActions,IReadOnlyList<ulong> AmbiguousRoles,bool UnknownRoleActive);
    public static IReadOnlyList<Interval> Plan(IReadOnlyList<Action> actions,double knownStart,double knownEnd,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!double.IsFinite(knownStart)||!double.IsFinite(knownEnd)||knownStart<0||knownEnd<=knownStart||actions.Count>MaximumActions||actions.Select(a=>a.Index).Distinct().Count()!=actions.Count)
            throw new InvalidDataException("Stored interval sweep bounds unavailable.");
        var boundaries=new SortedSet<double>{knownStart,knownEnd};
        foreach(var action in actions)
        {
            token.ThrowIfCancellationRequested();if(action.Start is {} start&&double.IsFinite(start)&&start>=knownStart&&start<=knownEnd)boundaries.Add(start);
            if(action.End is {} end&&double.IsFinite(end)&&end>=knownStart&&end<=knownEnd)boundaries.Add(end);
        }
        if(boundaries.Count>MaximumBoundaries)throw new InvalidDataException("Stored interval boundary cap exceeded.");
        var points=boundaries.ToArray();var result=new List<Interval>();int retained=0;
        for(int i=0;i+1<points.Length;i++)
        {
            token.ThrowIfCancellationRequested();double start=points[i],end=points[i+1];
            var active=new Dictionary<ulong,List<(int Index,bool Certain)>>();bool unknownRole=false;
            foreach(var action in actions)
            {
                token.ThrowIfCancellationRequested();double? a=action.Start is {} x&&double.IsFinite(x)&&x>=0?x:null,b=action.End is {} y&&double.IsFinite(y)&&y>=0?y:null;
                if(a is not null&&b is not null&&b<a){a=null;b=null;} // invalid interval is uncertain, never inactive by assumption
                if(a is not null&&b is not null&&a==b)continue; // zero-duration action has no half-open visible pose
                if((a is null||a<end)&&(b is null||b>start))
                {
                    if(action.RoleKey==0){unknownRole=true;continue;}
                    if(!active.TryGetValue(action.RoleKey,out var members))active.Add(action.RoleKey,members=[]);
                    members.Add((action.Index,a is not null&&b is not null));
                }
            }
            var unique=new Dictionary<ulong,int>();var ambiguous=new List<ulong>();
            foreach(var (role,members) in active)
            {
                if(!unknownRole&&members.Count==1&&members[0].Certain)unique.Add(role,members[0].Index);else ambiguous.Add(role);
            }
            retained=checked(retained+unique.Count+ambiguous.Count);if(retained>MaximumRetainedRoleEntries)throw new InvalidDataException("Stored interval role-entry cap exceeded.");
            result.Add(new(start,end,new System.Collections.ObjectModel.ReadOnlyDictionary<ulong,int>(unique),ambiguous.AsReadOnly(),unknownRole));
        }
        return result.AsReadOnly();
    }
}