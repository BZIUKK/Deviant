using System.Numerics;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Export.Models;

JointExpressionChecks.Run();
ForwardedOpacityChecks.Run();

// Synthetic export fixtures. No archive, GPU, filesystem cache or native atlas generator needed.
Vector2[] uv = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];
Vector4[] colors = [new(1, 0, 0, 1), new(0, 1, 0, 0), new(0, 0, 1, .5f), new(1, 1, 1, .25f)];
var mesh = new MeshPrimitive("quad", PrimitiveTopology.Triangles,
    [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One], [0, 1, 2, 2, 3, 1], IndexElementFormat.UInt16, [],
    TextureCoordinates: [uv], Colors: colors);
var vertexColor = new MaterialExpression(MaterialExpressionOperation.Input, MaterialValueType.Vector4, [], Input: MaterialInput.VertexColor);
var opacity = new MaterialExpression(MaterialExpressionOperation.Swizzle, MaterialValueType.Scalar, [vertexColor], Components: "w");
var cutout = new MaterialAsset(new("fixture", 1), new("fixture", "revision"), "test", [], [], [])
{
    SurfaceGraph = new(vertexColor, opacity, new(MaterialExpressionOperation.Constant, MaterialValueType.Scalar, [], [.3f]),
        [MaterialInput.VertexColor], [], [])
};
var coordinate = new MaterialExpression(MaterialExpressionOperation.Input, MaterialValueType.Vector2, [], Input: MaterialInput.Uv0);
var color = new MaterialExpression(MaterialExpressionOperation.Construct, MaterialValueType.Vector3,
    [coordinate, new(MaterialExpressionOperation.Constant, MaterialValueType.Scalar, [], [.5f])]);
var gradient = cutout with { SurfaceGraph = new(color, null, null, [MaterialInput.Uv0], [], []) };
var textures = new Dictionary<int, MaterialBakeTexture>();

Compare("interpolated cutout", mesh, cutout, 1025, 1027);
Compare("UV gradient", mesh, gradient, 1025, 1027);
Compare("corner atlas", mesh, cutout, 513, 515, [uv[0], uv[1], uv[2], uv[2], uv[3], uv[1]]);
Compare("repeated source triangle", mesh with { Indices = [0, 1, 2, 0, 1, 2] }, cutout, 512, 512);
Compare("conflicting UVs", mesh with { TextureCoordinates = [new Vector2[] { uv[0], uv[1], uv[2], new(.15f, .15f) }] },
    cutout, 1025, 1027, conflict: true);
Compare("small map", mesh, gradient, 31, 57);

using var cancellation = new CancellationTokenSource();
try
{
    Run(mesh, gradient, 1025, 1027, null, false, cancellation);
    throw new InvalidOperationException("A cancelled map was returned.");
}
catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token)
{
    Console.WriteLine("Cancellation released all reservations.");
}

void Compare(string name, MeshPrimitive source, MaterialAsset material, int width, int height,
    Vector2[]? corners = null, bool conflict = false)
{
    string baseline = Run(source, material, width, height, corners, true);
    if (baseline.StartsWith("Overlapping UVs", StringComparison.Ordinal) != conflict)
        throw new InvalidOperationException($"Unexpected result for {name}: {baseline}");
    for (int attempt = 0; attempt < 3; attempt++)
        if (Run(source, material, width, height, corners, false) != baseline)
            throw new InvalidOperationException($"Different pixels or overlap location for {name}.");
    Console.WriteLine($"{name} matched across all runs.");
}

string Run(MeshPrimitive source, MaterialAsset material, int width, int height, Vector2[]? corners,
    bool denyWorkers, CancellationTokenSource? stop = null)
{
    long reserved = 0;
    bool requestedWorkers = false;
    IDisposable Reserve(long bytes, string category)
    {
        if (category == "material raster workers")
        {
            requestedWorkers = true;
            if (denyWorkers) throw new ArchiveException("AssetMemoryLimit", "Worker reservation declined by test.");
            stop?.Cancel();
        }
        else if (Environment.ProcessorCount == 1) stop?.Cancel();
        Interlocked.Add(ref reserved, bytes);
        return new Reservation(() => Interlocked.Add(ref reserved, -bytes));
    }
    try
    {
        var result = MaterialSurfaceMapBaker.Bake(material, source, textures, width, height, Reserve,
            stop?.Token ?? default, corners is null ? 0 : 1, corners);
        if (Environment.ProcessorCount > 1 && width > 1000 && !requestedWorkers)
            throw new InvalidOperationException("Large bake did not request worker memory.");
        return result.Document.ContentSha256;
    }
    catch (MaterialBakeAtlasRequiredException error) { return error.Message; }
    finally
    {
        if (reserved != 0) throw new InvalidOperationException($"Leaked {reserved} bytes.");
    }
}

sealed class Reservation(Action release) : IDisposable
{
    public void Dispose() => release();
}
