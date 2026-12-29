using Deviant.Assets;

namespace Deviant.Browser;

public sealed record CinematicObservedStart(int ObservationOrdinal,int CandidateCount)
{
    public bool UniqueInPriorDependencyScope=>CandidateCount==1;
}

/// <summary>Independent, pinned native action initialization observations. These do not establish actual
/// clip playback, a named performer, live source rig lineage, or which repeated extent ran.</summary>
public static partial class MovieCinematicObservedEvidence
{
    private const string IndexSha="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private const string DependencySha="c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e";
    private sealed record PinnedStart(int ObservationOrdinal,int CandidateCount,long ScriptOrdinal,int Start,int End,
        string ActionSha,long ClipOrdinal,uint ClipId,ulong Entity,ulong RelativeTo,ulong ParentEntity);
    private static readonly ILookup<(long,int,int),PinnedStart> byAction=Pinned().ToLookup(p=>(p.ScriptOrdinal,p.Start,p.End));

    public static IReadOnlyList<CinematicObservedStart> Match(SourceRevision revision,string dependencySha,CinematicActionReference row)
    {
        if(revision.IndexContentId!=IndexSha||!string.Equals(dependencySha,DependencySha,StringComparison.OrdinalIgnoreCase)||
            row.Script.IndexContentId!=IndexSha||row.Script.MemberPath is not null||row.RawClip.Type!=2033||
            row.Clip is not {IndexContentId:IndexSha,MemberPath:null} clip||!row.ClipFrame.Qualified)return [];
        var key=(row.Script.Ordinal,row.ActionStart,row.ActionEnd);
        if(!byAction.Contains(key))return [];
        return byAction[key].Where(p=>
            string.Equals(p.ActionSha,row.ActionSha256,StringComparison.OrdinalIgnoreCase)&&p.ClipOrdinal==clip.Ordinal&&p.ClipId==row.RawClip.Id&&
            p.Entity==row.Keys.Primary&&p.RelativeTo==row.Keys.Secondary&&p.ParentEntity==row.Keys.ParentEntity)
            .Select(p=>new CinematicObservedStart(p.ObservationOrdinal,p.CandidateCount)).Distinct().ToArray();
    }
}
