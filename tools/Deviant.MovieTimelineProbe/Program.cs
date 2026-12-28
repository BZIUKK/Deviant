using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Formats.Narrative;
const string IndexSha="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
var reader=new MovieTimelineReader();
var passed=0;
void Check(bool v,string name){if(!v)throw new InvalidOperationException(name);Console.WriteLine($"PASS {name}");passed++;}
void Reject(Action a,string name){try{a();}catch(InvalidDataException){Check(true,name);return;}throw new InvalidOperationException(name);}
byte[] Fixture(uint cls=0x10bf,float end=3,bool optional=false)
{
 using var m=new MemoryStream();using var w=new BinaryWriter(m);
 void T(ReadOnlySpan<byte> t,uint v){w.Write(t);w.Write(v);}
 T("MOV_MISC"u8,7);w.Write(0u);w.Write(new byte[29]);
 T("MOV_ELEM"u8,1);w.Write(1u);w.Write(cls);w.Write(cls==0xfba?6u:5u);
 T("COM_CONT"u8,6);w.Write(0u);T("LOADCONT"u8,2);
 T("SCRIPT  "u8,5);w.Write(1u);w.Write((byte)255);w.Write(new byte[5]);
 T("SC_FRM_W"u8,0);w.Write(new byte[12]);T("MOVIEABC"u8,6);
 w.Write(1f);w.Write(2f);w.Write(end);w.Write(new byte[44]);w.Write(optional?1u:0u);
 if(optional){w.Write(new byte[28]);w.Write(2u);w.Write(new byte[]{255,0});}
 if(cls==0xfba)
 {
  T("MPAA_CHK"u8,18);w.Write(new byte[30]);w.Write(0xfa2u);w.Write(0xfa2u);w.Write(1u);
  T("ANIM_CHK"u8,15);w.Write(2033u);w.Write(42u);w.Write(new byte[43]);w.Write(0u);
  w.Write(new byte[14]);w.Write(0u);w.Write((byte)0);w.Write(0u);w.Write(new byte[16]);w.Write(0u);
 }
 w.Flush();return m.ToArray();
}
var sample=Fixture();var doc=reader.Decode(4288,sample,0);
Check(doc.ListEnd==sample.Length&&doc.Actions.Count==1&&doc.Actions[0].StoredDuration==2,"contiguous movie list and finite duration");
Check(reader.Decode(4288,Fixture(end:-1),0).Actions[0].StoredDuration is null,"negative sentinel not a duration");
sample=Fixture(optional:true);Check(reader.Decode(4288,sample,0).EncodedMovieList.Span.SequenceEqual(sample),"optional unknown bytes preserved");
sample=Fixture(cls:0xfba);var action=reader.Decode(4288,sample,0).Actions[0];
Check(action.AnimationReference==new MovieTypedReference(2033,42)&&action.NativeClass=="MOVIE_PLAY_ANIM_ACTION","embedded typed animation reference");
var reference=action.AnimationReference!.Value;
Check(MovieTimelineReader.ResolveAnimation(reference,"idx",[new("idx",1,2033,42),new("idx",2,2212,42),new("other",3,2033,42)]).Candidates.Single().Ordinal==1,"typed unique excludes wrong namespace/type");
Check(MovieTimelineReader.ResolveAnimation(reference,"idx",[]).Status==MovieReferenceStatus.Missing,"missing typed candidate");
Check(MovieTimelineReader.ResolveAnimation(reference,"idx",[new("idx",1,2033,42),new("idx",2,2033,42)]).Status==MovieReferenceStatus.Ambiguous,"ambiguous candidates not chosen");
Reject(()=>reader.Decode(4288,Fixture(cls:0xdead),0),"unsupported class precise rejection");
Reject(()=>reader.Decode(4288,Fixture()[..^1],0),"truncated required fields");
Reject(()=>reader.Decode(4288,Fixture(optional:true)[..^1],0),"truncated optional record");
Reject(()=>reader.Decode(4288,Fixture(end:float.NaN),0),"nonfinite field rejected");
Reject(()=>reader.Decode(4288,Fixture(),1),"wrong explicit offset");
try{reader.Decode(4288,Fixture(),0,new CancellationToken(true));throw new InvalidOperationException("cancel ignored");}
catch(OperationCanceledException){Check(true,"honor cancellation");}
Console.WriteLine($"Synthetic gates {passed}");
if(args.Length==0)return;
using var census=JsonDocument.Parse(File.ReadAllText(Path.Combine(args[0],"archive.json")));
var indexPath=census.RootElement.GetProperty("IndexPath").GetString()!;
using(var input=File.OpenRead(indexPath))
 if(Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant()!=IndexSha)throw new InvalidDataException("Exact index mismatch");
var volumes=census.RootElement.GetProperty("Volumes").EnumerateArray().ToDictionary(v=>v.GetProperty("Package").GetInt32(),v=>v.Clone());
var rows=File.ReadLines(Path.Combine(args[0],"resources.csv")).Skip(1).Select(s=>s.Split(',')).Where(r=>r[8]=="Valid").ToArray();
var targets=rows.Select(r=>new MovieArchiveTarget(IndexSha,long.Parse(r[0]),uint.Parse(r[1]),uint.Parse(r[3]))).ToArray();
foreach(var ordinal in new[]{9187,9190})
{
 var row=rows.Single(r=>int.Parse(r[0])==ordinal);var v=volumes[int.Parse(row[4])];
 var path=v.GetProperty("FilePath").GetString()!;
 if(Path.GetDirectoryName(path)!=Path.GetDirectoryName(indexPath)||Path.GetFileName(path)!=v.GetProperty("RelativeName").GetString())throw new InvalidDataException("Unexpected volume");
 using var stream=File.OpenRead(path);if(stream.Length!=v.GetProperty("Stamp").GetProperty("Length").GetInt64())throw new InvalidDataException("Volume length mismatch");
 var offset=long.Parse(row[5]);var length=int.Parse(row[6]);
 if(offset<0||length<0||length>MovieTimelineReader.MaximumInputBytes||offset>stream.Length-length)throw new InvalidDataException("Invalid resource extent");
 stream.Position=offset;var bytes=new byte[length];stream.ReadExactly(bytes);
 var result=reader.Decode(uint.Parse(row[1]),bytes,282);
 Check(result.ListEnd==1268&&result.ListOffset==330&&result.Actions.Count==3,$"actual movie {ordinal} contiguous end");
 var links=result.Actions.Where(a=>a.AnimationReference is not null).Select(a=>MovieTimelineReader.ResolveAnimation(a.AnimationReference!.Value,IndexSha,targets)).ToArray();
 Check(links.Length==2&&links.All(l=>l.Status==MovieReferenceStatus.Unique)&&links.Select(l=>l.Candidates.Single().Ordinal).SequenceEqual(new long[]{9161,9188}),$"actual movie {ordinal} typed links");
 Check(result.Actions[2].StoredDuration is null&&result.Actions[2].StoredEnd==-1,$"actual movie {ordinal} sentinel kept");
 Console.WriteLine(JsonSerializer.Serialize(new {ordinal,result.ListOffset,result.ListEnd,result.ListSha256,actions=result.Actions.Select(a=>new {a.ClassId,a.NativeClass,a.StoredStart,a.StoredEnd,a.StoredDuration,reference=a.AnimationReference}),targets=links.Select(l=>l.Candidates.Single().Ordinal)}));
}
