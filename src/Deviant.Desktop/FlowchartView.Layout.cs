using System.Globalization;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;

internal sealed record FlowchartPlacement(string Id,double CenterX,double CenterY,double RawX,double RawY,double RawZ,
    double X,double Y,double Width,double Height,bool IsGroup);

/// <summary>Native FlowchartManager.placeNode parent-relative center projection; card metrics are illustrative UI extents.</summary>
internal static class FlowchartNativeLayout
{
    internal static IReadOnlyDictionary<string,FlowchartPlacement> Resolve(FlowchartMenuDocument chart)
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
                // Native game glyphs use a center origin. Deviant's compact card sizes are
                // display extents; exact sandbox dimensions are retained when authored.
                double width=group?Dimension(node,"width")??142:node.Type=="checkpoint"?180:142;
                double height=group?Dimension(node,"height")??50:node.Type=="checkpoint"?136:62;
                var placed=new FlowchartPlacement(node.Id,cx,cy,node.X.Value,node.Y.Value,node.Z!.Value,
                    cx-width/2,cy-height/2,width,height,group);
                if(Math.Abs(placed.X)>1e7||Math.Abs(placed.Y)>1e7){failed.Add(node.Id);return null;}
                resolved.Add(node.Id,placed);return placed;
            }
            finally{active.Remove(node.Id);}
        }
    }
    private static bool IsRoot(string? parent)=>string.IsNullOrWhiteSpace(parent)||
        long.TryParse(parent,NumberStyles.Integer,CultureInfo.InvariantCulture,out long id)&&id<=0;
    private static double? Dimension(FlowchartMenuNode node,string key)=>
        node.Authored.Attributes.TryGetValue(key,out var raw)&&double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)
            &&double.IsFinite(value)&&value>0&&value<=20000?value:null;
    internal static int CountForegroundOverlaps(IEnumerable<FlowchartPlacement> placements)
    {
        var cards=placements.Where(p=>!p.IsGroup).OrderBy(p=>p.X).ToArray();
        int count=0;
        for(int i=0;i<cards.Length;i++)
            for(int j=i+1;j<cards.Length&&cards[j].X<cards[i].X+cards[i].Width;j++)
                if(cards[i].Y<cards[j].Y+cards[j].Height&&cards[j].Y<cards[i].Y+cards[i].Height)count++;
        return count;
    }
}
