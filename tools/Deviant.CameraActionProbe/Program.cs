using System.Buffers.Binary;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Narrative;

var reader=new MovieCameraActionReader();
var passed=0;
void Check(bool v,string label){if(!v)throw new InvalidOperationException(label);Console.WriteLine($"PASS {label}");passed++;}
void Reject(Action action,string label)
{
 try{action();}catch(InvalidDataException){Check(true,label);return;}
 throw new InvalidOperationException(label);
}
byte[] Fixture()
{
 using var m=new MemoryStream();using var w=new BinaryWriter(m);
 w.Write("MOVCAMSY"u8);w.Write(5u);
 w.Write(10f);w.Write(3f);w.Write(2f);w.Write(2u);w.Write(new byte[]{0xff,0});
 w.Write((byte)0);w.Write((byte)1);w.Write((byte)3);
 w.Write(3u);w.Write(10f);w.Write(20f);w.Write(1f);w.Write(2f);w.Write(3f);w.Write(0f);
 w.Write((byte)1);w.Write(90f);w.Flush();return m.ToArray();
}
var frame=Fixture();var doc=reader.Decode(4288,frame);
Check(doc.StoredIntervalRemainder==10&&doc.FadeInDuration==3&&doc.FadeOutDuration==2,"verified stored interval/fade values");
Check(doc.TagExpression.Span.SequenceEqual(new byte[]{255,0})&&doc.CamSysInterpolationRaw==0&&doc.UseZoningRaw==1,"opaque expression and flags");
Check(doc.Mode==3&&doc.AngleYaw==10&&doc.AnglePitch==20&&doc.GlobalPosComponents.SequenceEqual(new float[]{1,2,3,0}),"named control pose values");
Check(doc.SnapToQuarterRaw==1&&doc.QuarterAngleOffset==90&&doc.EncodedRecord.Span.SequenceEqual(frame),"snap and original frame preserved");
var bad=(byte[])frame.Clone();BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(8),1);
Reject(()=>reader.Decode(4288,bad),"reject version 1");
bad=(byte[])frame.Clone();bad[32]=2;
Reject(()=>reader.Decode(4288,bad),"reject unqualified helper");
bad=(byte[])frame.Clone();BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(24),uint.MaxValue);
Reject(()=>reader.Decode(4288,bad),"reject absurd expression length");
bad=(byte[])frame.Clone();BinaryPrimitives.WriteSingleLittleEndian(bad.AsSpan(12),float.NaN);
Reject(()=>reader.Decode(4288,bad),"reject nonfinite pose");
Reject(()=>reader.Decode(4288,frame[..^1]),"reject truncated helper");
Reject(()=>reader.Decode(4288,[..frame,0]),"reject unqualified trailing bytes");
try{reader.Decode(2033,frame);throw new InvalidOperationException("wrong type accepted");}
catch(ArgumentException){Check(true,"reject wrong native type");}
try{reader.Decode(4288,frame,new CancellationToken(true));throw new InvalidOperationException("cancellation ignored");}
catch(OperationCanceledException){Check(true,"honor cancellation");}
Console.WriteLine($"Synthetic gates {passed}");
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);
Check(snapshot.IndexContentId=="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4","exact installed index");
var inspector=new MovieCameraActionInspector();
foreach(var (ordinal,offset,mode,nonzero) in new (long,long,uint,int)[]{(39469,30415,0,0),(84532,1220,3,3),(44454,1635,0,0),(44454,1865,0,0)})
{
 var result=await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,ordinal),offset);
 var count=result.Document.GlobalPosComponents.Count(x=>x!=0);
 Check(result.Document.Mode==mode&&count==nonzero,$"actual explicit camera {ordinal}:{offset}");
 Console.WriteLine(JsonSerializer.Serialize(new {ordinal,offset,mode,nonzero,result.RecordExtent.Length,sha=result.Document.RecordSha256}));
}
try{await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,39469),30416);throw new InvalidOperationException("unqualified offset accepted");}
catch(InvalidDataException){Check(true,"reject shifted actual offset");}
try{await inspector.ReadAsync(snapshot,new(snapshot.IndexContentId,39431),3184);throw new InvalidOperationException("v1 accepted");}
catch(InvalidDataException){Check(true,"reject actual unsupported v1");}
