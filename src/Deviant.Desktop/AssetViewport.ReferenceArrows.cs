using System.Windows;
using System.Windows.Media.Media3D;
using Deviant.Formats.Scenes;
using HelixToolkit.Wpf.SharpDX;

namespace Deviant.Desktop;

public partial class AssetViewport
{
    private IReadOnlyList<SceneReferenceArrow> referenceArrows=[];
    private Matrix3D? previousReferenceProjection;
    private Size previousReferenceSize;

    internal void SetReferenceArrows(IReadOnlyList<SceneReferenceArrow> edges)
    {
        Dispatcher.VerifyAccess();
        referenceArrows=edges.Take(SceneComponentSpatialProjection.MaximumArrows).ToArray();
        previousReferenceProjection=null;
        if(referenceArrows.Count==0){ClearReferenceArrows();return;}
        ReferenceArrowLayer.Visibility=Visibility.Visible;
        RefreshReferenceArrowProjection();
    }

    internal void ClearReferenceArrows()
    {
        referenceArrows=[];previousReferenceProjection=null;
        if(ReferenceArrowLayer is null)return;
        ReferenceArrowLayer.Clear();ReferenceArrowLayer.Visibility=Visibility.Collapsed;
    }

    private void RefreshReferenceArrowProjection()
    {
        if(referenceArrows.Count==0||disposed||!RenderView.IsVisible)return;
        var size=new Size(RenderView.ActualWidth,RenderView.ActualHeight);
        if(size.Width<=0||size.Height<=0||RenderView.Camera is not {} camera)return;
        Matrix3D projection;
        try{projection=CameraExtensions.GetViewProjectionMatrix3D(camera,size.Width/size.Height);}
        catch(ArgumentException){ReferenceArrowLayer.Clear();previousReferenceProjection=null;return;}
        catch(InvalidOperationException){ReferenceArrowLayer.Clear();previousReferenceProjection=null;return;}
        if(previousReferenceProjection==projection&&previousReferenceSize==size)return;
        previousReferenceProjection=projection;previousReferenceSize=size;
        ReferenceArrowLayer.Update(referenceArrows,projection,size);
    }
}