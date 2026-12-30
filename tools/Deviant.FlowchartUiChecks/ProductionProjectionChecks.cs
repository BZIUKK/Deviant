using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Desktop;
using Deviant.Formats.Narrative;
using Deviant.Formats.Textures;

internal static class ProductionProjectionChecks
{
    internal static int RunLabelPolicyChecks()
    {
        string[] languages=["ENG","JPN","FRA","RUS"];
        Check(FlowchartProjection.ChooseLanguage(languages,null,CultureInfo.GetCultureInfo("en-US"))=="ENG","system en-US selects exact game ENG code");
        Check(FlowchartProjection.ChooseLanguage(languages,null,CultureInfo.GetCultureInfo("ja-JP"))=="JPN","system ja-JP selects exact normalized JPN code");
        Check(FlowchartProjection.ChooseLanguage(languages,"RUS",CultureInfo.GetCultureInfo("en-US"))=="RUS","explicit existing locale wins over system default");
        Check(FlowchartProjection.ChooseLanguage(["FRA"],null,CultureInfo.GetCultureInfo("en-US")) is null,"single unrelated language is never substituted");
        Check(FlowchartProjection.ChooseLanguage(["UND"],null,CultureInfo.GetCultureInfo("en-US")) is null,"unknown locale stays unresolved");
        Check(FlowchartProjection.ChooseLanguage(["English"],null,CultureInfo.GetCultureInfo("en-US")) is null,"display name is never mistaken for native ENG code");
        Check(!FlowchartProjection.CanAcceptLocalizationGeneration(false,"partial-head"),"unique-looking staged partial generation is never accepted");
        Check(!FlowchartProjection.CanAcceptLocalizationGeneration(true,null),"missing metadata identity refused even if reported complete");
        Check(FlowchartProjection.CanAcceptLocalizationGeneration(true,"verified-head"),"complete catalog with exact generation identity can be queried");
        string key="fixture_key";
        var rows=new[]{(Key:(string?)key,Language:"ENG",Text:(string?)"Verified English fixture",Complete:true),
            (Key:(string?)key,Language:"JPN",Text:(string?)"Different language",Complete:true)};
        Check(FlowchartProjection.ResolveExactLabel(key,"ENG",2,rows)=="Verified English fixture","exact key and selected code only");
        Check(FlowchartProjection.ResolveExactLabel(key,"RUS",2,rows) is null,"absent selected language remains unresolved");
        Check(FlowchartProjection.ResolveExactLabel(key,"ENG",3,rows) is null,"partial page remains unresolved");
        Check(FlowchartProjection.ResolveExactLabel(key,"ENG",2,new[]{
            (Key:(string?)key,Language:"ENG",Text:(string?)"one",Complete:true),
            (Key:(string?)key,Language:"ENG",Text:(string?)"two",Complete:true)}) is null,"conflicting complete occurrences unresolved");
        return 0;
    }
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
