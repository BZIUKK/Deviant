using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;

internal sealed record FlowchartPlacement(string Id,double CenterX,double CenterY,double RawX,double RawY,double RawZ,
    double X,double Y,double Width,double Height,bool IsGroup,double AnchorWidth,double AnchorHeight);

/// <summary>Native FlowchartManager.placeNode parent-relative center projection; card metrics are illustrative UI extents.</summary>
internal static class FlowchartNativeLayout
{
    internal static IReadOnlyDictionary<string,FlowchartPlacement> Resolve(FlowchartMenuDocument chart,IReadOnlyDictionary<string,string>? labels=null)
    {
        var byId=chart.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        var resolved=new Dictionary<string,FlowchartPlacement>(StringComparer.Ordinal);
        var failed=new HashSet<string>(StringComparer.Ordinal);
        var active=new HashSet<string>(StringComparer.Ordinal);
        foreach(var node in chart.Nodes.Where(n=>n.HasAuthoredPosition))TryResolve(node,0);
        return resolved;
        FlowchartPlacement? TryResolve(FlowchartMenuNode node,int depth)
        {
            if(resolved.TryGetValue(node.Id,out var existing))return existing;
            if(failed.Contains(node.Id)||depth>512||!node.HasAuthoredPosition||!active.Add(node.Id))return null;
            try
            {
                double cx=node.X!.Value,cy=node.Y!.Value;
                if(!IsRoot(node.Parent))
                {
                    if(node.Parent is null||!long.TryParse(node.Parent,NumberStyles.Integer,CultureInfo.InvariantCulture,out long parentId)||parentId<=0||!byId.TryGetValue(node.Parent,out var parent)){failed.Add(node.Id);return null;}
                    // Native subchoice objects have no own authored XY. placeNode uses their
                    // parent's native position, not an invented subchoice coordinate.
                    if(parent.Type=="subchoice")
                    {
                        if(parent.Parent is null||!long.TryParse(parent.Parent,NumberStyles.Integer,CultureInfo.InvariantCulture,out long grandparentId)||grandparentId<=0||!byId.TryGetValue(parent.Parent,out var grandparent))
                        {failed.Add(node.Id);return null;}
                        parent=grandparent;
                    }
                    var parentPosition=TryResolve(parent,depth+1);
                    if(parentPosition is null){failed.Add(node.Id);return null;}
                    cx+=parentPosition.CenterX;cy+=parentPosition.CenterY;
                }
                if(!double.IsFinite(cx)||!double.IsFinite(cy)||Math.Abs(cx)>1e7||Math.Abs(cy)>1e7)
                {failed.Add(node.Id);return null;}
                bool group=node.Type=="sandbox";
                // Native Flowchart components: 340-unit action/choice cards, 32-unit
                // generic icon, exact sandbox extents, 500/600-unit checkpoint title.
                // The native 750x256 checkpoint image starts at the title's left and
                // overlaps its top by 20 units; wrapping uses a matching 20-unit
                // UI font approximation, not game player-progress state.
                bool checkpoint=node.Type=="checkpoint",icon=node.Type=="node";
                double anchorWidth=group?Dimension(node,"width")??340:checkpoint?(node.Authored.Attributes.ContainsKey("loadIndex")?600:500):icon?32:340;
                double anchorHeight=group?Dimension(node,"height")??50:checkpoint?100:icon?32:NativeTextHeight(node,labels);
                double width=checkpoint?750:anchorWidth,height=checkpoint?336:anchorHeight;
                var placed=new FlowchartPlacement(node.Id,cx,cy,node.X.Value,node.Y.Value,node.Z!.Value,
                    cx-anchorWidth/2,checkpoint?cy-286:cy-height/2,width,height,group,anchorWidth,anchorHeight);
                if(Math.Abs(placed.X)>1e7||Math.Abs(placed.Y)>1e7){failed.Add(node.Id);return null;}
                resolved.Add(node.Id,placed);return placed;
            }
            finally{active.Remove(node.Id);}
        }
    }
    private static double NativeTextHeight(FlowchartMenuNode node,IReadOnlyDictionary<string,string>? labels)
    {
        string label=FlowchartProjection.Label(node,labels??new Dictionary<string,string>());
        if(label.Contains('\n')||label.Contains('\r'))return 75;
        var measured=new FormattedText(label,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),20,Brushes.Black,1);
        return measured.WidthIncludingTrailingWhitespace>300?75:50;
    }
    private static bool IsRoot(string? parent)=>string.IsNullOrWhiteSpace(parent)||
        long.TryParse(parent,NumberStyles.Integer,CultureInfo.InvariantCulture,out long id)&&id<=0;
    private static double? Dimension(FlowchartMenuNode node,string key)=>
        node.Authored.Attributes.TryGetValue(key,out var raw)&&double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)
            &&double.IsFinite(value)&&value>0&&value<=20000?value:null;
    internal static int CountForegroundOverlaps(IEnumerable<FlowchartPlacement> placements,bool preciseGlyphs=false)
    {
        var cards=placements.Where(p=>!p.IsGroup).OrderBy(p=>p.X).ToArray();
        int count=0;
        for(int i=0;i<cards.Length;i++)
            for(int j=i+1;j<cards.Length&&cards[j].X<cards[i].X+cards[i].Width;j++)
                if(cards[i].Y<cards[j].Y+cards[j].Height&&cards[j].Y<cards[i].Y+cards[i].Height&&
                    (!preciseGlyphs||Footprint(cards[i]).Any(a=>Footprint(cards[j]).Any(b=>a.IntersectsWith(b)&&Rect.Intersect(a,b).Width>0&&Rect.Intersect(a,b).Height>0))))count++;
        return count;
    }
    private static IEnumerable<Rect> Footprint(FlowchartPlacement p)
    {
        if(!p.IsGroup&&p.AnchorHeight==100&&p.Width==750&&p.Height==336)
        {
            yield return new Rect(p.X,p.Y,750,256);
            yield return new Rect(p.X,p.Y+236,p.AnchorWidth,100);
        }
        else yield return new Rect(p.X,p.Y,p.Width,p.Height);
    }
}
