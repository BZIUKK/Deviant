using Deviant.Formats.Animation;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

/// <summary>Compact selected action clock; isolated direct source sample only.
/// No graph, external-relative composition, reverse, wrap or runtime placement.</summary>
public sealed record AuthoredCinematicSegmentSpec(MoviePhysicalTiming Clock,MovieAnimationTiming Animation)
{
    public static AuthoredCinematicSegmentSpec? FromAction(MovieTimelineAction action)=>
        action is {AnimationReference:{Type:2033},MotionGraphSource:null,AnimationTiming:{Qualified:true,Loops:1,Speed:>0,StartFrame:>=0,EndFrame:>=0} a}
        &&a.EndFrame>a.StartFrame&&action.PhysicalTiming is {DurationSeconds:>0,StartSeconds:not null,EndSeconds:not null,LocalOffsetSeconds:>=0} t
        ?new(t,a):null;

    public AuthoredCinematicSegment? Bind(AnimationVersion14Timing timing)
    {
        var a=Animation;var t=Clock;
        if(a is not {Qualified:true,Loops:1,Speed:>0,StartFrame:>=0}||a.EndFrame<=a.StartFrame||
           t.StartSeconds is not {} start||t.EndSeconds is not {} end||t.DurationSeconds is not {} duration||
           t.LocalOffsetSeconds is not {} offset||!double.IsFinite(start)||!double.IsFinite(end)||
           !double.IsFinite(duration)||!double.IsFinite(offset)||start<0||end<=start||Math.Abs(duration-(end-start))>1e-9||offset<0||
           timing.Count<2||!float.IsFinite(timing.Period)||timing.Period<=0||!float.IsFinite(timing.Duration)||
           a.EndFrame>timing.Count-1)return null;
        float trimStart=a.StartFrame*timing.Period,trimEnd=a.EndFrame*timing.Period;
        if(!float.IsFinite(trimStart)||!float.IsFinite(trimEnd)||trimEnd>timing.Duration||trimEnd<=trimStart)return null;
        var segment=new AuthoredCinematicSegment(start,end,(float)(offset*1000),a.Speed,trimStart,trimEnd);
        // Refuse windows crossing a loop/terminal boundary rather than inventing
        // the runtime's distinct conditional negative seek behavior.
        float first=segment.UnboundedSourceSeconds(0),last=segment.UnboundedSourceSeconds(segment.Duration);
        return float.IsFinite(first)&&float.IsFinite(last)&&first>=trimStart&&last>=first&&last<=trimEnd?segment:null;
    }
}

public sealed class AuthoredCinematicSegment
{
    private readonly float offsetMs,speed,trimStart,trimEnd;
    internal AuthoredCinematicSegment(double start,double end,float offsetMs,float speed,float trimStart,float trimEnd)
    { TimelineStart=start;TimelineEnd=end;this.offsetMs=offsetMs;this.speed=speed;this.trimStart=trimStart;this.trimEnd=trimEnd; }
    public double TimelineStart{get;}
    public double TimelineEnd{get;}
    public double Duration=>TimelineEnd-TimelineStart;
    internal float UnboundedSourceSeconds(double elapsed)
    {
        // Same scalar chronology as native scheduling and finite forward seek.
        float timelineMs=(float)((TimelineStart+elapsed)*1000),startMs=(float)(TimelineStart*1000);
        float local=(timelineMs-startMs+offsetMs)/1000f;
        return trimStart+local*speed;
    }
    public float SourceSeconds(double elapsed)
    {
        if(!double.IsFinite(elapsed)||elapsed<0||elapsed>Duration)throw new ArgumentOutOfRangeException(nameof(elapsed));
        float result=UnboundedSourceSeconds(elapsed);
        if(!float.IsFinite(result)||result<trimStart||result>trimEnd)throw new InvalidDataException("Stored action source time outside verified trim.");
        return result;
    }
}
