using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Localization.Model;
using Deviant.Formats.Narrative;

int passed=0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception("Failed: " + label);
    passed++;
    Console.WriteLine("PASS " + label);
}
void Reject(Action action, string label)
{
    try { action(); }
    catch (InvalidDataException) { Check(true,label); return; }
    throw new Exception("Expected rejection: " + label);
}
static byte[] Refs(params (uint Type,uint Id)[] entries)
{
    var bytes=new byte[20+9*entries.Length];
    "COM_CONT"u8.CopyTo(bytes);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8),6);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12),(uint)(4+9*entries.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16),(uint)entries.Length);
    for (int i=0;i<entries.Length;i++)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20+i*9),entries[i].Type);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24+i*9),entries[i].Id);
    }
    return bytes;
}
var stamp=new FileStamp(true,"synthetic",1024,0,0,true);
var volume=new VolumeSource(11,"fixture.bin","fixture.bin",stamp);
var resource=new ResourceRecord(1,1016,0,99,11,0,100,100,"fixture.bin");
var snapshot=new ArchiveSnapshot("fixture.idx",new string('a',64),18,0,[],1,[resource],[volume],stamp,"fixture",[]);
Check(FlowchartLocalizationReader.FindLocalizationResource(snapshot,Refs((1016,99),(42,100)))==resource,"unique typed reference accepts harmless additional pair");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot,Refs((42,99))),"missing/wrong typed reference");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot,Refs((1016,99),(1016,99))),"duplicate typed occurrence");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot,Refs((1016,99),(1016,100))),"multiple localization targets");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot with { Records=[resource,resource with{Ordinal=2}] },Refs((1016,99))),"ambiguous archive row");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot with { Records=[resource with{VolumeName="foreign.bin"}] },Refs((1016,99))),"wrong source volume");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot with { Records=[resource with{StoredSize=FlowchartLocalizationReader.MaximumLocalizationBytes+1}] },Refs((1016,99))),"target size cap");
Reject(()=>FlowchartLocalizationReader.FindLocalizationResource(snapshot,Refs((1016,99))[..^1]),"truncated outer reference");
Check(FlowchartLocalizationReader.ExactStoredKey("$Example")=="Example"&&
      FlowchartLocalizationReader.ExactStoredKey("$eXample")=="eXample"&&
      FlowchartLocalizationReader.ExactStoredKey("$$Example")==null&&
      FlowchartLocalizationReader.ExactStoredKey("Example")==null&&
      FlowchartLocalizationReader.ExactStoredKey("$")==null,"single marker only; case and remaining bytes unchanged");
var canceled=new CancellationToken(true);
try { FlowchartLocalizationReader.FindLocalizationResource(snapshot,Refs((1016,99)),canceled); throw new Exception("Cancel expected"); }
catch (OperationCanceledException) { Check(true,"cancel before lookup"); }
var id=new ResourceIdentity(snapshot.IndexContentId,resource.Ordinal);
LocalizationRecord Row(string language,string key,string? value,LocalizationRecordStatus status=LocalizationRecordStatus.Complete,
    LocalizationRecordKind kind=LocalizationRecordKind.Text) =>
    new(id,id,resource.Ordinal,1016,6,0,language,language,0,0,kind,status,key,value,"fixture",
        new("Record","fixture.bin",0,0),[],new Dictionary<string,string>());
var builder=typeof(FlowchartLocalizationReader).GetMethod("BuildMaps",BindingFlags.Static|BindingFlags.NonPublic)!;
var maps=(Dictionary<string,Dictionary<string,string?>>)builder.Invoke(null,
    [new LocalizationRecord[]{Row("ENG","A","one"),Row("ENG","B","same"),Row("ENG","B","same"),
        Row("ENG","C","one"),Row("ENG","C","two"),Row("ENG","D","one"),Row("ENG","D",null,LocalizationRecordStatus.Unresolved,LocalizationRecordKind.Pointer),
        Row("FRE","A","deux"),Row("ENG","E",""),Row("ENG","a","lower")},CancellationToken.None])!;
Check(maps["ENG"]["A"]=="one"&&maps["FRE"]["A"]=="deux"&&!maps.ContainsKey("eng"),"exact locale only");
Check(maps["ENG"]["B"]==null&&maps["ENG"]["C"]==null&&maps["ENG"]["D"]==null&&maps["ENG"]["E"]==null&&
    !maps["FRE"].ContainsKey("C")&&maps["ENG"]["a"]=="lower","duplicate identical/conflict/pointer/empty isolated, no locale or case fallback");

