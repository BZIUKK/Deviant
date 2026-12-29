using System.Buffers.Binary;
using System.Text;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Scenes;
int checks=0;
void Check(bool b,string message){if(!b)throw new InvalidOperationException(message);Console.WriteLine($"PASS {++checks}: {message}");}
void Reject(Action action,string message){try{action();}catch(InvalidDataException){Check(true,message);return;}throw new InvalidOperationException(message);}
var source=new ResourceIdentity("fixture",0);var revision=new SourceRevision("fixture","stamp");
NativeObjectFrame Frame(uint type,byte[] bytes)=>new(source with{MemberPath=$"dc-object/0/{type}/1"},0,type,1,new(source,0,8),new(source,8,13),new(source,21,bytes.Length),new byte[13],bytes,0,0,0,5);
byte[] Fixture(uint type,bool conditional=false,bool directionalBody=true,uint subVersion=0,int suffix=0)
{
    using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
    void Tag(string tag,uint version){w.Write(Encoding.ASCII.GetBytes(tag));w.Write(version);}
    w.Write(5u);Tag("COM_CONT",6);w.Write(0u);Tag("LOADCONT",2);Tag("ENTITY  ",7);w.Write(new byte[37]);Tag("LIGHTABC",25);
    w.Write(new byte[3]);w.Write(directionalBody?2u:0u);w.Write(new byte[15]);for(int i=0;i<12;i++)w.Write((float)i);
    w.Write(conditional?2137u:0u);w.Write(conditional?44u:0u);if(conditional)w.Write(new byte[16]);w.Write(new byte[34]);w.Write(4u);w.Write("test"u8);var sub=SceneLightReader.ExpectedSubclass(type);Tag(sub.Tag,subVersion==0?sub.Version:subVersion);
    switch(type){case 2048:w.Write(new byte[45]);break;case 2049:w.Write(new byte[9]);break;case 2050:if(directionalBody){w.Write(2u);w.Write(new byte[21]);}break;case 2178:w.Write(new byte[44]);break;}
    for(int i=0;i<suffix;i++)w.Write((byte)0xA5);
    return stream.ToArray();
}
foreach(uint type in new uint[]{2048,2049,2050,2178})
{
    var bytes=Fixture(type,true);var light=SceneLightReader.Read(Frame(type,bytes),revision);
    Check(light.SubclassQualified&&light.Name=="test"&&light.Reference is {Type:2137,Id:44}&&light.UnknownBytes.IsEmpty&&light.Fields.Single(f=>f.Name=="Intensity").Float==3,$"exact typed class {type}, conditional reference and field values");
    var profile=await SceneNativeSchemaRegistry.ReadPrefixAsync(type,0,bytes.Length,(at,len,ct)=>Task.FromResult(bytes.AsSpan((int)at,len).ToArray()));
    Check(profile.Capability==SceneSchemaCapability.TypedFields&&!profile.Key.HasUnknownDeeperClasses,$"exact streamed class chain {type}");
    Check(SceneLightReader.Read(Frame(type,Fixture(type,true,suffix:2)),revision).UnknownBytes.Span.SequenceEqual(new byte[]{0xA5,0xA5}),$"additive bytes preserved {type}");
    Reject(()=>SceneLightReader.Read(Frame(type,bytes[..^1]),revision),$"required truncation rejected {type}");
}
var optional=SceneLightReader.Read(Frame(2050,Fixture(2050,directionalBody:false)),revision);
Check(optional.SubclassQualified&&optional.SubclassExtent.Length==0&&!optional.Fields.Any(f=>f.Name=="Shadow split count"),"directional bit clear omits the shadow body");
var optionalExtra=SceneLightReader.Read(Frame(2050,Fixture(2050,directionalBody:false,suffix:1)),revision);
Check(optionalExtra.UnknownBytes.Span.SequenceEqual(new byte[]{0xA5}),"optional omitted body preserves additions as opaque");
Reject(()=>SceneLightReader.Read(Frame(2050,Fixture(2050)[..^25]),revision),"directional bit set rejects entirely missing required tail");
var unsupported=SceneLightReader.Read(Frame(2048,Fixture(2048,subVersion:99)),revision);
Check(!unsupported.SubclassQualified&&unsupported.UnknownBytes.Length==45,"unsupported version keeps raw subclass body");
Reject(()=>SceneLightReader.Read(Frame(2049,Fixture(2049)),new SourceRevision("foreign","stamp")),"foreign source revision rejected");
var huge=Fixture(2050);BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(huge.Length-25),uint.MaxValue);Reject(()=>SceneLightReader.Read(Frame(2050,huge),revision),"directional split count bounded");
using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{SceneLightReader.Read(Frame(2048,Fixture(2048)),revision,cancel.Token);throw new InvalidOperationException("Cancellation missed.");}catch(OperationCanceledException){Check(true,"cancellation");}}
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(3));var budget=new AssetMemoryBudget(512L*1024*1024);
var result=await SceneNativeSchemaIndex.VerifyLightProfilesAsync(snapshot,budget,stop.Token);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
Check(budget.UsedBytes==0&&result.PhysicalBytesRead<=128L*1024*1024,"light census physical budget and release");
Check(result.Sections==67&&result.Rows.Select(r=>r.Observed).SequenceEqual(new[]{3567,1364,54,2606})&&result.Rows.All(r=>r.Observed==r.Qualified)&&result.Diagnostics.Count==0,"all 7,591 exact root light payloads qualified");
Check(result.Rows.Sum(r=>r.UniqueLocalReferences)==787&&result.Rows.Sum(r=>r.AbsentReferences)==6804&&result.Rows.All(r=>r.OtherReferences==0&&r.UnknownSuffixes==0),"all observed stored references exact locally or conditional-absent, no unknown endpoint");
