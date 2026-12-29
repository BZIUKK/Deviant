using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HelixToolkit.SharpDX;
using HelixToolkit.Wpf.SharpDX;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    private DPFCanvas? presentationCanvas;
    private IRenderHost? deferredHost;
    private DispatcherOperation? resumePresentation;

    private void StartPresentationChecks()
    {
        // Parent Loaded precedes the canvas starting its composition loop.
        CompositionTarget.Rendering -= CheckPresentation;
        if (!disposed) CompositionTarget.Rendering += CheckPresentation;
    }

    private void StopPresentationChecks()
    {
        CompositionTarget.Rendering -= CheckPresentation;
        resumePresentation?.Abort();
        ResumePresentation();
        presentationCanvas = null;
    }

    private void CheckPresentation(object? sender, EventArgs args)
    {
        RefreshReferenceArrowProjection(); RefreshEventTargetProjection();
        if (disposed || !RenderView.IsVisible ||
            RenderView.RenderHost is not { IsRendering: true } host || deferredHost is not null) return;

        // Integrate on the same composition turn as the draw. Subscribing a
        // separate handler on key-down runs it after the canvas presents.
        if (flyRendering) FlyTick(sender, args);
        if (RenderView.EnableSwapChainRendering) return;
        if (!ReferenceEquals(presentationCanvas?.RenderHost, host))
            presentationCanvas = FindCanvas(RenderView);
        if (presentationCanvas?.Source is not D3DImage image || !image.IsFrontBufferAvailable) return;

        // Helix locks the shared image synchronously at the end of a draw.
        // When WPF is still copying it, keep the pending render invalidation
        // for the next composition tick instead of blocking dispatcher input.
        bool available = image.TryLock(new Duration(TimeSpan.Zero));
        // D3DImage increments its lock count even on a timed-out TryLock.
        image.Unlock();
        if (available) return;

        deferredHost = host;
        host.IsRendering = false;
        resumePresentation = Dispatcher.BeginInvoke(DispatcherPriority.Render, ResumePresentation);
    }

    private void ResumePresentation()
    {
        if (deferredHost is { } host && ReferenceEquals(host, RenderView.RenderHost) && RenderView.IsVisible)
            host.IsRendering = true;
        deferredHost = null;
        resumePresentation = null;
    }

    private static DPFCanvas? FindCanvas(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is DPFCanvas canvas) return canvas;
            if (FindCanvas(child) is { } nested) return nested;
        }
        return null;
    }
}
