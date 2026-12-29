using System.Buffers.Binary;
using System.Text;
using Deviant.Assets;
using Deviant.Archives;
using Deviant.Browser;
using Deviant.Formats.Narrative;
int checks=0;
void Check(bool b,string message){if(!b)throw new InvalidOperationException(message);Console.WriteLine($"PASS {++checks}: {message}");}
void Reject(Action action,string message){try{action();}catch(InvalidDataException){Check(true,message);return;}throw new InvalidOperationException(message);}
var id=new ResourceIdentity("fixture",1);var revision=new SourceRevision("fixture","stamp");
byte[] Fixture(uint version=11,uint zones=2,bool extra=false)
{
    using var s=new MemoryStream();using var w=new BinaryWriter(s);
    void Tag(string tag,uint ver,uint size){w.Write(Encoding.ASCII.GetBytes(tag));w.Write(ver);w.Write(size);}
    Tag("COM_CONT",6,13);w.Write(1u);w.Write(19000u);w.Write(27u);w.Write((byte)0);Tag("LOADCONT",2,0);
    Tag("CSB_CHK_",version,version==9?24u:28u);w.Write(0x1122334455667788ul);if(version!=9)w.Write(100u);w.Write(zones);
    w.Write(4203u);w.Write(9u);w.Write(0xdecafbad);if(extra)w.Write((byte)0xA5);return s.ToArray();
}
CameraSystemBankHeader Read(byte[] bytes,long? total=null,uint type=4254,SourceRevision? rev=null)=>CameraSystemBankReader.Read(type,id,rev??revision,total??bytes.Length,bytes);
foreach(uint version in new uint[]{9,11})
{
    var bytes=Fixture(version);var bank=Read(bytes);Check(bank.Version==version&&bank.DeclaredZoneEntries==2&&bank.FirstObjectType==4203&&bank.FirstObjectClassCount==9&&bank.UnqualifiedNestedPayload.Length==12,$"v{version} exact nested header and unknown extent");
    Check(bank.CommonReferences.Single() is {Type:19000,Id:27,Trailer:0}&&bank.RawWord290==0x1122334455667788ul&&bank.RawWord2A0==(version==11?100u:null),$"v{version} exact common refs and raw prefix fields");
    Check(Read(bytes[..^4],bytes.Length).UnqualifiedNestedPayload.Length==12,$"v{version} metadata-only truncated-in-memory nested body accepted without reading");
    Check(Read(Fixture(version,extra:true)).TrailingExtent.Length==1,$"v{version} additional trailing extent retained");
    Reject(()=>Read(bytes[..^5],bytes.Length),$"v{version} actual required first header truncation rejected");
}
Reject(()=>Read(Fixture(10)),"unsupported version");Reject(()=>Read(Fixture(),type:2007),"foreign type");Reject(()=>Read(Fixture(),rev:new SourceRevision("foreign","stamp")),"foreign source revision");
Reject(()=>Read(Fixture(zones:uint.MaxValue)),"bounded declared count");var malformed=Fixture();BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(16),uint.MaxValue);Reject(()=>Read(malformed),"malformed required common count");Reject(()=>Read(Fixture()[..^1]),"declared bank extent outside source");
using(var stop=new CancellationTokenSource()){stop.Cancel();try{CameraSystemBankReader.Read(4254,id,revision,Fixture().Length,Fixture(),stop.Token);throw new InvalidOperationException("cancel missed");}catch(OperationCanceledException){Check(true,"cancellation");}}
byte[] NamedFirstZone()
{
    using var s=new MemoryStream();using var w=new BinaryWriter(s);w.Write(Fixture()[..^4]);
    void Tag(string tag,uint version){w.Write(Encoding.ASCII.GetBytes(tag));w.Write(version);}
    Tag("COM_CONT",6);w.Write(0u);Tag("LOADCONT",2);Tag("SFE_LOAD",2);w.Write((byte)0);
    Tag("SCPT_DAT",2);w.Write(5u);w.Write("INTRO"u8);w.Write(7u);Tag("MPA_CHK_",2);w.Write(4203u);w.Write(uint.MaxValue);
    Tag("SENT_CHK",16);w.Write(new byte[3]);var result=s.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(57),(uint)(result.Length-61));return result;
}
var firstZone=Read(NamedFirstZone()).FirstZone??throw new InvalidOperationException("exact first prefix not decoded");
Check(firstZone.Name=="INTRO"&&firstZone.StoredMPAReference is {Type:4203,Id:uint.MaxValue}&&firstZone.ScriptRawWord==7&&firstZone.RemainingUnknown.Length==3,"exact first-zone name, raw word, pair and unknown tail");
var malformedZone=NamedFirstZone();malformedZone[85]=0;var partial=Read(malformedZone);
Check(partial.FirstZone is null&&partial.FirstZoneDiagnostic is not null&&partial.DeclaredZoneEntries==2,"unsupported optional first-zone schema retains bank header");
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(2));var budget=new AssetMemoryBudget(512L*1024*1024);
using(var census=await CameraSystemBankIndex.ReadAsync(snapshot,budget,cancel.Token))
{
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{census.Candidates,Qualified=census.Banks.Count,Versions=census.Banks.GroupBy(b=>b.Version).Select(g=>new{Version=g.Key,Count=g.Count()}),DeclaredZones=census.Banks.Sum(b=>b.DeclaredZoneEntries),FirstObjects=census.Banks.GroupBy(b=>(b.FirstObjectType,b.FirstObjectClassCount)).Select(g=>new{Type=g.Key.FirstObjectType,Classes=g.Key.FirstObjectClassCount,Count=g.Count()}),CommonRefs=census.Banks.SelectMany(b=>b.CommonReferences).GroupBy(r=>r.Type).Select(g=>new{Type=g.Key,Count=g.Count()}),census.PhysicalBytesRead,census.Diagnostics},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    if(args.Contains("--details",StringComparer.OrdinalIgnoreCase))Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(census.Banks,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
    Check(census.Candidates==68&&census.Banks.Count==68&&census.Diagnostics.Count==0&&census.Banks.Count(b=>b.Version==11)==67&&census.Banks.Count(b=>b.Version==9)==1,"all68 exact actual camera bank headers");
    Check(census.Banks.Sum(b=>b.DeclaredZoneEntries)==1862&&census.Banks.All(b=>b.FirstObjectType==4203&&b.FirstObjectClassCount==9&&b.UnqualifiedNestedPayload.Length>0&&b.TrailingExtent.Length==0),"actual declared zone collection and all first nested headers; body remains unknown");
    var refs=census.Banks.SelectMany(b=>b.CommonReferences).GroupBy(r=>r.Type).ToDictionary(g=>g.Key,g=>g.Count());Check(refs.Count==3&&refs[19000]==67&&refs[2173]==1&&refs[3]==1,"exact stored common reference counts");
    Check(census.Banks.Count(b=>b.FirstZone!=null)==68&&census.Banks.Select(b=>b.FirstZone!.Name).Distinct(StringComparer.Ordinal).Count()==50&&census.Banks.All(b=>b.FirstZone!.StoredMPAReference is {Type:4203,Id:uint.MaxValue}),"all68 qualified first-zone names, 50 distinct, exact sentinel pairs");
    try{census.EnsureCurrent(snapshot with{PhysicalSourceStamp="foreign"});throw new InvalidOperationException("foreign source accepted");}catch(Deviant.Core.ArchiveException error) when(error.Code=="SourceChanged"){Check(true,"foreign census revision rejected");}
    Check(census.PhysicalBytesRead<16*1024*1024&&budget.UsedBytes>0,"bounded metadata reads and retained budget");
}
Check(budget.UsedBytes==0,"reservation released");
