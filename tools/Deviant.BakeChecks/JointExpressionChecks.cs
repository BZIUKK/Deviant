using System.Numerics;
using Deviant.Assets;
using Deviant.Formats.Shaders;

internal static class JointExpressionChecks
{
    internal static void Run()
    {
        var extent = new DecodedExtent(new("fixture", 0), 0, 4);
        Vector3[] positions = [new(2, 4, 7), new(3, 4, 7), new(2, 6, 7), new(0, 4, 7)];
        void Check(string expression, float? expected)
        {
            var record = new NativeMaterialArrayConstant("test", expression, 0, 0, 4, [1, 0, 2, 3],
                extent, extent, extent, extent, extent, extent, extent);
            var ok = NativeMaterialInstanceExpression.TryEvaluate(record, positions, out var value, out var error);
            if (ok != expected.HasValue || (ok && Math.Abs(value - expected!.Value) > 0.00001f))
                throw new InvalidDataException($"Unexpected result for {expression}: {value} {error}");
        }
        Check("pow(remap(angleInDegrees(0,1,2),120,60),2)", .25f);
        Check("remap(angleInDegrees(0,1,3),0,120)", 1);
        Check("remap(angleInDegrees(0,1,0),120,60)", 1);
        Check("remap(angleInDegrees(0,1,1),0,180)", .5f);
        Check("angleInRadians(0,1,2)/4", MathF.PI/8);
        Check("remap(12,8,10)/2", .5f);
        Check("remap(3,8,10)+0.25", .25f);
        Check("remap(10,10,10)", null);
        Check("pow(-1,0.5)", null);
        Check("angleInDegrees(0,4,2)", null);
        Check("angleInDegrees(0,1.5,2)", null);
        Check("angleInDegrees(0,1)", null);
        Check("dotProduct(0,1,2)", 0);
        Check("dist(0,1)/200", .5f);
        Console.WriteLine("Joint angle, remap, power and invalid expression checks passed.");
    }
}
