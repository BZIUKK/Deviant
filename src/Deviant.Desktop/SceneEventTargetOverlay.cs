using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Deviant.Assets;

namespace Deviant.Desktop;

public sealed record StoredEventTargetOrigin(ResourceIdentity Node, ResourceIdentity Entity, Vector3 Position, string Label, bool Selected);
public sealed record ProjectedEventTargetOrigin(StoredEventTargetOrigin Source, Point Point);

/// <summary>Diagnostic metadata markers only. No geometry, lines, or inferred event origin.</summary>
public sealed class SceneEventTargetOverlay : FrameworkElement
{
    public const int MaximumMarkers = 16;
    private IReadOnlyList<ProjectedEventTargetOrigin> projected = [];
    public int ProjectedCount => projected.Count;
    public SceneEventTargetOverlay() { IsHitTestVisible = false; ClipToBounds = true; Focusable = false; }
    public void Clear() { projected = []; InvalidateVisual(); }
    public void Update(IReadOnlyList<StoredEventTargetOrigin> markers, Matrix3D projection, Size size)
    { projected = Project(markers, projection, size); InvalidateVisual(); }

    public static IReadOnlyList<ProjectedEventTargetOrigin> Project(IReadOnlyList<StoredEventTargetOrigin> markers, Matrix3D m, Size size)
    {
        if (!double.IsFinite(size.Width) || !double.IsFinite(size.Height) || size.Width <= 0 || size.Height <= 0) return [];
        var output = new List<ProjectedEventTargetOrigin>();
        foreach (var marker in markers.Take(MaximumMarkers))
        {
            var p = marker.Position;
            double x = p.X*m.M11+p.Y*m.M21+p.Z*m.M31+m.OffsetX;
            double y = p.X*m.M12+p.Y*m.M22+p.Z*m.M32+m.OffsetY;
            double z = p.X*m.M13+p.Y*m.M23+p.Z*m.M33+m.OffsetZ;
            double w = p.X*m.M14+p.Y*m.M24+p.Z*m.M34+m.M44;
            if (!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z)||!double.IsFinite(w)||w<=0||
                x < -w || x > w || y < -w || y > w || z < 0 || z > w) continue;
            output.Add(new(marker, new((x/w+1)*size.Width*.5, (1-y/w)*size.Height*.5)));
        }
        return output.AsReadOnly();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var dark = new SolidColorBrush(Color.FromArgb(230,15,22,29));
        var normal = new SolidColorBrush(Color.FromRgb(0x49,0xD9,0xF5));
        var selected = new SolidColorBrush(Color.FromRgb(0xFF,0xC7,0x55));
        foreach (var marker in projected.OrderBy(m=>m.Source.Selected))
        {
            var color = marker.Source.Selected ? selected : normal;
            double radius = marker.Source.Selected ? 9 : 6;
            drawing.DrawEllipse(null,new Pen(dark,4),marker.Point,radius,radius);
            drawing.DrawEllipse(null,new Pen(color,2),marker.Point,radius,radius);
        }
        var occupied = new List<Rect>();
        foreach (var marker in projected.OrderByDescending(m=>m.Source.Selected))
        {
            var color = marker.Source.Selected ? selected : normal;
            var text = new FormattedText(marker.Source.Label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),11,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double w = text.Width + 8, h = text.Height + 6;
            if (w > RenderSize.Width || h > RenderSize.Height) continue;
            for (int i=0;i<8;i++)
            {
                double x=marker.Point.X+(i%2==0?12:-w-12), y=marker.Point.Y-h/2+(i/2)*(h+4);
                var box=new Rect(Math.Clamp(x,0,RenderSize.Width-w),Math.Clamp(y,0,RenderSize.Height-h),w,h);
                if (occupied.Any(r=>r.IntersectsWith(box))) continue;
                occupied.Add(box);
                drawing.DrawRoundedRectangle(dark,new Pen(color,1),box,3,3);
                drawing.DrawText(text,box.TopLeft+new System.Windows.Vector(4,3));
                break;
            }
        }
    }
}