using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Desktop;
using Deviant.Browser;
using Deviant.Formats.Narrative;
using Deviant.Formats.Textures;

internal sealed record ActualVisualFixture(FlowchartRenderProjection Projection,FlowchartMenuDocument Chart,IReadOnlyDictionary<string,string> Labels);
internal static class ProductionProjectionChecks
{
    internal static async Task<ActualVisualFixture> LoadActualVisualAsync(string index,string chapter)
    {
        var snapshot=await new ArchiveReader().OpenAsync(index);
        Check(snapshot.IndexContentId.Equals("e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4",StringComparison.OrdinalIgnoreCase),"visual exact retail index");
        var expected=chapter=="01C"?(Ordinal:137557L,Id:136u,Offset:293982208L,Size:932938L,Sha:"124ce34fa512122b5f0ffb130e5c643ebc5096c9a657b8b04daf96cb56191a48",Labels:40):chapter=="07M"?(Ordinal:137603L,Id:181u,Offset:314370048L,Size:1064775L,Sha:"d987e4fd4cb5d96d21de384ece5930913a75c8f8e491df9805c6e5261195db4f",Labels:105):throw new ArgumentException("Unsupported exact visual chapter.");
        var row=snapshot.Records.Single(r=>r.Ordinal==expected.Ordinal);
        Check(row.Type==18002&&row.Package==11&&row.Id==expected.Id&&row.Offset==expected.Offset&&row.StoredSize==expected.Size,"visual exact "+chapter+" selected menu");
        byte[] input=await new ArchiveResourceResolver(snapshot).ReadAsync(new(snapshot.IndexContentId,row.Ordinal),0,checked((int)row.StoredSize));
        Check(Convert.ToHexString(SHA256.HashData(input)).Equals(expected.Sha,StringComparison.OrdinalIgnoreCase),"visual exact menu hash");
        var chart=new FlowchartMenuReader().ReadAll(input).Single();
        using var text=await FlowchartLocalizationReader.ReadAsync(snapshot,row,input,chart);
        var labels=text.Resolve(chart,"ENG");
        Check(labels.Count==expected.Labels,"visual exact "+chapter+" direct English labels");
        return new(FlowchartProjection.Build(chart,labels,new Dictionary<string,string>()),chart,labels);
    }

