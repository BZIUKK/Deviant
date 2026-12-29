using System.Numerics;

namespace Deviant.Export.Models;

/// <summary>Shared FBX XYZ rotation branch selection. The sampler and the writer must
/// evaluate the same piecewise-linear Euler path, including crossings of ±90° pitch.</summary>
public static class FbxEulerContinuity
{
    public static Vector3 ToCanonicalXyz(Quaternion rotation)
    {
        // A float matrix loses roll/yaw precision close to a pitch singularity.
        // Calculate the normalized matrix entries in double precision.
        double x=rotation.X,y=rotation.Y,z=rotation.Z,w=rotation.W;
        double norm=x*x+y*y+z*z+w*w;
        double m11=1-2*(y*y+z*z)/norm, m12=2*(x*y+z*w)/norm, m13=2*(x*z-y*w)/norm;
        double m21=2*(x*y-z*w)/norm, m22=1-2*(x*x+z*z)/norm;
        double m23=2*(y*z+x*w)/norm, m33=1-2*(x*x+y*y)/norm;
        double horizontal=Math.Sqrt(m11*m11+m12*m12);
        double pitch=Math.Atan2(-m13,horizontal);
        double roll,yaw;
        if(horizontal>1e-12)
        { roll=Math.Atan2(m23,m33);yaw=Math.Atan2(m12,m11); }
        else { roll=0;yaw=Math.Atan2(-m21,m22); }
        const double degrees=180/Math.PI;
        return new((float)(roll*degrees),(float)(pitch*degrees),(float)(yaw*degrees));
    }
    // The writer retains float keys, but interpolation occurs between their exact
    // stored channel values. Avoid float accumulation across many complete turns.
    public static Quaternion InterpolateRotation(Vector3 first,Vector3 last,double fraction)
    {
        double x=(first.X+(last.X-(double)first.X)*fraction)*Math.PI/360;
        double y=(first.Y+(last.Y-(double)first.Y)*fraction)*Math.PI/360;
        double z=(first.Z+(last.Z-(double)first.Z)*fraction)*Math.PI/360;
        double sx=Math.Sin(x),cx=Math.Cos(x),sy=Math.Sin(y),cy=Math.Cos(y),sz=Math.Sin(z),cz=Math.Cos(z);
        return new((float)(sx*cy*cz-cx*sy*sz),(float)(cx*sy*cz+sx*cy*sz),
            (float)(cx*cy*sz-sx*sy*cz),(float)(cx*cy*cz+sx*sy*sz));
    }
    public static Vector3 NearestEquivalent(Vector3 canonical,Vector3 previous)
    {
        // Both XYZ representations describe exactly the same rotation:
        // (x,y,z) and (x+180,180-y,z+180), modulo complete turns.
        var first=Unwrap(canonical,previous);
        var second=Unwrap(new(canonical.X+180f,180f-canonical.Y,canonical.Z+180f),previous);
        return Vector3.DistanceSquared(previous,second)<Vector3.DistanceSquared(previous,first)?second:first;
    }
    private static Vector3 Unwrap(Vector3 value,Vector3 previous)=>new(
        Unwrap(value.X,previous.X),Unwrap(value.Y,previous.Y),Unwrap(value.Z,previous.Z));
    private static float Unwrap(float value,float previous)
    {
        var result=value+360d*Math.Round((previous-(double)value)/360d);
        if(!double.IsFinite(result)||result>float.MaxValue||result<float.MinValue)
            throw new InvalidDataException("AnimationValueInvalid");
        return (float)result;
    }
    public static Quaternion ToRotation(Vector3 degrees)
    {
        var radians=degrees*(MathF.PI/180f);
        return Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateRotationX(radians.X)*
            Matrix4x4.CreateRotationY(radians.Y)*Matrix4x4.CreateRotationZ(radians.Z));
    }
    public static double RotationError(Quaternion a,Quaternion b)
    {
        double dot=(double)a.X*b.X+(double)a.Y*b.Y+(double)a.Z*b.Z+(double)a.W*b.W;
        double aa=(double)a.X*a.X+(double)a.Y*a.Y+(double)a.Z*a.Z+(double)a.W*a.W;
        double bb=(double)b.X*b.X+(double)b.Y*b.Y+(double)b.Z*b.Z+(double)b.W*b.W;
        return 2*Math.Acos(Math.Clamp(Math.Abs(dot)/Math.Sqrt(aa*bb),0,1));
    }
}
