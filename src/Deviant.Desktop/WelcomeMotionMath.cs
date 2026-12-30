using System.Windows;

namespace Deviant.Desktop;

/// <summary>Approved Welcome v6 profile, independent clock domains and stable lattice identities.</summary>
public static class WelcomeMotionMath
{
    public const int DriftSeed = 87842286, GridSize = 200, GridSpeed = 70, FlickerSpeed = 36, RowDrift = 30, SubdivisionDepth = 1;
    public static readonly IReadOnlyList<double> RowOffsets = Array.AsReadOnly(new double[] { .4, -.2, .6, -.7, .2, -.4, .7, -.5 });
    public static double Hash(int key)
    {
        unchecked { uint h = (uint)(key * 0x45d9f3b); h = (h ^ (h >> 16)) * 0x45d9f3b; return (h ^ (h >> 16)) / 4294967296d; }
    }
    public static double DriftFor(int row,int seed=DriftSeed) => RowDrift + 15 * Hash((row + 1) ^ seed);
    public static double Width(double width) => Math.Clamp(width * .075, 76, 138) * GridSize / 100;
    public static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    public static double Shift(int row, double cellWidth, double time, double travel, int seed=DriftSeed) =>
        cellWidth * (travel + row * .5 + Math.Sin(time * .26 + row * 2.3) * DriftFor(row,seed) * .004);
    public static double Light(int key, double lightTime, bool dot, bool reduced = false)
    {
        if (reduced) return dot ? Hash(key + 51) < .42 ? 1 : 0 : 1;
        double phase = Hash(key + 51), period = 6 + Hash(key + 92) * 4;
        double progress = lightTime / period + phase;
        double u = progress - Math.Floor(progress);
        // A relocation cohort changes only in the dark window, not at the visible peak.
        int cohort = unchecked((int)Math.Floor(progress + .58));
        if (Hash(unchecked(key + cohort * 739 + 61)) < .14) return 0;
        double end = dot ? .76 : .55;
        if (u < .36)
        {
            double v = u / .36;
            double ripple = Math.Pow(Math.Sin(v * 3.5 * Math.PI), 2);
            return (1 - Smooth(v)) * (1 - .73 * ripple * Smooth(v * 6));
        }
        return Smooth((u - end) / .2);
    }
    public static double Heat(double previous, bool hit, double dt) => previous + ((hit ? 1 : 0) - previous) * (1 - Math.Exp(-Math.Clamp(dt, 0, .07) * (hit ? 10 : 5)));
    public static bool Touches(double x, double z, double y, double tipY, double w, Rect r)
    {
        if (r.IsEmpty || Math.Max(y, tipY) <= r.Top || Math.Min(y, tipY) >= r.Bottom || tipY == y) return false;
        double a = (r.Top - y) / (tipY - y), b = (r.Bottom - y) / (tipY - y);
        double lo = Math.Max(0, Math.Min(a, b)), hi = Math.Min(1, Math.Max(a, b));
        return Math.Min(x + (z - x) * lo, x + (z - x) * hi) < r.Right &&
            Math.Max(x + w + (z - x - w) * lo, x + w + (z - x - w) * hi) > r.Left;
    }
    public static double RailFade(double height, double occupied) => Math.Max(1, Math.Min(165, (height - occupied) * .68));
    public static int EffectiveFrameRate(int? monitorHz,int manualCap)
    { int current=monitorHz is >= 10 and <= 1000?monitorHz.Value:60;return manualCap>0?Math.Min(current,manualCap):current; }
    public static TimeSpan FrameInterval(int refreshHz) => TimeSpan.FromTicks((long)Math.Ceiling(TimeSpan.TicksPerSecond/(double)Math.Clamp(refreshHz,10,1000)));
    public static TimeSpan FrameInterval(bool homeVisible) => FrameInterval(60);
    public static bool ShouldDrawPattern(bool staticFrame,bool highContrast) => !staticFrame && !highContrast;
    public static bool ShouldAnimate(bool enabled, bool loaded, bool visible, bool minimized, bool reduced, bool saver) =>
        enabled && loaded && visible && !minimized && !reduced && !saver;
}

/// <summary>Admit at most one update per distinct composition frame. Carry the fractional
/// part of a period so a 60 Hz cap on a 165 Hz display does not become a 55 Hz cap.</summary>
public sealed class WelcomeFrameCadence
{
    private long? previous;
    private long phase;
    private int rate;
    public void Reset()=>previous=null;
    public bool Admit(TimeSpan timestamp,int targetHz)
    {
        long now=timestamp.Ticks;
        if(previous==now)return false;
        int hz=Math.Clamp(targetHz,10,1000);
        if(previous is not long last||now<last||rate!=hz)
        {
            // Centre the first deadline between frames so sub-millisecond rounding at
            // the native refresh rate doesn't drop an otherwise on-time frame.
            previous=now;rate=hz;phase=TimeSpan.TicksPerSecond/2;
            return true;
        }
        previous=now;
        phase+=Math.Min(now-last,TimeSpan.TicksPerSecond)*hz;
        if(phase<TimeSpan.TicksPerSecond)return false;
        phase%=TimeSpan.TicksPerSecond; // discard missed frames, never queue catch-up work
        return true;
    }
}

public sealed class WelcomeMotionClock
{
    public WelcomeMotionClock(int? seed=null) => DriftSeed = seed ?? Random.Shared.Next(int.MaxValue);
    public int DriftSeed { get; }
    public double Time { get; private set; }
    public double Travel { get; private set; }
    public double LightTime { get; private set; }
    public double Advance(double elapsed)
    {
        double dt = Math.Clamp(elapsed, 0, .07);
        Time += dt; Travel += dt * WelcomeMotionMath.GridSpeed * .0011; LightTime += dt * WelcomeMotionMath.FlickerSpeed / 100;
        return dt;
    }
}

/// <summary>Best-effort monitor mode snapshot. Queries only on invalidation or monitor change, never per frame.</summary>
public sealed class WelcomeMonitorRate
{
    private nint monitor;
    private bool initialized;
    public int? ReportedHz { get; private set; }
    public bool Update(nint current,Func<nint,int?> read,bool force=false)
    {
        if(initialized&&!force&&current==monitor)return false;
        monitor=current;initialized=true;
        ReportedHz=current==0?null:read(current);
        return true;
    }
    public int Effective(int manualCap)=>WelcomeMotionMath.EffectiveFrameRate(ReportedHz,manualCap);
}