    internal static async Task<int> RunActualLayoutChecksAsync(string index)
    {
        var snapshot=await new ArchiveReader().OpenAsync(index);
        Check(snapshot.IndexContentId.Equals("e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4",StringComparison.OrdinalIgnoreCase),"pinned retail index");
        var expected=new[]
        {
            (Ordinal:137557L,Id:136u,Offset:293982208L,Size:932938L,Sha:"124ce34fa512122b5f0ffb130e5c643ebc5096c9a657b8b04daf96cb56191a48",Menu:"01C",Cards:34),
            (Ordinal:137603L,Id:181u,Offset:314370048L,Size:1064775L,Sha:"d987e4fd4cb5d96d21de384ece5930913a75c8f8e491df9805c6e5261195db4f",Menu:"07M",Cards:82)
        };
        var resolver=new ArchiveResourceResolver(snapshot);
        foreach(var fixture in expected)
        {
            var row=snapshot.Records.Single(r=>r.Ordinal==fixture.Ordinal);
            Check(row.Type==18002&&row.Package==11&&row.Id==fixture.Id&&row.Offset==fixture.Offset&&row.StoredSize==fixture.Size,fixture.Menu+" exact selected menu record");
            byte[] input=await resolver.ReadAsync(new(snapshot.IndexContentId,row.Ordinal),0,checked((int)row.StoredSize));
            Check(Convert.ToHexString(SHA256.HashData(input)).Equals(fixture.Sha,StringComparison.OrdinalIgnoreCase),fixture.Menu+" pinned source SHA");
            var doc=new FlowchartMenuReader().ReadAll(input).Single();
            var projection=FlowchartProjection.Build(doc,new Dictionary<string,string>(),new Dictionary<string,string>());
            var placed=projection.Placements;
            Check(placed.Count==doc.Nodes.Count(n=>n.HasAuthoredPosition),fixture.Menu+" all authored positions resolve without guesses");
            Check(placed.Values.Count(n=>!n.IsGroup)==fixture.Cards,fixture.Menu+" exact foreground card count");
            Console.WriteLine(fixture.Menu+" native component bounding overlaps: "+FlowchartNativeLayout.CountForegroundOverlaps(placed.Values));
              Check(FlowchartNativeLayout.CountForegroundOverlaps(placed.Values,true)==0,fixture.Menu+" zero native image/title glyph footprint intersections");
              var bounds=placed.Values.Where(p=>!p.IsGroup).OrderBy(p=>p.X).ToArray();
              for(int i=0;i<bounds.Length;i++)for(int j=i+1;j<bounds.Length&&bounds[j].X<bounds[i].X+bounds[i].Width;j++)
              {
                  var a=bounds[i];var b=bounds[j];if(a.Y>=b.Y+b.Height||b.Y>=a.Y+a.Height)continue;
                  string Type(string id)=>doc.Nodes.Single(n=>n.Id==id).Type;
                  Console.WriteLine($"Native overlap: {a.Id} ({Type(a.Id)}) [{a.X},{a.Y},{a.Width},{a.Height},Z={a.RawZ}] vs {b.Id} ({Type(b.Id)}) [{b.X},{b.Y},{b.Width},{b.Height},Z={b.RawZ}]");
              }
            using var json=JsonDocument.Parse(projection.Json);
            var edges=json.RootElement.GetProperty("edges").EnumerateArray().ToArray();
            var exact=doc.Links.Where(l=>placed.ContainsKey(l.Origin)&&placed.ContainsKey(l.Target)).ToArray();
            Check(edges.Length==exact.Length&&edges.Zip(exact).All(p=>p.First.GetProperty("source").GetString()==p.Second.Origin&&p.First.GetProperty("target").GetString()==p.Second.Target),fixture.Menu+" exact positioned edge identities preserved");
        }
        return 0;
    }