if (args.Length is 1 or 2)
{
    var actual=await new ArchiveReader().OpenAsync(args[0]);
    Check(actual.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","exact pinned actual index");
    using var archive=ArchiveSourceSession.Acquire(actual);
    var resolver=new ArchiveResourceResolver(actual);
    foreach(var item in new[]{
        (Menu:137557L,Loc:137558L,MenuSha:"124ce34fa512122b5f0ffb130e5c643ebc5096c9a657b8b04daf96cb56191a48",LocSha:"8954c30721ec3e75e0354737be70e801634869d41ab096aeee3ff05ba9d90dbd",Keys:40,Locales:25,Records:1050),
        (Menu:137569L,Loc:137570L,MenuSha:"e3d42566b35fbcc8e047ffac01b3a47ed23cb8acb591d394c5bbdaa1599ab622",LocSha:"3bc5eb30c0a6e8cdfa044b94a3665c749c717a05b732a7e2c17c89f49d5f5183",Keys:14,Locales:24,Records:336),
        (Menu:137603L,Loc:137604L,MenuSha:"d987e4fd4cb5d96d21de384ece5930913a75c8f8e491df9805c6e5261195db4f",LocSha:"390405da18b546b2c65664c77207996fa89515db200724dbdecd2231f6153c11",Keys:105,Locales:25,Records:3025)})
    {
        if (args.Length==2 && args[1]=="--remaining" && item.Menu==137557L) continue;
        var menu=actual.Records.Single(row=>row.Ordinal==item.Menu);
        var bytes=await resolver.ReadAsync(new(actual.IndexContentId,item.Menu),0,checked((int)menu.StoredSize));
        var charts=new FlowchartMenuReader().ReadAll(bytes);
        var budget=new AssetMemoryBudget();
        using(var result=await FlowchartLocalizationReader.ReadAsync(actual,menu,bytes,charts[0],budget))
        {
            Check(result.MenuSha256==item.MenuSha&&result.LocalizationSha256==item.LocSha&&result.LocalizationResource.Ordinal==item.Loc,
                "exact menu + referenced source receipt " + item.Menu);
            Check(result.Languages.Count==item.Locales&&result.RecordCount==item.Records&&budget.UsedBytes>0,
                $"bounded retained chapter locale/record counts {item.Menu}: {result.RecordCount}/{result.Languages.Count}");
            var sourceMaps=(Dictionary<string,Dictionary<string,string?>>)typeof(FlowchartLocalizationResult).GetField("maps",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(result)!;
            var required=charts.SelectMany(chart=>chart.Nodes).Select(node=>node.LocalizationKey)
                .Where(key=>key is not null).Cast<string>().Distinct(StringComparer.Ordinal).ToArray();
            Check(required.Length==item.Keys,"distinct authored required keys");
            foreach(string language in result.Languages)
            {
                var resolved=charts.SelectMany(chart=>result.Resolve(chart,language).Keys).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
                var present=required.Where(key=>FlowchartLocalizationReader.ExactStoredKey(key) is { } stored&&sourceMaps[language].ContainsKey(stored)).ToArray();
                var readable=present.Where(key=>sourceMaps[language][FlowchartLocalizationReader.ExactStoredKey(key)!] is not null).ToHashSet(StringComparer.Ordinal);
                Check(present.Length==item.Keys&&resolved.SetEquals(readable)&&resolved.Count>0,
                    $"{item.Menu} {language} keys {present.Length}/{item.Keys}, readable {resolved.Count}/{item.Keys}, missing {item.Keys-resolved.Count}");
            }
            Check(result.Resolve(charts[0],"eng").Count==0&&result.Resolve(charts[0],"MISSING").Count==0,"unknown locale has no fallback");
            Reject(()=>result.Resolve(charts[0] with {InputSha256=new string('b',64)},"ENG"),"foreign chart rejected");
            result.EnsureUnchanged();
        }
        Check(budget.UsedBytes==0,"disposed chapter released retained memory");
        try { await FlowchartLocalizationReader.ReadAsync(actual,menu,bytes,charts[0] with{InputSha256=new string('b',64)},budget); throw new Exception("Foreign chart accepted"); }
        catch(InvalidDataException){Check(budget.UsedBytes==0,"foreign chart rejected before target read");}
        try { await FlowchartLocalizationReader.ReadAsync(actual,menu,bytes,charts[0],budget,canceled); throw new Exception("Expected cancel"); }
        catch(OperationCanceledException){Check(budget.UsedBytes==0,"pre-cancel releases no memory");}
    }
}
Console.WriteLine($"Flowchart localization checks: {passed} passed.");
