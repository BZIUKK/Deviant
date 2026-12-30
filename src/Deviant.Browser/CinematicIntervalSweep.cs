using Deviant.Formats.Narrative;

namespace Deviant.Browser;

/// <summary>Exact stored animation activity by raw role key, without blend or runtime selection inference.</summary>
public static class CinematicIntervalSweep
{
    public const int MaximumActions=512,MaximumBoundaries=1026,MaximumRetainedRoleEntries=16384;
    public sealed record Action(int Index,ulong RoleKey,double? Start,double? End)
    { public MovieAnimationPlaybackProfile? Playback {get;init;} }
    public sealed record Interval(double Start,double End,IReadOnlyDictionary<ulong,int> UniqueActions,IReadOnlyList<ulong> AmbiguousRoles,bool UnknownRoleActive)
    { public IReadOnlyDictionary<ulong,OverlapKind> OverlapReasons {get;init;}=new Dictionary<ulong,OverlapKind>(); }
    public enum OverlapKind { UnknownProperties,UncertainInterval,ContextSelectedLayer,SameNamedLayer,DifferentNamedLayers,GraphMaskOrAdditive }
    public static OverlapKind ClassifyOverlap(IEnumerable<MovieAnimationPlaybackProfile?> profiles)
    {
        var rows=profiles.Take(MaximumActions+1).ToArray();
        if(rows.Length is <2 or >MaximumActions||rows.Any(p=>p is not {MetadataQualified:true}))return OverlapKind.UnknownProperties;
        var exact=rows.Select(p=>p!).ToArray();
        // These authored options complicate composition, even when names are different.
        // They do not prove which joints contribute or what a native weight evaluator does.
        if(exact.Any(p=>p.EnableBlendMask==1||p.HasGraphReference||p.BlendToMotionGraph==1||p.HasAdditiveReference))return OverlapKind.GraphMaskOrAdditive;
        if(exact.Any(p=>p.LayerName.Text==""))return OverlapKind.ContextSelectedLayer;
        return exact.Select(p=>p.LayerName.Text).Distinct(StringComparer.Ordinal).Count()==1?OverlapKind.SameNamedLayer:OverlapKind.DifferentNamedLayers;
    }
    public static string DescribeOverlap(OverlapKind reason)=>reason switch
    {
        OverlapKind.SameNamedLayer=>"Overlapping actions on the same stored layer; blend unresolved.",
        OverlapKind.DifferentNamedLayers=>"Different stored layer names overlap; mask and blend order unverified.",
        OverlapKind.ContextSelectedLayer=>"Layer depends on runtime context; overlapping pose unresolved.",
        OverlapKind.GraphMaskOrAdditive=>"Overlapping actions specify a graph, blend mask or additive reference; composition unverified.",
        OverlapKind.UncertainInterval=>"Overlapping or uncertain stored action times; pose unresolved.",
        _=>"Overlapping stored actions have unverified playback properties; pose unresolved."
    };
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
            var active=new Dictionary<ulong,List<(int Index,bool Certain,MovieAnimationPlaybackProfile? Playback)>>();bool unknownRole=false;
            foreach(var action in actions)
            {
                token.ThrowIfCancellationRequested();double? a=action.Start is {} x&&double.IsFinite(x)&&x>=0?x:null,b=action.End is {} y&&double.IsFinite(y)&&y>=0?y:null;
                if(a is not null&&b is not null&&b<a){a=null;b=null;} // invalid interval is uncertain, never inactive by assumption
                if(a is not null&&b is not null&&a==b)continue; // zero-duration action has no half-open visible pose
                if((a is null||a<end)&&(b is null||b>start))
                {
                    if(action.RoleKey==0){unknownRole=true;continue;}
                    if(!active.TryGetValue(action.RoleKey,out var members))active.Add(action.RoleKey,members=[]);
                    members.Add((action.Index,a is not null&&b is not null,action.Playback));
                }
            }
            var unique=new Dictionary<ulong,int>();var ambiguous=new List<ulong>();var reasons=new Dictionary<ulong,OverlapKind>();
            foreach(var (role,members) in active)
            {
                if(!unknownRole&&members.Count==1&&members[0].Certain)unique.Add(role,members[0].Index);else{ambiguous.Add(role);reasons[role]=unknownRole||members.Any(m=>!m.Certain)?OverlapKind.UncertainInterval:ClassifyOverlap(members.Select(m=>m.Playback));}
            }
            retained=checked(retained+unique.Count+ambiguous.Count);if(retained>MaximumRetainedRoleEntries)throw new InvalidDataException("Stored interval role-entry cap exceeded.");
            result.Add(new(start,end,new System.Collections.ObjectModel.ReadOnlyDictionary<ulong,int>(unique),ambiguous.AsReadOnly(),unknownRole){OverlapReasons=new System.Collections.ObjectModel.ReadOnlyDictionary<ulong,OverlapKind>(reasons)});
        }
        return result.AsReadOnly();
    }
}