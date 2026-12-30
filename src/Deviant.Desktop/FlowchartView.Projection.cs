using System.IO;using System.Windows.Media;using System.Windows.Media.Imaging;using Deviant.Formats.Textures;
using System.Globalization;
using System.Text.Json;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;

internal sealed record FlowchartRenderProjection(string Session,string Json,IReadOnlyList<string> NodeIds);

/// <summary>Read-only display projection from qualified authored menu data. Never generates absent positions or status.</summary>
internal static class FlowchartProjection
{
    internal static FlowchartRenderProjection Build(FlowchartMenuDocument current,
        IReadOnlyDictionary<string,string> labels,IReadOnlyDictionary<string,string> imageHashes,string? selectedId=null)
    {
        var positioned=current.Nodes.Where(n=>n.HasAuthoredPosition).ToArray();
        var ids=positioned.Select(n=>n.Id).ToHashSet(StringComparer.Ordinal);
        var nodes=positioned.Select(n=>new
        {
            id=n.Id,x=n.X!.Value,y=n.Y!.Value,z=n.Z!.Value,label=Label(n,labels),
            localized=n.LocalizationKey is null||labels.ContainsKey(n.LocalizationKey),
            kind=Friendly(n.Type),variant=n.Type=="checkpoint"?"checkpoint":n.Type=="sandbox"?"group":"event",
            width=Dimension(n,"width"),height=Dimension(n,"height"),imageExpected=n.ThumbnailStatus!=FlowchartThumbnailStatus.NotApplicable,
            image=Image(n,imageHashes)
        }).ToArray();
        // Nested choices have no canvas position; their exact links remain in the native parent inspector.
        var edges=current.Links.Select((l,i)=>(l,i)).Where(x=>ids.Contains(x.l.Origin)&&ids.Contains(x.l.Target))
            .Select(x=>new{id=$"link-{x.i}",source=x.l.Origin,target=x.l.Target,sourceSide=x.l.OriginPoint,targetSide=x.l.TargetPoint}).ToArray();
        var session=Guid.NewGuid().ToString("N");
        var json=JsonSerializer.Serialize(new{version=1,type="graph",session,nodes,edges,selectedId=selectedId is not null&&ids.Contains(selectedId)?selectedId:null});
        return new(session,json,positioned.Select(n=>n.Id).ToArray());
    }
    private static string? Image(FlowchartMenuNode node,IReadOnlyDictionary<string,string> hashes)
    {
        if(node.ThumbnailStatus!=FlowchartThumbnailStatus.Exact||node.ThumbnailBinding is null||
            !hashes.TryGetValue(node.Id,out string? hash)||hash.Length!=64||hash.Any(c=>!char.IsAsciiHexDigitLower(c)))return null;
        return "https://deviant-flowchart.invalid/thumb/"+hash;
    }
    private static double? Dimension(FlowchartMenuNode node,string key)=>
        node.Authored.Attributes.TryGetValue(key,out var raw)&&double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)
            &&double.IsFinite(value)&&value>0&&value<=20000?value:null;
    internal static byte[] EncodePng(FlowchartThumbnailPreview preview)
    {
        if(preview.Width is < 1 or > 512||preview.Height is < 1 or > 512||preview.Rgba8.Length!=checked(preview.Width*preview.Height*4))
            throw new InvalidDataException("Invalid preview dimensions.");
        var rgba=preview.Rgba8.ToArray();
        for(int i=0;i<rgba.Length;i+=4)(rgba[i],rgba[i+2])=(rgba[i+2],rgba[i]);
        var bitmap=BitmapSource.Create(preview.Width,preview.Height,96,96,PixelFormats.Bgra32,null,rgba,preview.Width*4);
        bitmap.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=new MemoryStream();encoder.Save(output);
        if(output.Length>512*1024)throw new InvalidDataException("Preview PNG exceeds memory cap.");
        return output.ToArray();
    }
    internal static string? ChooseLanguage(IReadOnlyList<string> available,string? explicitCode,CultureInfo locale)
    {
        if(explicitCode is not null&&available.Contains(explicitCode,StringComparer.Ordinal))return explicitCode;
        // Detroit normalizes its stored language keys to uppercase ISO-like three-letter
        // codes (JAP -> JPN). Never substitute another language if the locale is absent.
        string code=locale.ThreeLetterISOLanguageName.ToUpperInvariant();
        return available.Contains(code,StringComparer.Ordinal)?code:null;
    }
    internal static bool CanAcceptLocalizationGeneration(bool complete,string? metadataId) =>
        complete&&!string.IsNullOrWhiteSpace(metadataId);
    internal static string? ResolveExactLabel(string key,string language,long total,
        IEnumerable<(string? Key,string Language,string? Text,bool Complete)> rows)
    {
        var values=rows.ToArray();if(values.LongLength!=total)return null;
        var texts=values.Where(r=>r.Complete&&r.Key==key&&r.Language==language&&!string.IsNullOrWhiteSpace(r.Text))
            .Select(r=>r.Text!).Distinct(StringComparer.Ordinal).ToArray();
        return texts.Length==1?texts[0]:null;
    }
    internal static string Label(FlowchartMenuNode node,IReadOnlyDictionary<string,string> labels) => node.LocalizationKey is { } key
        ? labels.GetValueOrDefault(key,"Unresolved title") : Friendly(node.Type);
    internal static string Friendly(string name)=>string.IsNullOrEmpty(name)?"Event":
        char.ToUpperInvariant(name[0])+name[1..].Replace('_',' ');
}
