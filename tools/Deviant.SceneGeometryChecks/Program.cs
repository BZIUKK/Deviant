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
        var top = (Button)view.FindName("TopContinueLoad")!;
        var bottom = (Button)view.FindName("BottomContinueLoad")!;
        var topCancel = (Button)view.FindName("TopDeclineLoad")!;
        var bottomCancel = (Button)view.FindName("BottomDeclineLoad")!;
        var overlay = (FrameworkElement)view.FindName("ViewportLoadingOverlay")!;
        var topPanel = (FrameworkElement)view.FindName("LargeLoadDecisionPanel")!;
        var bottomPanel = (FrameworkElement)view.FindName("BottomLoadDecisionPanel")!;
        var confirmMethod = type.GetMethod("ConfirmLargeDataAsync", flags)!;
        void Pump(Task task)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            _ = task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
        type.GetField("renderLoadingActive", flags)!.SetValue(view, true);
        var accept = (Task<bool>)confirmMethod.Invoke(view, ["Continue current progress?", CancellationToken.None, false])!;
        Check(topPanel.Visibility == Visibility.Visible && bottomPanel.Visibility == Visibility.Visible &&
            overlay.IsHitTestVisible && Equals(top.Content, bottom.Content) && top.IsEnabled && bottom.IsEnabled,
            "top and inline continue share visible enabled decision");
        bottom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, bottom));
        Check(!top.IsEnabled && !bottom.IsEnabled && !topCancel.IsEnabled && !bottomCancel.IsEnabled,
            "one click disables both decision surfaces");
        Pump(accept); Check(accept.GetAwaiter().GetResult() &&
            topPanel.Visibility == Visibility.Collapsed && bottomPanel.Visibility == Visibility.Collapsed && !overlay.IsHitTestVisible,
            "inline continue resolves and dismisses both panels");
        var decline = (Task<bool>)confirmMethod.Invoke(view, ["Restart loading?", CancellationToken.None, true])!;
        Check(Equals(top.Content, "Restart loading") && Equals(bottom.Content, "Restart loading"), "nonresumable action honestly labeled restart");
        topCancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, topCancel));
        Pump(decline); Check(!decline.GetAwaiter().GetResult(), "top cancel resolves same decision");
        using var cancelled = new CancellationTokenSource();
        var aborted = (Task<bool>)confirmMethod.Invoke(view, ["Continue?", cancelled.Token, false])!;
        cancelled.Cancel(); Pump(aborted);
        Check(aborted.IsCanceled && topPanel.Visibility == Visibility.Collapsed && bottomPanel.Visibility == Visibility.Collapsed,
            "cancellation dismisses both decisions");
        type.GetField("renderLoadingActive", flags)!.SetValue(view, false);
        var hardError = new Deviant.Core.ArchiveException("AssetMemoryLimit", "fixture hard cap");
        hardError.Data["MemoryAdmission"] = new AssetMemoryAdmission("fixture", 1, 2L*1024*1024*1024,
            2L*1024*1024*1024, new Dictionary<string,long>());
        var mayRestart = type.GetMethod("CanRestartWithLargerLimit", BindingFlags.NonPublic | BindingFlags.Static)!;
        Check(!(bool)mayRestart.Invoke(null, [hardError])!, "hard 2GiB cap does not prompt for impossible restart");
        using var provisional = new RenderAssetSnapshot(snapshot.Revision, snapshot.Meshes, snapshot.Occurrences, snapshot.Materials,
            snapshot.Region, [], snapshot.Hierarchy, snapshot.Coverage, snapshot.SourceExtents, budget)
        { IncompletePreviewReason = "Asset memory limit reached (2048 MiB). Preview incomplete" };
        type.GetField("renderSnapshot", flags)!.SetValue(view, provisional);
        type.GetMethod("UpdateRenderedCount", flags)!.Invoke(view, null);
        Check(status.Text.Contains("Preview incomplete", StringComparison.Ordinal) &&
            (string?)type.GetMethod("SettledActivityStage", flags)!.Invoke(view, null) == "Asset memory limit reached",
            "memory-limited provisional preview distinct from invalid mesh skips");
        arguments[0] = provisional; arguments[3] = false;
        try { selector.Invoke(null, arguments); throw new InvalidOperationException("unverified preview export accepted"); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException inner &&
            inner.Message.Contains("provisional scene preview", StringComparison.Ordinal))
        { Check(true, "hard-limit preview is not exportable"); }
        var verificationPolicy = typeof(SceneRenderSession).GetMethod("SceneVerificationLimitCode",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        string? Verification(SceneRenderScope scope, long bytes, int count, bool approved) =>
            (string?)verificationPolicy.Invoke(null, [scope, bytes, count, approved]);
        const long gib = 1024L * 1024 * 1024;
        Check(Verification(SceneRenderScope.Scene, 2 * gib, 4096, false) is null,
            "ordinary verification at both exact limits needs no approval");
        Check(Verification(SceneRenderScope.Scene, 2 * gib + 1, 4096, false) == "SceneVerificationLimit" &&
            Verification(SceneRenderScope.Scene, 2 * gib, 4097, false) == "SceneVerificationLimit",
            "ordinary verification +1 is resumable");
        Check(Verification(SceneRenderScope.Scene, 4 * gib, 65536, false) == "SceneVerificationLimit" &&
            Verification(SceneRenderScope.Scene, 4 * gib, 65536, true) is null,
            "absolute exact ceiling is eligible after approval");
        Check(Verification(SceneRenderScope.Scene, 4 * gib + 1, 4096, false) == "SceneVerificationHardLimit" &&
            Verification(SceneRenderScope.Scene, 2 * gib, 65537, false) == "SceneVerificationHardLimit",
            "absolute verification +1 refuses before approval");
        Check(Verification(SceneRenderScope.Scene, 4 * gib + 1, 4096, true) == "SceneVerificationHardLimit" &&
            Verification(SceneRenderScope.Scene, 2 * gib, 65537, true) == "SceneVerificationHardLimit",
            "approval cannot weaken absolute verification ceiling");
        Check(Verification(SceneRenderScope.Region, 256L * 1024 * 1024, 4096, false) is null &&
            Verification(SceneRenderScope.Region, 256L * 1024 * 1024 + 1, 4096, false) == "SceneVerificationLimit",
            "region verification preserves its separate ordinary byte limit");
        var retryPolicy = type.GetMethod("IsLargeWorkloadLimit", BindingFlags.NonPublic | BindingFlags.Static)!;
        Check((bool)retryPolicy.Invoke(null, ["SceneVerificationLimit"])! &&
            !(bool)retryPolicy.Invoke(null, ["SceneVerificationHardLimit"])!,
            "absolute verification refusal is not a restart or Continue path");
        var graphPolicy = typeof(SceneRenderSession).GetMethod("SceneGraphLimitCode", BindingFlags.NonPublic | BindingFlags.Static)!;
        const long mib = 1048576L;
        string? Graph(long bytes, long retained, long scratch, long limit, bool approved) =>
            (string?)graphPolicy.Invoke(null, [bytes, retained, scratch, limit, approved]);
        Check(Graph(1, 64*mib-1, 0, 64*mib, false) is null &&
            Graph(1, 64*mib, 0, 64*mib, false) == "SceneGraphLimit",
            "ordinary graph parsing threshold exact boundary is resumable");
        Check(Graph(1, 511*mib, mib-1, 64*mib, true) is null &&
            Graph(1, 511*mib, mib, 64*mib, false) == "SceneGraphHardLimit" &&
            Graph(1, 511*mib, mib, 64*mib, true) == "SceneGraphHardLimit",
            "hard graph limit accounts for retained plus scratch and cannot be approved away");
        var catalogPolicy = typeof(SceneRenderSession).GetMethod("SceneCatalogLimitCode", BindingFlags.NonPublic | BindingFlags.Static)!;
        string? Catalog(int count, bool approved) => (string?)catalogPolicy.Invoke(null, [count, approved]);
        Check(Catalog(4096, false) is null && Catalog(4097, false) == "SceneInstanceLimit" &&
            Catalog(65536, true) is null, "ordinary catalog limit is resumable through exact absolute ceiling");
        Check(Catalog(65537, false) == "SceneInstanceHardLimit" && Catalog(65537, true) == "SceneInstanceHardLimit",
            "hard catalog count refuses before and after approval");
        foreach (var code in new[] { "SceneGraphHardLimit", "SceneInstanceHardLimit", "SceneVerificationHardLimit" })
        {
            Check(!(bool)retryPolicy.Invoke(null, [code])!, "hard code excluded from restart workload: " + code);
            Check(!(bool)mayRestart.Invoke(null, [new Deviant.Core.ArchiveException(code, "fixture hard limit")])!,
                "hard exception cannot restart: " + code);
        }
        foreach (var code in new[] { "SceneGraphLimit", "SceneInstanceLimit" })
            Check((bool)retryPolicy.Invoke(null, [code])! && (bool)mayRestart.Invoke(null,
                [new Deviant.Core.ArchiveException(code, "fixture ordinary limit")])!, "ordinary limit eligible for restart " + code);
        var ordinaryError = new Deviant.Core.ArchiveException("AssetMemoryLimit", "fixture ordinary shared budget");
        ordinaryError.Data["MemoryAdmission"] = new AssetMemoryAdmission("fixture", 1, 512*mib, 512*mib, new Dictionary<string,long>());
        Check((bool)mayRestart.Invoke(null, [ordinaryError])!, "ordinary shared asset limit eligible for continuation or restart");
        var graphMemoryType = typeof(SceneRenderSession).GetNestedType("SceneGraphMemory", BindingFlags.NonPublic)!;
        using var graphMemory = (IDisposable)Activator.CreateInstance(graphMemoryType, new object?[]
            { new AssetMemoryBudget(2*gib), 512*mib, null })!;
        try
        {
            graphMemoryType.GetMethod("Grow")!.Invoke(graphMemory, [512*mib+1]);
            throw new InvalidOperationException("hard graph cap accepted");
        }
        catch (TargetInvocationException e) when (e.InnerException is Deviant.Core.ArchiveException graphError && graphError.Code == "SceneGraphHardLimit")
        {
            Check(graphError.Message.Contains("512 MiB") && graphError.Message.Contains($"{2048:N0} MiB") &&
                graphError.Message.Contains("separate from the shared asset memory budget"), "hard graph guidance distinguishes parsing cap and shared 2GiB budget");
        }
        type.GetField("renderSnapshot", flags)!.SetValue(view, null);
        app.Shutdown();
        Console.WriteLine($"{checks} checks passed");
        return 0;
    }
}
