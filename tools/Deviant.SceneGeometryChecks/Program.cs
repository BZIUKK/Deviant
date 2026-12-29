using System.IO;
using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Desktop;
using Deviant.Formats.Models;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source = new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml") });
        int checks = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            Console.WriteLine("PASS " + name); checks++;
        }
        var identity = new ResourceIdentity(new string('a', 64), 1, "dc-object/0/2130/1");
        var source = new DecodedExtent(identity, 0, 64);
        var material = new ResourceReference(IdentifierNamespace.Native, "2", identity, 2133);
        var bounds = new NativeMeshBounds(new float[12], Vector4.Zero, source);
        var part = new NativeMeshPart(0, 0, 0, 0, 0, 3, 0, 0, 3, 0, [],
            material, 0, source, 0, bounds, source);
        var metadata = new NativeMeshDataDocument(identity, 1, source,
            [new NativeVertexBuffer(3, 0, [new(0x00020001, source), new(0x04050000, source)],
                [new(4, null), new(12, null), new(0, null), new(0, null)])],
            [3], [new(0, 0, [part], 0, 0, bounds)], 0, [], null, 0, "fixture", 0, null, 0, 0, 0, source, 0, []);
        var data = new byte[64];
        BitConverter.GetBytes((ushort)1).CopyTo(data, 2);
        BitConverter.GetBytes((ushort)2).CopyTo(data, 4);
        BitConverter.GetBytes(1f).CopyTo(data, 40);
        BitConverter.GetBytes(1f).CopyTo(data, 56);
        var decoder = new NativeMeshGeometryDecoder();
        var geometry = decoder.Decode(metadata, data, 0);
        Check(GeometryValidator.Validate(geometry).IsValid, "finite native triangle");
        void Reject(byte[] bytes, byte semantic, string name)
        {
            try { decoder.Decode(metadata, bytes, 0); }
            catch (InvalidDataException e) when (e.Message == NativeMeshNonFiniteVertex.Code &&
                e.Data[typeof(NativeMeshNonFiniteVertex)] is NativeMeshNonFiniteVertex detail &&
                detail.Semantic == semantic && detail.GroupIndex == 0 && detail.PartIndex == 0 && detail.Vertex == 0)
            { Check(true, name); return; }
            throw new InvalidOperationException(name);
        }
        var invalidUv = (byte[])data.Clone(); BitConverter.GetBytes((ushort)0x7c00).CopyTo(invalidUv, 16);
        Reject(invalidUv, 4, "strict nonfinite UV refusal");
        var invalidPosition = (byte[])data.Clone(); BitConverter.GetBytes(float.PositiveInfinity).CopyTo(invalidPosition, 28);
        Reject(invalidPosition, 0, "strict required position refusal");
        var invalidIndex = (byte[])data.Clone(); BitConverter.GetBytes((ushort)3).CopyTo(invalidIndex, 4);
        try { decoder.Decode(metadata, invalidIndex, 0); throw new InvalidOperationException("bad index accepted"); }
        catch (InvalidDataException e) when (e.Message == "NativeMeshIndexOutOfRange" && e.Data[typeof(NativeMeshNonFiniteVertex)] is null)
        { Check(true, "unrelated invalid index not classified as skippable vertex"); }
        var mesh = new RenderMesh(identity, 0, geometry);
        var valid = new RenderOccurrence("valid", identity, identity, "Valid", mesh.Key, Matrix4x4.Identity,
            new(Vector3.Zero, Vector3.One), [identity]);
        var skipped = identity with { Ordinal = 2 };
        var issue = new RenderIssue(skipped, NativeMeshNonFiniteVertex.Code, "Skipped mesh group: group=0, part=0, vertex=0, semantic=4")
        { SkippedGeometryKey = skipped.Key + "/group/0" };
        var budget = new AssetMemoryBudget();
        using var snapshot = new RenderAssetSnapshot(new(identity.IndexContentId, "fixture"),
            new Dictionary<string, RenderMesh> { [mesh.Key] = mesh }, [valid],
            new Dictionary<ResourceIdentity, RenderMaterial>(), new(Vector3.Zero, Vector3.One),
            [issue], [], new(2, 2, 0, 1, 1, 1), [], budget);
        Check(snapshot.HasSkippedGeometry, "partial snapshot identity");
        try { PreparedSceneCodec.WriteAsync(new MemoryStream(), "fixture", snapshot).GetAwaiter().GetResult(); throw new InvalidOperationException("partial cache accepted"); }
        catch (InvalidDataException e) when (e.Message == "The scene has skipped invalid geometry.")
        { Check(true, "partial scene cache refusal"); }
        var view = new SceneView();
        var type = typeof(SceneView);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        type.GetField("renderSnapshot", flags)!.SetValue(view, snapshot);
        type.GetMethod("UpdateRenderedCount", flags)!.Invoke(view, null);
        var status = (TextBlock)view.FindName("RenderStatus")!;
        Check(status.Text.Contains("1 invalid mesh groups skipped", StringComparison.Ordinal), "real hidden scene status warning");
        Check((string?)type.GetMethod("SettledActivityStage", flags)!.Invoke(view, null) == "Geometry incomplete",
            "real hidden scene terminal status");
        var selector = type.GetMethod("ResolveGeometryExportChoices", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] arguments = [snapshot, new[] { new RenderMeshSelection("valid") }, false, false, true, (Func<string,bool>)(_ => true)];
        var selection = (RenderMeshSelection[])selector.Invoke(null, arguments)!;
        var projected = SceneFbxProjection.Build(snapshot, new(selection));
        Check(projected.Geometry.Primitives.Count == 1 && GeometryValidator.Validate(projected.Geometry).IsValid,
            "valid selected geometry remains eligible for FBX export");
        arguments[3] = true;
        try { selector.Invoke(null, arguments); throw new InvalidOperationException("partial all-regions export accepted"); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException inner &&
            inner.Message.Contains("skipped invalid geometry", StringComparison.Ordinal))
        { Check(true, "explicit full scene export refusal"); }
        type.GetField("renderSnapshot", flags)!.SetValue(view, null);
        app.Shutdown();
        Console.WriteLine($"{checks} checks passed");
        return 0;
    }
}
