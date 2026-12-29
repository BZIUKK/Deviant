using System.Globalization;
using Vector3=System.Numerics.Vector3;
using Deviant.Assets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Deviant.Formats.Scenes;

namespace Deviant.Desktop;

public sealed record ProjectedSceneReferenceArrow(SceneReferenceArrow Source,Point From,Point To,Color Color,string Label)
{
    public Point Tip=>To;
}

/// <summary>Screen-space diagnostic arrows for exact native world positions, never part of scene geometry or hit testing.</summary>
public sealed class SceneReferenceArrowOverlay:FrameworkElement
{
    private IReadOnlyList<ProjectedSceneReferenceArrow> projected=[];
    public int ProjectedCount=>projected.Count;
    public SceneReferenceArrowOverlay(){IsHitTestVisible=false;ClipToBounds=true;Focusable=false;}

    public void Update(IReadOnlyList<SceneReferenceArrow> edges,Matrix3D viewProjection,Size viewport)
    {
        projected=Project(edges,viewProjection,viewport);InvalidateVisual();
    }

    public void Clear(){projected=[];InvalidateVisual();}

    public static IReadOnlyList<ProjectedSceneReferenceArrow> Project(IReadOnlyList<SceneReferenceArrow> edges,
        Matrix3D viewProjection,Size viewport)
    {
        if(!double.IsFinite(viewport.Width)||!double.IsFinite(viewport.Height)||viewport.Width<=0||viewport.Height<=0)
            return [];
        var output=new List<ProjectedSceneReferenceArrow>();
        var seen=new HashSet<(string Field,ResourceIdentity Source,ResourceIdentity Target)>();
        foreach(var edge in edges.Take(SceneComponentSpatialProjection.MaximumArrows))
        {
            if(!seen.Add((edge.Field,edge.SourceEntity,edge.TargetMember)))continue;
            if(!TryProject(edge.SourcePosition,viewProjection,viewport,out var from) ||
                !TryProject(edge.TargetPosition,viewProjection,viewport,out var to) ||
                (to-from).LengthSquared<4)continue;
            var color=edge.Field switch
            {
                "Particle"=>Color.FromRgb(0x49,0xD9,0xF5),
                "Reference1"=>Color.FromRgb(0xFF,0xC7,0x55),
                "Reference2"=>Color.FromRgb(0xEC,0x8D,0xD4),
                "Reference3"=>Color.FromRgb(0x70,0xE1,0x8D),
                _=>Color.FromRgb(0xA9,0xB8,0xFF)
            };
            output.Add(new(edge,from,to,color,$"{edge.Field} {edge.Reference.ResourceType}/{edge.Reference.Id}"));
        }
        return output.AsReadOnly();
    }

    // Direct3D clip-space convention: x/y in [-w,w], z in [0,w], positive w.
    // Both endpoints must actually project onscreen; do not fake edge-of-screen targets.
    private static bool TryProject(Vector3 p,Matrix3D m,Size size,out Point output)
    {
        output=default;
        double x=p.X*m.M11+p.Y*m.M21+p.Z*m.M31+m.OffsetX;
        double y=p.X*m.M12+p.Y*m.M22+p.Z*m.M32+m.OffsetY;
        double z=p.X*m.M13+p.Y*m.M23+p.Z*m.M33+m.OffsetZ;
        double w=p.X*m.M14+p.Y*m.M24+p.Z*m.M34+m.M44;
        if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z)||!double.IsFinite(w)||w<=0||
            x< -w||x>w||y< -w||y>w||z<0||z>w)return false;
        output=new((x/w+1)*size.Width*.5,(1-y/w)*size.Height*.5);return true;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        // Nearly collinear stored references can overlap legitimately. Keep their true
        // endpoints; show shorter shafts above longer ones and a dashed Particle shaft
        // rather than offsetting the physical positions to manufacture separation.
        var ordered=projected.OrderByDescending(a=>Math.Round((a.To-a.From).Length/12))
            .ThenBy(a=>a.Source.Field=="Particle"?1:0).ToArray();
        var dark=new SolidColorBrush(Color.FromArgb(230,15,22,29));
        foreach(var arrow in ordered)
            drawing.DrawLine(new Pen(dark,5),arrow.From,arrow.To);
        foreach(var arrow in ordered)
        {
            var brush=new SolidColorBrush(arrow.Color);
            var pen=new Pen(brush,2.5);
            if(arrow.Source.Field=="Particle")pen.DashStyle=DashStyles.Dash;
            drawing.DrawLine(pen,arrow.From,arrow.To);
            var delta=arrow.To-arrow.From;double length=delta.Length;
            if(length<2)continue;
            delta.Normalize();var normal=new Vector(-delta.Y,delta.X);
            double head=Math.Min(13,length*.5);
            var basePoint=arrow.To-delta*head;
            var tip=new StreamGeometry();
            using(var g=tip.Open())
            {
                g.BeginFigure(arrow.Tip,true,true);
                g.LineTo(basePoint+normal*(head*.50),true,false);
                g.LineTo(basePoint-normal*(head*.50),true,false);
            }
            drawing.DrawGeometry(brush,new Pen(dark,1),tip);
        }

        // Draw labels after all shafts/heads. Try alternating sides and bounded
        // offsets; if no label fits, the exact reference remains in the inspector.
        var occupied=new List<Rect>();
        foreach(var arrow in ordered)
        {
            var direction=arrow.To-arrow.From;
            direction.Normalize();var normal=new Vector(-direction.Y,direction.X);
            var label=new FormattedText(arrow.Label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),11,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var mid=arrow.From+(arrow.To-arrow.From)*.5;
            var w=label.Width+8;var h=label.Height+6;
            if(w>RenderSize.Width||h>RenderSize.Height)continue;
            Rect? candidate=null;
            for(int attempt=0;attempt<12;attempt++)
            {
                var side=(attempt+occupied.Count)%2==0?1:-1;
                var center=mid+normal*(side*(18+attempt/2*14));
                var box=new Rect(Math.Clamp(center.X-w/2,0,RenderSize.Width-w),
                    Math.Clamp(center.Y-h/2,0,RenderSize.Height-h),w,h);
                var exclusion=box;exclusion.Inflate(4,4);
                if(occupied.Any(r=>r.IntersectsWith(exclusion)))continue;
                candidate=box;break;
            }
            if(candidate is not {} place)continue;
            occupied.Add(place);
            drawing.DrawRoundedRectangle(dark,new Pen(new SolidColorBrush(arrow.Color),1),place,3,3);
            drawing.DrawText(label,place.TopLeft+new Vector(4,3));
        }
    }
}
