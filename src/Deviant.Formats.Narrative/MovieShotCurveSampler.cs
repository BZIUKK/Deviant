namespace Deviant.Formats.Narrative;

/// <summary>Mathematical raw-time cubic on the qualified monotone time-control subset only.
/// Not a native bit-for-bit evaluator, physical clock or scene transform.</summary>
public sealed class MovieShotCurveSampler
{
    public const int MaximumKeys = 10000;
    private readonly MovieCurveKey[] keys;
    private MovieShotCurveSampler(MovieCurveKey[] keys) => this.keys=keys;
    public double Start => keys[0].PositionTime;
    public double End => keys[^1].PositionTime;
    public static MovieShotCurveSampler? Create(MovieShotCurve curve,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(curve.PresentRaw!=1||curve.Keys.Count is <1 or >MaximumKeys)return null;
        var keys=new MovieCurveKey[curve.Keys.Count];
        for(int i=0;i<keys.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var k=curve.Keys[i];
            if(!float.IsFinite(k.PositionTime)||!float.IsFinite(k.PositionValue)||!float.IsFinite(k.TanInTime)||
               !float.IsFinite(k.TanInValue)||!float.IsFinite(k.TanOutTime)||!float.IsFinite(k.TanOutValue))return null;
            keys[i]=k;
            if(i==0)continue;
            var a=keys[i-1];double t0=a.PositionTime,t1=k.PositionTime;
            if(t1<=t0||t0+a.TanOutTime<t0||t1+k.TanInTime>t1||t0+a.TanOutTime>t1+k.TanInTime)return null;
        }
        return new(keys);
    }
    public double Sample(double time,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!double.IsFinite(time))throw new ArgumentOutOfRangeException(nameof(time));
        if(time<=Start)return keys[0].PositionValue;
        if(time>=End)return keys[^1].PositionValue;
        int lo=0,hi=keys.Length-1;
        while(hi-lo>1){int m=lo+(hi-lo)/2;if(keys[m].PositionTime<=time)lo=m;else hi=m;}
        var a=keys[lo];var b=keys[hi];
        if(time==a.PositionTime)return a.PositionValue;
        double t0=a.PositionTime,t1=b.PositionTime,span=t1-t0;
        double x=(time-t0)/span,x1=a.TanOutTime/span,x2=1+b.TanInTime/span;
        double l=0,r=1;
        for(int i=0;i<52;i++)
        {
            double m=(l+r)/2;
            if(Cubic(0,x1,x2,1,m)<x)l=m;else r=m;
        }
        return Cubic(a.PositionValue,(double)a.PositionValue+a.TanOutValue,(double)b.PositionValue+b.TanInValue,b.PositionValue,(l+r)/2);
    }
    private static double Cubic(double a,double b,double c,double d,double t)
    {
        double u=1-t;return u*u*u*a+3*u*u*t*b+3*u*t*t*c+t*t*t*d;
    }
}
