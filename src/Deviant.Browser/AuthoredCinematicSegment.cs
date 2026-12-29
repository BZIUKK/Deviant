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
        if(!float.IsFinite(first)||!float.IsFinite(last)||first<trimStart||last<first)return null;
        if(last<=trimEnd)return segment;
        // The native clock stores absolute single-precision 30fps milliseconds, whereas source frames
        // use a single-precision seconds period. Subtracting distant absolute endpoints can round
        // a mathematically identical integer-frame interval a few ULPs beyond its authored trim.
        // Only rescue that exactly demonstrated profile; no generic epsilon and no terminal wrap.
        if(!TryProveNativeGridTerminal(a,t,timing,trimStart,trimEnd,last,out double correctionLimit))return null;
        return new(start,end,0,a.Speed,trimStart,trimEnd,correctionLimit);
    }
    private static bool TryProveNativeGridTerminal(MovieAnimationTiming a,MoviePhysicalTiming t,AnimationVersion14Timing timing,float trimStart,float trimEnd,float last,out double correctionLimit)
    {
        correctionLimit=0;
        if(a.Loops!=1||a.Speed!=1f||t.LocalOffsetSeconds!=0d||timing.Period!=1f/30f||
           a.StartFrame!=MathF.Truncate(a.StartFrame)||a.EndFrame!=MathF.Truncate(a.EndFrame)||
           t.StartSeconds is not {} start||t.EndSeconds is not {} end||
           !TryGridIndex(start,out int firstGrid,out float startMs)||!TryGridIndex(end,out int lastGrid,out float endMs))return false;
        int span=lastGrid-firstGrid;
        if(span<=0||(double)a.EndFrame-a.StartFrame!=span)return false;
        float deltaMs=endMs-startMs,local=deltaMs/1000f;
        // Half-ULP rounding bounds for each endpoint product and subtraction, then conversion,
        // source trim multiplication and final addition. The known grid/period representation
        // mismatch is charged over the exact integer span, not the absolute clock.
        double mismatch=Math.Abs((double)MoviePhysicalTiming.GridMilliseconds-1000d*timing.Period)*span;
        double envelope=(mismatch+(Ulp(startMs)+Ulp(endMs)+Ulp(deltaMs))*.5)/1000d+
            (Ulp(local)+Ulp(trimStart)+Ulp(trimEnd)+Ulp(last))*.5;
        // Distinguishable integer grid endpoints alone are not enough at extremely large times:
        // reject any representation envelope that could materially change a source frame.
        double overshoot=(double)last-trimEnd;
        if(!double.IsFinite(envelope)||envelope<=0||envelope>=timing.Period/4d||overshoot<=0||overshoot>envelope)return false;
        correctionLimit=envelope;return true;
    }
    private static bool TryGridIndex(double seconds,out int index,out float milliseconds)
    {
        index=0;milliseconds=(float)(seconds*1000d);
        if(!double.IsFinite(seconds)||seconds<0||!float.IsFinite(milliseconds))return false;
        double nearest=Math.Round((double)milliseconds/MoviePhysicalTiming.GridMilliseconds,MidpointRounding.ToEven);
        // Integer indices must be exactly representable as float and the neighboring products distinct.
        if(nearest<0||nearest>=1<<24)return false;
        index=(int)nearest;
        float reconstructed=(float)index*MoviePhysicalTiming.GridMilliseconds;
        return reconstructed==milliseconds&&seconds==(double)reconstructed/1000d&&
            (index==0||(float)(index-1)*MoviePhysicalTiming.GridMilliseconds!=reconstructed)&&
            (float)(index+1)*MoviePhysicalTiming.GridMilliseconds!=reconstructed;
    }
    private static double Ulp(float value)=>Math.Max((double)MathF.BitIncrement(value)-value,(double)value-MathF.BitDecrement(value));
}

public sealed class AuthoredCinematicSegment
{
    private readonly float offsetMs,speed,trimStart,trimEnd;
    private readonly double gridTerminalCorrection;
    public bool UsesNativeGridTerminalNormalization=>gridTerminalCorrection>0;
    internal AuthoredCinematicSegment(double start,double end,float offsetMs,float speed,float trimStart,float trimEnd,double gridTerminalCorrection=0)
    { TimelineStart=start;TimelineEnd=end;this.offsetMs=offsetMs;this.speed=speed;this.trimStart=trimStart;this.trimEnd=trimEnd;this.gridTerminalCorrection=gridTerminalCorrection; }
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
        if(float.IsFinite(result)&&result>trimEnd&&gridTerminalCorrection>0&&(double)result-trimEnd<=gridTerminalCorrection)return trimEnd;
        if(!float.IsFinite(result)||result<trimStart||result>trimEnd)throw new InvalidDataException("Stored action source time outside verified trim.");
        return result;
    }
}
