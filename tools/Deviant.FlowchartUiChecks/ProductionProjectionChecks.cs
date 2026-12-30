using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Desktop;
using Deviant.Formats.Narrative;
using Deviant.Formats.Textures;

internal static class ProductionProjectionChecks
{
    internal static async Task<int> RunAsync(string index)
    {
        const string IndexSha="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
        const string ResourceSha="e3d42566b35fbcc8e047ffac01b3a47ed23cb8acb591d394c5bbdaa1599ab622";
        var snapshot=await new ArchiveReader().OpenAsync(index);
        Check(snapshot.IndexContentId.Equals(IndexSha,StringComparison.OrdinalIgnoreCase),"exact approved retail index");
        var row=snapshot.Records.Single(r=>r.Ordinal==137569);
        Check(row.Type==18002&&row.Package==11&&row.Id==150&&row.Offset==300062720&&row.StoredSize==497686,"exact 01KA selected source record");
        var resolver=new ArchiveResourceResolver(snapshot);
        var identity=new ResourceIdentity(snapshot.IndexContentId,row.Ordinal);
        var prefix=await resolver.ReadAsync(identity,0,4096);
        Check(FlowchartMenuReader.TryReadMenuName(prefix,row.StoredSize,out var menu)&&menu=="MENU_FLOWCHART_01KA.gfx","selected chapter discovered from bounded exact prefix");
        var input=await resolver.ReadAsync(identity,0,checked((int)row.StoredSize));
        Check(Convert.ToHexString(SHA256.HashData(input)).Equals(ResourceSha,StringComparison.OrdinalIgnoreCase),"selected resource matches qualified identity");
        var chart=new FlowchartMenuReader().ReadAll(input).Single();
        var empty=FlowchartProjection.Build(chart,new Dictionary<string,string>(),new Dictionary<string,string>());
        using var raw=JsonDocument.Parse(empty.Json);
        var nodes=raw.RootElement.GetProperty("nodes").EnumerateArray().ToArray();
        var edges=raw.RootElement.GetProperty("edges").EnumerateArray().ToArray();
        Check(nodes.Length==14&&edges.Length==13&&empty.NodeIds.SequenceEqual(chart.Nodes.Select(n=>n.Id)),"production projection retains all 14 exact nodes and 13 links");
        Check(nodes.Zip(chart.Nodes).All(p=>p.First.GetProperty("id").GetString()==p.Second.Id&&p.First.GetProperty("x").GetDouble()==p.Second.X&&p.First.GetProperty("y").GetDouble()==p.Second.Y&&p.First.GetProperty("z").GetDouble()==p.Second.Z),"authored position values unchanged");
        Check(edges.Zip(chart.Links).All(p=>p.First.GetProperty("source").GetString()==p.Second.Origin&&p.First.GetProperty("target").GetString()==p.Second.Target),"authored edge endpoints unchanged");
        var localized=chart.Nodes.First(n=>n.LocalizationKey is not null);
        var fallback=nodes.Single(n=>n.GetProperty("id").GetString()==localized.Id);
        Check(!fallback.GetProperty("localized").GetBoolean()&&fallback.GetProperty("label").GetString()=="Unresolved title","unresolved localization never invented");
                const string sample="Synthetic exact-key check (not game text)";
        string key=localized.LocalizationKey!;
        var exact=FlowchartProjection.ResolveExactLabel(key,"English",2,new[]
        {
            (Key:(string?)key,Language:"English",Text:(string?)sample,Complete:true),
            (Key:(string?)key+"other",Language:"English",Text:(string?)"wrong key",Complete:true)
        });
        Check(exact==sample,"exact matching complete localization wins over unrelated record");
        Check(FlowchartProjection.ResolveExactLabel(key,"English",2,new[]{(Key:(string?)key,Language:"English",Text:(string?)sample,Complete:true)}) is null,
            "incomplete page remains unresolved");
        Check(FlowchartProjection.ResolveExactLabel(key,"English",2,new[]
        {
            (Key:(string?)key,Language:"English",Text:(string?)sample,Complete:true),
            (Key:(string?)key,Language:"English",Text:(string?)"conflicting text",Complete:true)
        }) is null,"conflicting complete text remains unresolved");
        var labels=new Dictionary<string,string>{{key,exact!}};
        var previews=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var node in chart.Nodes.Where(n=>n.ThumbnailBinding is not null))
        {
            var binding=node.ThumbnailBinding!;
            var preview=new FlowchartThumbnailDecoder().Decode(input,chart.InputSha256,chart.GfxOffset,chart.GfxLength,
                chart.GfxDescriptorValue,binding.CharacterId,binding.ClassName);
            Check(preview.Width==375&&preview.Height==128&&preview.Rgba8.Length==375*128*4,"bounded verified checkpoint image "+binding.CharacterId);
            var png=FlowchartProjection.EncodePng(preview);Check(png.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),"verified preview encoded to bounded PNG");previews[node.Id]=Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        }
        Check(previews.Count==2,"only exact two checkpoint bindings");
        var populated=FlowchartProjection.Build(chart,labels,previews,localized.Id);
        using var parsed=JsonDocument.Parse(populated.Json);
        var root=parsed.RootElement;
        var actual=root.GetProperty("nodes").EnumerateArray().ToArray();
        Check(root.GetProperty("selectedId").GetString()==localized.Id,"selection retains exact authored node ID after projection refresh");
        Check(actual.Single(n=>n.GetProperty("id").GetString()==localized.Id).GetProperty("label").GetString()==labels[localized.LocalizationKey!],"exact supplied localization key rendered; fixture not represented as actual game text");
        Check(actual.Count(n=>n.GetProperty("image").ValueKind==JsonValueKind.String)==2&&actual.Where(n=>n.GetProperty("image").ValueKind==JsonValueKind.String).All(n=>n.GetProperty("image").GetString()!.StartsWith("https://deviant-flowchart.invalid/thumb/",StringComparison.Ordinal)),"verified thumbnail bindings map only to local memory URLs");
        return 0;
    }
    private static void Check(bool condition,string message){if(!condition)throw new InvalidOperationException(message);Console.WriteLine("PASS "+message);}
}
