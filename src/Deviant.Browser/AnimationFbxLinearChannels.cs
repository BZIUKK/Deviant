using System.Numerics;

namespace Deviant.Browser;

/// <summary>Error of a linear FBX translation/scale curve whose serialized key endpoints
/// are floats. Retain those exact endpoints; evaluate the line and distance in double,
/// and independently account for one final float rounding (not intermediate float Lerp).
/// This qualifies the stored curve, not a guarantee against arbitrary importer arithmetic.</summary>
public static class AnimationFbxLinearChannels
{
    public static (double Exact,double Rounded) Measure(Vector3 first,Vector3 last,Vector3 source,double fraction)
    {
        double x=first.X+(last.X-(double)first.X)*fraction;
        double y=first.Y+(last.Y-(double)first.Y)*fraction;
        double z=first.Z+(last.Z-(double)first.Z)*fraction;
        double dx=x-source.X,dy=y-source.Y,dz=z-source.Z;
        double rx=(double)(float)x-source.X,ry=(double)(float)y-source.Y,rz=(double)(float)z-source.Z;
        return(Math.Sqrt(dx*dx+dy*dy+dz*dz),Math.Sqrt(rx*rx+ry*ry+rz*rz));
    }
}
