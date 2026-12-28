using System.Numerics;

namespace Deviant.Export.Models;

/// <summary>Shared FBX XYZ rotation branch selection. The sampler and the writer must
/// evaluate the same piecewise-linear Euler path, including crossings of ±90° pitch.</summary>
public static class FbxEulerContinuity
{
    public static Vector3 ToCanonicalXyz(Quaternion rotation)
    {
        var m = Matrix4x4.CreateFromQuaternion(rotation);
        // atan2 avoids asin precision loss close to an actual gimbal crossing.
        var horizontal = MathF.Sqrt(m.M11*m.M11 + m.M12*m.M12);
        var y = MathF.Atan2(-m.M13, horizontal);
        float x,z;
        if(horizontal>1e-6f)
        { x=MathF.Atan2(m.M23,m.M33);z=MathF.Atan2(m.M12,m.M11); }
        else { x=0;z=MathF.Atan2(-m.M21,m.M22); }
        return new Vector3(x,y,z)*(180f/MathF.PI);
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
