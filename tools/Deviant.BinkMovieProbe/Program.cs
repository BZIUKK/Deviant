using Deviant.Archives;
using Deviant.Browser;
using Deviant.Core;
using System.Buffers.Binary;
using System.Security.Cryptography;

int checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
void Word(byte[] h,int at,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at),value);
(byte[] Header,ResourceRecord Row) Fixture(uint version,byte flag,bool trailer)
{
    var h=new byte[512];var name="TEST_VIDEO"u8.ToArray();
    var offset=version==1?137+22-flag+name.Length:137+18-flag;
    const uint binkLength=1000;int length=offset+(int)binkLength+(trailer?5:0);
    "QZIP\0DC_INFO "u8.CopyTo(h); Word(h,13,3);Word(h,17,16);Word(h,25,1);Word(h,29,20001);Word(h,33,17);
    "DC_DATA "u8.CopyTo(h.AsSpan(37));Word(h,45,23);Word(h,49,(uint)(length-53));
    Word(h,53,(uint)(offset-105));h[57]=1;Word(h,58,1); // native v23 52-byte wrapper
    Word(h,105,3);"COM_CONT"u8.CopyTo(h.AsSpan(109));Word(h,117,6);
    "LOADCONT"u8.CopyTo(h.AsSpan(125));Word(h,133,2);"VIDEORES"u8.CopyTo(h.AsSpan(137));Word(h,145,version);h[149]=flag;
    if(version==1){Word(h,150,(uint)name.Length);name.CopyTo(h,154);}
    "KB2j"u8.CopyTo(h.AsSpan(offset));Word(h,offset+4,binkLength-8);Word(h,offset+8,120);Word(h,offset+20,1920);Word(h,offset+24,1080);Word(h,offset+28,30);Word(h,offset+32,1);
    return(h,new(0,29,1,123,0,0,length,(uint)length,"fixture.dat"));
}
foreach(uint version in new[]{0u,1u}) foreach(byte flag in new byte[]{0,1}) foreach(bool trailer in new[]{false,true})
{
    var (h,row)=Fixture(version,flag,trailer);
    var m=BinkMovieCatalog.ReadPrefix(row,h);
    Check(m is not null && m.Duration==4 && m.NativeId==17 && m.PayloadLength==1000 && m.StoredName==(version==1?"TEST_VIDEO":null),"Valid profile");
    // A harmless unqualified metadata byte must not invalidate a proved extent.
    h[104]=37;Check(BinkMovieCatalog.ReadPrefix(row,h)==m,"Unknown wrapper byte preserved");
    h[104]=0;
}
{
    var (h,row)=Fixture(1,0,false);var m=BinkMovieCatalog.ReadPrefix(row,h)!;
    Check(BinkMovieCatalog.ReadPrefix(row with{Type=2033},h)==null,"Wrong type");
    Check(BinkMovieCatalog.ReadPrefix(row,h.AsSpan(0,150))==null,"Truncated prefix");
    Check(BinkMovieCatalog.ReadPrefix(row with{StoredSize=row.StoredSize-1},h)==null,"Inconsistent record extent");
    Word(h,m.PayloadOffset+4,uint.MaxValue);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Oversized payload");
    Word(h,m.PayloadOffset+4,992);Word(h,m.PayloadOffset+32,0);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Invalid frame-rate divisor");
    Word(h,m.PayloadOffset+32,1);Word(h,150,600);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Malformed name extent");
    Word(h,150,10);Word(h,29,2013);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Unrelated native member");
}
Console.WriteLine($"{checks} synthetic movie-prefix gates passed");
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);
var movies=await BinkMovieCatalog.DiscoverAsync(snapshot);
Check(movies.Count==74 && movies.Count(m=>m.StoredName is not null)==51 && movies.All(m=>m.Signature=="KB2j"),$"Unexpected inventory: {movies.Count}");
var movie=movies.Single(m=>m.Record.Ordinal==368137);
using var data=new MemoryStream();await BinkMovieCatalog.ExtractAsync(snapshot,movie,data);
Check(data.Length==88248 && Convert.ToHexString(SHA256.HashData(data.ToArray()))=="EE8BFF6D52A2BF81CB98CFC06B2BCDF0404D9B93E36E6DE275ADE83F1C2E7E37","Exact extent extraction");
using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{await BinkMovieCatalog.ExtractAsync(snapshot,movie,Stream.Null,cancel.Token);throw new Exception("Cancelled source read admitted");}catch(OperationCanceledException){checks++;}}
try{await BinkMovieCatalog.ExtractAsync(snapshot,movie with{PayloadOffset=movie.PayloadOffset+1},Stream.Null);throw new Exception("Altered candidate admitted");}catch(InvalidDataException){checks++;}
Console.WriteLine($"{checks} total gates: 74 movies, 51 named, exact smallest extract {data.Length} bytes; total {movies.Sum(m=>m.PayloadLength)}");
