using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using System.Text.Json;
using System.Buffers.Binary;
using Deviant.Formats.Animation;

var source = new ResourceIdentity("test",1);
var target = new ResourceIdentity("test",2);
var revision = new SourceRevision("test","physical");
var passed=0;
void Check(bool v,string label){if(!v)throw new InvalidOperationException(label);Console.WriteLine($"PASS {label}");passed++;}
AssetRelationship Row(uint type,ReferenceStatus status,IReadOnlyList<ResourceIdentity> targets,bool verified=true)
=>new(source,AssetRelationshipKind.Dependency,"test",new(IdentifierNamespace.Archive,"9",source,type),new(status,targets),new(verified,"test","test"));
LocalizationReferenceReadResult Read(params AssetRelationship[] rows)
=>new(source,revision,"test",LocalizationReferenceReadStatus.Verified,"sha",rows);
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Unique,[target]),Row(999,ReferenceStatus.Missing,[])))==(AnimationEventInspectionStatus.Available,target),"unrelated optional reference preserved");
Check(AnimationEventInspector.SelectTarget(Read(Row(999,ReferenceStatus.Unique,[target]))).Status==AnimationEventInspectionStatus.NoReference,"no explicit reference");
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Missing,[]))).Status==AnimationEventInspectionStatus.Missing,"missing event");
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Ambiguous,[target,new("test",3)]))).Status==AnimationEventInspectionStatus.Ambiguous,"ambiguous target");
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Unique,[target]),Row(2212,ReferenceStatus.Unique,[target]))).Status==AnimationEventInspectionStatus.Ambiguous,"multiple explicit rows");
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Unique,[target],false))).Status==AnimationEventInspectionStatus.Unsupported,"unverified target");
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Unique,[new("other",2)]))).Status==AnimationEventInspectionStatus.Unsupported,"foreign revision");
Check(AnimationEventInspector.SelectTarget(Read(Row(2212,ReferenceStatus.Unique,[new("test",2,"member")]))).Status==AnimationEventInspectionStatus.Unsupported,"native member not archive candidate");
Console.WriteLine($"Link gates: {passed}");
// Synthetic v0 frame: retain opaque nonzero fields and string bytes without interpretation.
var frame = new byte[21+4+36+4+8+4];
"QZIP\0EVENTS__"u8.CopyTo(frame);
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(17), (uint)frame.Length-21);
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(21), 3);
for (int i=0;i<3;i++)
{
    var record=frame.AsSpan(25+i*12,12);
    BinaryPrimitives.WriteUInt16LittleEndian(record, i==0?(ushort)60000:(ushort)10);
    BinaryPrimitives.WriteUInt16LittleEndian(record[2..],0xFEDC);
    BinaryPrimitives.WriteUInt32LittleEndian(record[4..],0xDEADBEEF);
    BinaryPrimitives.WriteUInt32LittleEndian(record[8..],0x01020304);
}
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(61),1);
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(65),0xABCDEF01);
BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(69),4);
byte[] opaque=[0,255,128,1]; opaque.CopyTo(frame,73);
var parser=new AnimationEventsReader();
var decoded=parser.Decode(2212,frame);
Check(decoded.StoredRecords.Count==3 && decoded.StoredRecords[0].OpaqueWord==0xFEDC && decoded.StoredRecords[0].OpaqueDwordA==0xDEADBEEF && decoded.StoredRecords[0].OpaqueDwordB==0x01020304,"unknown record fields preserved");
Check(decoded.NativeOrderedRecords.Select(r=>r.SourceIndex).SequenceEqual(new[]{1,2,0}),"native unsigned stable order");
Check(decoded.StringEntries.Single().OpaqueKey==0xABCDEF01 && decoded.StringEntries.Single().RawBytes.Span.SequenceEqual(opaque) && decoded.EncodedFrame.Span.SequenceEqual(frame),"opaque string and exact frame preserved");
void RejectFrame(byte[] source,string label){try{parser.Decode(2212,source);throw new Exception(label);}catch(InvalidDataException){Check(true,label);}}
byte[] bad=(byte[])frame.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(21),uint.MaxValue); RejectFrame(bad,"invalid record count rejected");
bad=(byte[])frame.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(69),uint.MaxValue); RejectFrame(bad,"invalid string size rejected");
bad=(byte[])frame.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(13),1); RejectFrame(bad,"unsupported version rejected");
RejectFrame(frame[..^1],"truncated frame rejected");
bad=[..frame,0]; BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(17),(uint)bad.Length-21); RejectFrame(bad,"unexpected trailing data rejected");
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);
Check(snapshot.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","exact installed index");
var inspector=new AnimationEventInspector();
foreach(var (animation,eventOrdinal,records,strings) in new (long,long,int,int)[]{(9196,9197,4,4),(9161,9162,0,0),(9210,9211,8,0)})
{
 var result=await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,animation));
 Check(result.Status==AnimationEventInspectionStatus.Available&&result.Target?.Ordinal==eventOrdinal&&result.Document?.StoredRecords.Count==records&&result.Document?.StringEntries.Count==strings,$"actual typed link {animation}->{eventOrdinal}");
 Console.WriteLine(JsonSerializer.Serialize(new {animation,eventOrdinal,records,strings,sha=result.Document!.PayloadSha256}));
}
