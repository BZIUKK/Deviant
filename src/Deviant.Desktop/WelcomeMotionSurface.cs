using System.Windows;
using System.Windows.Media;

namespace Deviant.Desktop;

/// <summary>One batched visual per visible surface. Coordinates come from the shared workspace.</summary>
public sealed class WelcomeMotionSurface : FrameworkElement
{
    private readonly DrawingVisual visual = new();
    private Dictionary<int, double> hot = [], next = [];
    private readonly List<(double X,double Y,double Glow)> dots=[];
    private double cachedCell; private StreamGeometry[][] shapes=[];
    private readonly List<TranslateTransform> columns=[];
    private RectangleGeometry? clip;
    private TranslateTransform? offset;
    private RadialGradientBrush? veil;
    private LinearGradientBrush? railFade;
    private (Point Center,double Radius,Color Paper,bool Dark) veilKey;
    private WelcomeIndexBlend? lastBlend;
    private readonly Dictionary<(Color, byte), SolidColorBrush> brushes = [];
    private readonly Dictionary<(Color, byte, double), Pen> pens = [];
    internal Action? StaticInvalidated { get; set; }
    public static readonly DependencyProperty ThemeBrushProperty = DependencyProperty.Register(nameof(ThemeBrush), typeof(Brush),
        typeof(WelcomeMotionSurface), new FrameworkPropertyMetadata(null, (d, _) => ((WelcomeMotionSurface)d).StaticInvalidated?.Invoke()));
    public Brush? ThemeBrush { get => (Brush?)GetValue(ThemeBrushProperty); set => SetValue(ThemeBrushProperty, value); }
    public WelcomeMotionSurface() { AddVisualChild(visual); IsHitTestVisible = false; Focusable = false; ClipToBounds = true; }
    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? visual : throw new ArgumentOutOfRangeException(nameof(index));
    internal void ClearHeat() => hot.Clear();
    internal void Render(WelcomeMotionClock clock, Size viewport, Point origin, Rect hover, double dt, bool staticFrame,
        WelcomeIndexBlend blend, double pulse, double? railOccupied = null, double railWidth = 0)
    {
        using var dc = visual.RenderOpen();
        if (ActualWidth <= 0 || ActualHeight <= 0 || viewport.Width <= 0 || viewport.Height <= 0) return;
        if (!WelcomeMotionMath.ShouldDrawPattern(staticFrame,SystemParameters.HighContrast))
        { hot.Clear(); dc.DrawRectangle(ThemeBrush ?? SystemColors.WindowBrush, null, new Rect(RenderSize)); return; }
        bool dark = ThemeBrush is SolidColorBrush t && (t.Color.R * .2126 + t.Color.G * .7152 + t.Color.B * .0722) < 128;
        if(lastBlend!=blend){brushes.Clear();pens.Clear();lastBlend=blend;}
        Color Hue(Color b,Color y,Color r)=>blend.ColorFor(b,y,r);
        Color paper = dark ? Hue(C(5,14,29),C(26,22,9),C(31,9,16)) : Hue(C(249,252,255),C(255,252,236),C(255,245,246));
        Color field = dark ? Hue(C(9,29,50),C(52,39,9),C(53,15,25)) : Hue(C(230,245,255),C(255,243,190),C(255,221,227));
        Color face = dark ? Hue(C(0,124,201),C(219,158,0),C(211,29,67)) : Hue(C(84,177,244),C(235,182,21),C(235,83,112));
        Color rim = dark ? Hue(C(99,185,255),C(255,215,86),C(255,115,143)) : Colors.White;
        Color facet = Hue(C(0,123,196),C(220,157,0),C(195,31,66));
        Color glow = Hue(C(0,202,255),C(255,205,28),C(255,57,92));
        Color glowRim = Hue(C(69,199,255),C(255,216,79),C(255,96,129));
        Color hotFace=dark?Hue(C(25,187,255),C(255,212,50),C(255,88,121)):Hue(C(0,170,255),C(242,177,0),C(239,34,78));
        Color hotRim=Hue(C(180,247,255),C(255,247,174),C(255,203,216));
        if(clip is null||clip.Rect.Size!=RenderSize){clip=new RectangleGeometry(new Rect(RenderSize));clip.Freeze();}
        dc.PushClip(clip);
        dc.DrawRectangle(B(field,1),null,new Rect(RenderSize));
        if(offset is null||offset.X!=-origin.X||offset.Y!=-origin.Y){offset=new TranslateTransform(-origin.X,-origin.Y);offset.Freeze();}
        dc.PushTransform(offset);
        double cell = WelcomeMotionMath.Width(viewport.Width), rowHeight = cell * .73;
        dots.Clear();next.Clear();
        if(cachedCell!=cell||shapes.Length!=2){cachedCell=cell;columns.Clear();shapes=[Shape(cell,rowHeight),Shape(cell,-rowHeight)];}
        double left = origin.X, right = origin.X + ActualWidth;
        int firstRow = Math.Max(0, (int)Math.Floor(origin.Y / rowHeight)-1), lastRow = (int)Math.Ceiling((origin.Y+ActualHeight)/rowHeight);
        for(int j=firstRow;j<lastRow;j++)
        {
            double y=j*rowHeight,Y=y+rowHeight,A=WelcomeMotionMath.Shift(j,cell,clock.Time,clock.Travel,clock.DriftSeed),Z=A+cell*.5;
            // Keep indices in the reference lattice while enumerating only visible cells.
            int first=(int)Math.Floor((left-Math.Max(A,Z))/cell)-1,last=(int)Math.Ceiling((right-Math.Min(A,Z))/cell)+1;
            // Each row moves as a unit. Column transforms are relative to its first
            // visible cell, keeping the cache independent of elapsed drift.
            while(columns.Count<2*(last-first+1))
            {
                var column=new TranslateTransform(columns.Count*.5*cell,(columns.Count&1)*rowHeight);
                column.Freeze();columns.Add(column);
            }
            var row=new TranslateTransform(A+first*cell,y);row.Freeze();dc.PushTransform(row);
            for(int i=first;i<=last;i++)
            {
                double x=A+i*cell,z=Z+i*cell; int key=unchecked(j*100003+i*13);
                for(int inv=0;inv<2;inv++)
                {
                    double X=inv==1?z:x, tipX=inv==1?x+cell:z, bas=inv==1?Y:y, tip=inv==1?y:Y;
                    int k=unchecked(key+inv);
                    if(Math.Max(X+cell,tipX)<left||Math.Min(X,tipX)>right)continue;
                    double intensity=WelcomeMotionMath.Light(k,clock.LightTime,false,staticFrame),a=(.11+.59*WelcomeMotionMath.Hash(k+172))*intensity*pulse;
                    dc.PushTransform(columns[(i-first)*2+inv]);
                    Face(dc,shapes[inv][0],face,a,P(rim,.17+intensity*.16,.85));
                    if(a>.005) for(int part=1;part<=4;part++)
                    { int id=unchecked(k*4+part);Face(dc,shapes[inv][part],WelcomeMotionMath.Hash(id+821)>.46?Colors.White:facet,.47*a*WelcomeMotionMath.Hash(id+312)); }
                    if(!staticFrame&&(!hover.IsEmpty||hot.Count>0))
                    {
                        for(int part=1;part<=4;part++)
                        {
                            var f=Facet(X,bas,cell,tipX,tip,part);
                            int id=unchecked(k*128+4+f.Part); double heat=WelcomeMotionMath.Heat(hot.GetValueOrDefault(id),WelcomeMotionMath.Touches(f.X,f.Z,f.Y,f.T,f.W,hover),dt);
                            if(heat<=.002)continue; next[id]=heat;
                            Face(dc,shapes[inv][f.Part],hotFace,heat*(.56+.29*WelcomeMotionMath.Hash(id)),P(glow,heat*.25,4));
                            Face(dc,shapes[inv][f.Part],Colors.Transparent,0,P(hotRim,heat,f.W<60?1:1.6));
                        }
                    }
                    dc.Pop();
                }
                if(x>=left-12&&x<right+12)dots.Add((x,y,WelcomeMotionMath.Light(key+5,clock.LightTime,true,staticFrame)));
            }
            dc.Pop();
        }
        (hot,next)=(next,hot);
        var center = new Point((viewport.Width+railWidth)/2,viewport.Height*.44);
        double radius=Math.Max(340,Math.Min(viewport.Width*.49,640));
        if(veil is null||veilKey!=(center,radius,paper,dark))
        {
            veilKey=(center,radius,paper,dark);
            veil=new RadialGradientBrush {MappingMode=BrushMappingMode.Absolute,Center=center,GradientOrigin=center,RadiusX=radius,RadiusY=radius};
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(dark?(byte)0xb8:(byte)0xcf,paper.R,paper.G,paper.B),0));
            veil.GradientStops.Add(new GradientStop(Color.FromArgb(0, paper.R,paper.G,paper.B),1)); veil.Freeze();
            railFade=null;
        }
        dc.DrawRectangle(veil,null,new Rect(origin,RenderSize));
        foreach(var (x,y,p) in dots)
        {
            if(p<.005)continue;
            var point=new Point(x,y);
            dc.DrawEllipse(B(glow,p*.08*pulse),null,point,8,8);
            dc.DrawEllipse(B(glow,p*.23*pulse),null,point,4.8,4.8);
            dc.DrawEllipse(B(Colors.White,p),P(glowRim,p*pulse,1),point,2.6,2.6);
        }
        dc.Pop();
        if(railOccupied is double end)
        {
            end=Math.Clamp(end,0,ActualHeight); double fade=WelcomeMotionMath.RailFade(ActualHeight,end);
            dc.DrawRectangle(B(paper,.70),null,new Rect(0,0,ActualWidth,end));
            double visible=Math.Min(fade,ActualHeight-end);
            if(visible>0)
            {
                if(railFade is null)
                {
                    railFade=new LinearGradientBrush(Color.FromArgb(179,paper.R,paper.G,paper.B),Color.FromArgb(0,paper.R,paper.G,paper.B),90);
                    railFade.Freeze();
                }
                dc.DrawRectangle(railFade,null,new Rect(0,end,ActualWidth,visible));
            }
        }
        dc.Pop();
    }
    private static Color C(byte r,byte g,byte b)=>Color.FromRgb(r,g,b);
    private SolidColorBrush B(Color color,double alpha)
    {
        byte a=(byte)Math.Round(Math.Clamp(alpha,0,1)*255);var key=(color,a);
        if(!brushes.TryGetValue(key,out var brush)){brush=new SolidColorBrush(Color.FromArgb((byte)(color.A*a/255),color.R,color.G,color.B));brush.Freeze();brushes[key]=brush;}return brush;
    }
    private Pen P(Color color,double alpha,double thickness)
    { byte a=(byte)Math.Round(Math.Clamp(alpha,0,1)*255);var key=(color,a,thickness);if(!pens.TryGetValue(key,out var pen)){pen=new Pen(B(color,alpha),thickness);pen.Freeze();pens[key]=pen;}return pen; }
    private void Face(DrawingContext dc,StreamGeometry g,Color color,double alpha,Pen? pen=null)=>dc.DrawGeometry(alpha>0?B(color,alpha):null,pen,g);
    private static StreamGeometry Geometry(double x,double y,double w,double z,double t)
    {
        var g=new StreamGeometry();using(var c=g.Open()){c.BeginFigure(new Point(x,y),true,true);c.LineTo(new Point(x+w,y),true,false);c.LineTo(new Point(z,t),true,false);}g.Freeze();return g;
    }
    private static StreamGeometry[] Shape(double width,double tip)
    {
        var result=new StreamGeometry[5];result[0]=Geometry(0,0,width,width*.5,tip);
        for(int part=1;part<=4;part++)
        {
            var f=Facet(0,0,width,width*.5,tip,part);
            result[part]=Geometry(f.X,f.Y,f.W,f.Z,f.T);
        }
        return result;
    }
    private static (double X,double Y,double W,double Z,double T,int Part) Facet(double x,double y,double w,double z,double t,int part)
    {
        double m=(x+z)/2,h=(y+t)/2,v=w/2;
        return part switch {1=>(x,y,v,m,h,1),2=>(x+v,y,v,m+v,h,2),3=>(m,h,v,z,t,3),_=>(m,h,v,x+v,y,4)};
    }
}
