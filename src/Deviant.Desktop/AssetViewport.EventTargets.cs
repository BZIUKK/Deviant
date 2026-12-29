using System.Windows;
using System.Windows.Media.Media3D;
using Deviant.Browser;
using HelixToolkit.Wpf.SharpDX;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    private IReadOnlyList<StoredEventTargetOrigin> eventTargetOrigins = [];
    private RenderAssetSnapshot? eventTargetSource;
    private Matrix3D? previousEventTargetProjection;
    private Size previousEventTargetSize;

    internal bool SetEventTargetOrigins(RenderAssetSnapshot source, IReadOnlyList<StoredEventTargetOrigin> markers)
    {
        Dispatcher.VerifyAccess();
        ClearEventTargetOrigins();
        if (disposed || renderException is not null || !ReferenceEquals(snapshot, source) ||
            service is null || materialDeviceGeneration != service.DeviceGeneration || source.IncompletePreviewReason is not null) return false;
        eventTargetSource=source;
        eventTargetOrigins=markers.Take(SceneEventTargetOverlay.MaximumMarkers).ToArray();
        RefreshEventTargetProjection();
        return true;
    }

    internal void ClearEventTargetOrigins()
    {
        eventTargetSource=null; eventTargetOrigins=[]; previousEventTargetProjection=null;
        if (EventTargetLayer is null) return;
        EventTargetLayer.Clear(); EventTargetLayer.Visibility=Visibility.Collapsed;
    }

    private void RefreshEventTargetProjection()
    {
        if (eventTargetOrigins.Count==0) return;
        if (disposed || renderException is not null || service is null || materialDeviceGeneration!=service.DeviceGeneration ||
            !ReferenceEquals(snapshot,eventTargetSource)) { ClearEventTargetOrigins(); return; }
        if (!RenderView.IsVisible) { EventTargetLayer.Clear(); EventTargetLayer.Visibility=Visibility.Collapsed; previousEventTargetProjection=null; return; }
        var size=new Size(RenderView.ActualWidth,RenderView.ActualHeight);
        if (size.Width<=0 || size.Height<=0 || RenderView.Camera is not {} camera)
        { EventTargetLayer.Clear(); EventTargetLayer.Visibility=Visibility.Collapsed; previousEventTargetProjection=null; return; }
        Matrix3D projection;
        try { projection=CameraExtensions.GetViewProjectionMatrix3D(camera,size.Width/size.Height); }
        catch (ArgumentException) { EventTargetLayer.Clear(); previousEventTargetProjection=null; return; }
        catch (InvalidOperationException) { EventTargetLayer.Clear(); previousEventTargetProjection=null; return; }
        if (previousEventTargetProjection==projection && previousEventTargetSize==size) return;
        previousEventTargetProjection=projection; previousEventTargetSize=size;
        EventTargetLayer.Visibility=Visibility.Visible;
        EventTargetLayer.Update(eventTargetOrigins,projection,size);
    }
}