    internal static int RunNativeLayoutChecks()
    {
        static FlowchartMenuNode Node(string id,string type,double? x,double? y,string? parent,
            string? label=null,Dictionary<string,string>? attributes=null) =>
            new(id,type,x,y,x.HasValue?0:null,label,null,parent,new FlowchartXmlElement(type,attributes??new(),[],""));
        var nodes=new[]
        {
            Node("1","sandbox",1000,500,null,"ZONE",new(){{"width","1000"},{"height","900"}}),
            Node("2","action",0,0,"1","SEARCH_DOOR"),
            Node("3","action",220,0,"2","OPEN_DOOR"),
            Node("4","subchoice",null,null,"2","CHOICE"),
            Node("5","checkpoint",0,220,"4","END"),
            Node("6","action",100,100,"999","MISSING"),
            Node("7","action",100,100,"8","CYCLE"),
            Node("8","action",100,100,"7","CYCLE"),
            Node("9","event",0,0,"-1",null)
        };
        var links=new[]{new FlowchartMenuLink("2","3","right","left","10","0",
            new FlowchartXmlElement("link",new Dictionary<string,string>{{"anchors","50x%|10yp"}},[],""))};
        var doc=new FlowchartMenuDocument("MENU_FLOWCHART_FIXTURE.gfx","Fixture",0,0,0,0,0,0,0,"fixture","fixture",
            new FlowchartXmlElement("data",new Dictionary<string,string>(),[],""),nodes,links);
        var placed=FlowchartNativeLayout.Resolve(doc);
        Check(placed.Count==5,"only exact positioned native parent placements admitted");
        Check(placed["1"].CenterX==1000&&placed["1"].CenterY==500&&placed["1"].Width==1000&&placed["1"].Height==900&&placed["1"].X==500&&placed["1"].Y==50,"sandbox exact center and authored frame extents");
        Check(placed["2"].CenterX==1000&&placed["2"].CenterY==500,"relative child uses parent's native center");
        Check(placed["3"].CenterX==1220&&placed["3"].CenterY==500,"recursive positioned parent chain");
        Check(placed["5"].CenterX==1000&&placed["5"].CenterY==720,"subchoice parent uses proven grandparent center");
        Check(!placed.ContainsKey("4")&&!placed.ContainsKey("6")&&!placed.ContainsKey("7")&&!placed.ContainsKey("8"),"unpositioned and unresolved/cyclic parent placements never invented");
        Check(placed["9"].CenterX==0&&placed["9"].CenterY==0,"nonpositive numeric parent is native root");
        Check(FlowchartNativeLayout.CountForegroundOverlaps(placed.Values)>0,"native overlap diagnostic preserves authored positions rather than rearranging");
        Check(placed["2"].Width==340&&placed["2"].Height==50&&placed["5"].Width==750&&placed["5"].AnchorWidth==500&&placed["5"].Height==336&&placed["5"].X==750&&placed["5"].Y==434,"native event and checkpoint display extents");
        var projection=FlowchartProjection.Build(doc,new Dictionary<string,string>(),new Dictionary<string,string>());
        using var json=JsonDocument.Parse(projection.Json);
        var root=json.RootElement;var rendered=root.GetProperty("nodes").EnumerateArray().ToArray();
        var card=rendered.Single(n=>n.GetProperty("id").GetString()=="3");
        Check(card.GetProperty("rawX").GetDouble()==220&&card.GetProperty("nativeCenterX").GetDouble()==1220&&card.GetProperty("x").GetDouble()==1050,"raw values retained, center-to-display extent projection verified");
        Check(root.GetProperty("edges").GetArrayLength()==1&&root.GetProperty("edges")[0].GetProperty("source").GetString()=="2"&&root.GetProperty("edges")[0].GetProperty("target").GetString()=="3","exact link endpoint identities unchanged");
        Check(card.GetProperty("label").GetString()=="Open door","stored suffix fallback readable without fabricated localization");
        Check(FlowchartProjection.Label(nodes[8],new Dictionary<string,string>()).Contains("9"),"identifier fallback uniquely distinguishes event");
        Check(FlowchartProjection.DisplayLabel(doc,Node("99","choice",0,0,null),new Dictionary<string,string>())=="Choice","ordinary unlabeled choice omits technical ID");
        Check(FlowchartProjection.FormatDisplayText("Line 1<QD_BR>Line 2<UNKNOWN>")=="Line 1\nLine 2<UNKNOWN>","known text break only; unknown markup preserved as text");
        var refreshed=FlowchartProjection.Build(doc,new Dictionary<string,string>(),new Dictionary<string,string>(),"3",projection.Session);
        Check(refreshed.Session==projection.Session,"same chart updates retain viewport session");
        return 0;
    }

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
        Check(nodes.Zip(chart.Nodes).All(p=>p.First.GetProperty("id").GetString()==p.Second.Id&&p.First.GetProperty("rawX").GetDouble()==p.Second.X&&p.First.GetProperty("rawY").GetDouble()==p.Second.Y&&p.First.GetProperty("rawZ").GetDouble()==p.Second.Z),"authored position values unchanged");
        Check(edges.Zip(chart.Links).All(p=>p.First.GetProperty("source").GetString()==p.Second.Origin&&p.First.GetProperty("target").GetString()==p.Second.Target),"authored edge endpoints unchanged");
        var localized=chart.Nodes.First(n=>n.LocalizationKey is not null);
        var fallback=nodes.Single(n=>n.GetProperty("id").GetString()==localized.Id);
        Check(!fallback.GetProperty("localized").GetBoolean()&&fallback.GetProperty("label").GetString()==FlowchartProjection.Label(localized,new Dictionary<string,string>()),"unresolved localization never invented");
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
