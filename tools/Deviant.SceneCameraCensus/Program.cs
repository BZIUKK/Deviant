using System.Buffers.Binary;
using System.Text;
using Deviant.Assets;
using Deviant.Archives;
using Deviant.Browser;
using Deviant.Formats.Scenes;
int checks=0;
void Check(bool b,string message){if(!b)throw new InvalidOperationException(message);Console.WriteLine($"PASS {++checks}: {message}");}
void Reject(Action action,string message){try{action();}catch(InvalidDataException){Check(true,message);return;}throw new InvalidOperationException(message);}
var source=new ResourceIdentity("fixture",0);var revision=new SourceRevision("fixture","stamp");
NativeObjectFrame Frame(byte[] bytes,uint type=2007)=>new(source with{MemberPath=$"dc-object/0/{type}/1"},0,type,1,new(source,0,8),new(source,8,13),new(source,21,bytes.Length),new byte[13],bytes,0,0,0,4);
byte[] Fixture(uint version=20,bool extra=false)
{
    using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
    void Tag(string tag,uint v){w.Write(Encoding.ASCII.GetBytes(tag));w.Write(v);}
    w.Write(4u);Tag("COM_CONT",6);w.Write(0u);Tag("LOADCONT",2);Tag("ENTITY  ",7);w.Write(2002u);w.Write(123u);w.Write(new byte[29]);Tag("CAMERA__",version);
    var body=new byte[170];body[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),BitConverter.SingleToUInt32Bits(55.25f));
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),BitConverter.SingleToUInt32Bits(.25f));BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(162),BitConverter.SingleToUInt32Bits(0.02f));w.Write(body);
    if(extra)w.Write((byte)0xA5);return stream.ToArray();
}
var bytes=Fixture();var decoded=SceneCameraReader.Read(Frame(bytes),revision);
Check(decoded.BodyExtent.Length==170&&decoded.UnknownBytes.IsEmpty&&decoded.Fields.Single(f=>f.Name=="FieldOfView").Float==55.25f&&decoded.Fields.Single(f=>f.Name=="NearClippingDistance").Float==.25f&&decoded.Fields.Single(f=>f.Name=="ShutterSpeed").Float==.02f,"exact stored camera field values and endpoint");
Check(decoded.Fields.Single(f=>f.Name=="TakeScreenshot").Raw==1&&decoded.Fields.Single(f=>f.Name=="ExposureMode").Kind==CameraStoredKind.UInt32,"raw flag and enum values");
var profile=await SceneNativeSchemaRegistry.ReadPrefixAsync(2007,0,bytes.Length,(at,len,ct)=>Task.FromResult(bytes.AsSpan((int)at,len).ToArray()));
Check(profile.Capability==SceneSchemaCapability.TypedFields&&!profile.Key.HasUnknownDeeperClasses,"exact streamed class profile");
Check(SceneCameraReader.Read(Frame(Fixture(extra:true)),revision).UnknownBytes.Span.SequenceEqual(new byte[]{0xA5}),"additive trailing bytes preserved");
Reject(()=>SceneCameraReader.Read(Frame(bytes[..^1]),revision),"required truncation rejected");
Reject(()=>SceneCameraReader.Read(Frame(Fixture(99)),revision),"unsupported version rejected");
Reject(()=>SceneCameraReader.Read(Frame(bytes,2009),revision),"foreign numeric type rejected");
Reject(()=>SceneCameraReader.Read(Frame(bytes),new SourceRevision("foreign","stamp")),"foreign revision rejected");
using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{SceneCameraReader.Read(Frame(bytes),revision,cancel.Token);throw new InvalidOperationException("Cancellation missed.");}catch(OperationCanceledException){Check(true,"cancellation");}}
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(3));var budget=new AssetMemoryBudget(512L*1024*1024);
var result=await SceneNativeSchemaIndex.VerifyCameraProfilesAsync(snapshot,budget,stop.Token);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
Check(budget.UsedBytes==0&&result.PhysicalBytesRead<=128L*1024*1024,"camera census memory release and physical bound");
Check(result.Sections==67&&result.Observed==217&&result.Qualified==217&&result.Diagnostics.Count==0&&result.UnknownSuffixes==0,"all217 exact camera bodies across all67 roots qualified");
Check(result.UniqueNodes==217&&result.AbsentNodes==0&&result.OtherNodes==0,"all217 actual entity node pairs resolve uniquely in owning native directory");
