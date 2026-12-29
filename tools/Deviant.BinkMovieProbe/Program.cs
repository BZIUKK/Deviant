using Deviant.Archives;
using Deviant.Browser;
using Deviant.Core;
using System.Buffers.Binary;
using System.Security.Cryptography;

int checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
void Word(byte[] h,int at,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(at),value);
(byte[] Header,ResourceRecord Row) Fixture(uint version,byte flag,bool split)
{
    var h=new byte[2048];var name="TEST_VIDEO"u8.ToArray();
    var offset=version==1?137+22-flag+name.Length:137+18-flag;
    const uint binkLength=2000,frames=120;
    uint tracks=split?6u:0u;
    int table=48+12*(int)tracks, header=table+4*((int)frames+1);
    int length=offset+(int)binkLength+(split?5:0);
    int metadataEnd=split?offset+header+5:offset;
    "QZIP\0DC_INFO "u8.CopyTo(h); Word(h,13,3);Word(h,17,16);Word(h,25,1);Word(h,29,20001);Word(h,33,17);
    "DC_DATA "u8.CopyTo(h.AsSpan(37));Word(h,45,23);Word(h,49,(uint)(length-53));
    Word(h,53,(uint)(metadataEnd-105));h[57]=1;Word(h,58,1); // native v23 52-byte wrapper
    Word(h,105,3);"COM_CONT"u8.CopyTo(h.AsSpan(109));Word(h,117,6);
    "LOADCONT"u8.CopyTo(h.AsSpan(125));Word(h,133,2);"VIDEORES"u8.CopyTo(h.AsSpan(137));Word(h,145,version);h[149]=flag;
    if(version==1){Word(h,150,(uint)name.Length);name.CopyTo(h,154);}
    "KB2j"u8.CopyTo(h.AsSpan(offset));Word(h,offset+4,binkLength-8);Word(h,offset+8,frames);Word(h,offset+20,1920);Word(h,offset+24,1080);Word(h,offset+28,30);Word(h,offset+32,1);Word(h,offset+40,tracks);
    for(int i=0;i<=frames;i++)
    {
        var pos=(uint)header+(((binkLength-(uint)header)*(uint)i/frames)&~1u);
        Word(h,offset+table+i*4,pos|(i==0?1u:0u));
    }
    if(split)new byte[]{0,0,0x80,0x3F,0}.CopyTo(h,offset+header);
    return(h,new(0,29,1,123,0,0,length,(uint)(length-metadataEnd),"fixture.dat"));
}
bool IndexValid(byte[] h,BinkMovie m)=>BinkMovieCatalog.ValidateFrameIndex(m,h.AsSpan(m.PayloadOffset+m.FrameTableOffset,m.HeaderLength-m.FrameTableOffset+m.MetadataSuffixLength));
foreach(uint version in new[]{0u,1u}) foreach(byte flag in new byte[]{0,1}) foreach(bool split in new[]{false,true})
{
    var (h,row)=Fixture(version,flag,split);
    var m=BinkMovieCatalog.ReadPrefix(row,h);
    Check(m is not null && m.Duration==4 && m.NativeId==17 && m.PayloadLength==2000 && m.StoredName==(version==1?"TEST_VIDEO":null) &&
        m.MetadataSuffixLength==(split?5:0) && m.AudioTracks==(split?6u:0u),"Valid direct/split profile");
    Check(IndexValid(h,m!),"Valid complete frame table");
    // Harmless unqualified wrapper byte does not invalidate a proved extent.
    h[104]=37;Check(BinkMovieCatalog.ReadPrefix(row,h)==m,"Unknown wrapper byte preserved");
    h[104]=0;
}
{
    var (h,row)=Fixture(1,0,false);var m=BinkMovieCatalog.ReadPrefix(row,h)!;
    Check(BinkMovieCatalog.ReadPrefix(row with{Type=2033},h)==null,"Wrong type");
    Check(BinkMovieCatalog.ReadPrefix(row,h.AsSpan(0,150))==null,"Truncated prefix");
    Check(BinkMovieCatalog.ReadPrefix(row with{StoredSize=row.StoredSize-1},h)==null,"Inconsistent record extent");
    Word(h,m.PayloadOffset+4,uint.MaxValue);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Oversized payload");
    Word(h,m.PayloadOffset+4,1992);Word(h,m.PayloadOffset+32,0);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Invalid frame-rate divisor");
    Word(h,m.PayloadOffset+32,1);Word(h,150,600);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Malformed name extent");
    Word(h,150,10);Word(h,29,2013);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Unrelated native member");
}
{
    var(h,row)=Fixture(1,0,true);var m=BinkMovieCatalog.ReadPrefix(row,h)!;
    int start=m.PayloadOffset+m.FrameTableOffset, end=m.PayloadOffset+m.HeaderLength;
    Check(IndexValid(h,m),"Valid six-track split");
    h[end+4]=1;Check(!IndexValid(h,m),"Unknown suffix rejected");h[end+4]=0;
    Check(!BinkMovieCatalog.ValidateFrameIndex(m,h.AsSpan(start,m.HeaderLength-m.FrameTableOffset+4)),"Truncated suffix rejected");
    Word(h,start,(uint)m.HeaderLength-2);Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Wrong first frame offset rejected");
    Word(h,start,(uint)m.HeaderLength|1u);Word(h,start+4,(uint)m.HeaderLength);Check(!IndexValid(h,m),"Non-increasing frame offset rejected");
    Word(h,start+4,(uint)m.HeaderLength+10);
    Word(h,end-4,(uint)m.PayloadLength-2);Check(!IndexValid(h,m),"Bad final extent rejected");
    Word(h,end-4,(uint)m.PayloadLength);Word(h,53,(uint)(end-105));Check(BinkMovieCatalog.ReadPrefix(row,h)==null,"Missing metadata suffix extent rejected");
    var (direct,directRow)=Fixture(0,1,false);var directMovie=BinkMovieCatalog.ReadPrefix(directRow,direct)!;
    Check(directMovie.MetadataSuffixLength==0&&IndexValid(direct,directMovie),"Direct layout never strips bytes");
}
Console.WriteLine($"{checks} synthetic movie-prefix/index gates passed");
if(args.Length==0)return;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);
var movies=await BinkMovieCatalog.DiscoverAsync(snapshot);
Check(movies.Count==74 && movies.Count(m=>m.StoredName is not null)==51 && movies.All(m=>m.Signature=="KB2j"),$"Unexpected inventory: {movies.Count}");
Check(movies.Count(m=>m.MetadataSuffixLength==5)==31 && movies.Count(m=>m.MetadataSuffixLength==0)==43,"Exact split census");
var movie=movies.Single(m=>m.Record.Ordinal==368137);
using var data=new MemoryStream();await BinkMovieCatalog.ExtractAsync(snapshot,movie,data);
Check(data.Length==88248 && Convert.ToHexString(SHA256.HashData(data.ToArray()))=="EE8BFF6D52A2BF81CB98CFC06B2BCDF0404D9B93E36E6DE275ADE83F1C2E7E37","Exact contiguous extraction, SHA unchanged");
using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{await BinkMovieCatalog.ExtractAsync(snapshot,movie,Stream.Null,cancel.Token);throw new Exception("Cancelled source read admitted");}catch(OperationCanceledException){checks++;}}
try{await BinkMovieCatalog.ExtractAsync(snapshot,movie with{PayloadOffset=movie.PayloadOffset+1},Stream.Null);throw new Exception("Altered candidate admitted");}catch(InvalidDataException){checks++;}
var affected=movies.Single(m=>m.Record.Ordinal==270828);
Check(affected is {NativeId:49,AudioTracks:6,HeaderLength:5944,MetadataSuffixLength:5,PayloadLength:120047600,FrameCount:1455},"Exact affected source metadata");
if(args.Length>1)
{
    string path=args[1];await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,128*1024,true))
        await BinkMovieCatalog.ExtractAsync(snapshot,affected,output);
    using var reader=new BinaryReader(File.OpenRead(path));Check(reader.BaseStream.Length==affected.PayloadLength,"Reconstructed logical extent");
    reader.BaseStream.Position=affected.FrameTableOffset;
    var offsets=Enumerable.Range(0,checked((int)affected.FrameCount+1)).Select(_=>reader.ReadUInt32()&~1u).ToArray();
    int packets=0;long audioBytes=0;
    for(int i=0;i<affected.FrameCount;i++)
    {
        reader.BaseStream.Position=offsets[i];
        for(int a=0;a<affected.AudioTracks;a++)
        {
            if(reader.BaseStream.Position>offsets[i+1]-4)throw new Exception("Truncated audio packet");
            uint size=reader.ReadUInt32();
            if(size>offsets[i+1]-reader.BaseStream.Position)throw new Exception($"Bad frame {i} audio packet {a}: {size}");
            if(i==0&&a==0)Check(size==0x3470,"Actual first audio packet now exact");
            reader.BaseStream.Position+=size;packets++;audioBytes+=size;
        }
        if(reader.BaseStream.Position>=offsets[i+1])throw new Exception("Missing video packet");
    }
    Check(packets==8730&&audioBytes>0,"All six-track packet boundaries and remaining video data validated");
    Console.WriteLine($"Affected exact corrected logical file: {reader.BaseStream.Length} bytes; {packets} audio packets, {audioBytes} audio bytes.");
}
Console.WriteLine($"{checks} total gates: 74 movies (43 contiguous, 31 split), 51 named; total {movies.Sum(m=>m.PayloadLength)}");
