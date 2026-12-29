using System.Buffers.Binary;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Narrative;
public sealed record CameraBankCommonReference(uint Type,uint Id,byte Trailer,DecodedExtent Extent);
public sealed record CameraBankStoredPair(uint Type,uint Id,DecodedExtent Extent);
public sealed record CameraBankFirstZone(string Name,DecodedExtent NameExtent,byte SafeLoadRaw,uint ScriptRawWord,CameraBankStoredPair StoredMPAReference,DecodedExtent PrefixExtent,DecodedExtent RemainingUnknown);
public sealed record CameraSystemBankHeader(ResourceIdentity Identity,SourceRevision Revision,uint Version,DecodedExtent CommonExtent,
    IReadOnlyList<CameraBankCommonReference> CommonReferences,DecodedExtent LoadExtent,DecodedExtent BankExtent,ulong RawWord290,uint? RawWord2A0,
    int DeclaredZoneEntries,DecodedExtent CountExtent,uint? FirstObjectType,uint? FirstObjectClassCount,DecodedExtent? FirstObjectHeader,
    DecodedExtent UnqualifiedNestedPayload,DecodedExtent TrailingExtent){public CameraBankFirstZone? FirstZone{get;init;}public string? FirstZoneDiagnostic{get;init;}}

/// <summary>Metadata-only camera-system bank profile. Does not decode nested unframed objects, resolve TagExpression,
/// identify scene cameras or assert runtime behavior. Raw extents retain access to the source bytes.</summary>
public static class CameraSystemBankReader
{
    public const uint NativeType=4254,CameraZoneType=4203;
    public const int MaximumCommonReferences=4096,MaximumZoneEntries=100_000,MaximumPrefix=16+4+9*MaximumCommonReferences+16+16+24;
    public static CameraSystemBankHeader Read(uint type,ResourceIdentity identity,SourceRevision revision,long storedLength,
        ReadOnlySpan<byte> bytes,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();ArgumentNullException.ThrowIfNull(identity);ArgumentNullException.ThrowIfNull(revision);
        if(type!=NativeType||identity.MemberPath is not null||identity.IndexContentId!=revision.IndexContentId||
           storedLength<52||bytes.Length>storedLength||bytes.Length>MaximumPrefix)throw new InvalidDataException("Invalid camera-system bank source extent or revision.");
        var common=Header(bytes,storedLength,0,"COM_CONT"u8,6);
        if(common.Length<4||common.Length>4+9L*MaximumCommonReferences)throw new InvalidDataException("Camera bank common reference extent exceeds bound.");
        uint rawCount=Word(bytes,16);if(rawCount>MaximumCommonReferences)throw new InvalidDataException("Camera bank common reference count exceeds bound.");int count=(int)rawCount;
        if(common.Length!=4L+9L*count)throw new InvalidDataException("Camera bank common reference count disagrees with extent.");
        var list=new CameraBankCommonReference[count];
        for(int i=0;i<count;i++){token.ThrowIfCancellationRequested();int pos=20+i*9;Require(bytes,pos,9);list[i]=new(Word(bytes,pos),Word(bytes,pos+4),bytes[pos+8],At(pos,9));}
        int at=checked((int)(16+common.Length));var load=Header(bytes,storedLength,at,"LOADCONT"u8,2);
        if(load.Length!=0)throw new InvalidDataException("Unqualified camera bank LOADCONT payload.");
        int bankAt=at+16;Require(bytes,bankAt,16);uint version=Word(bytes,bankAt+8);
        if(version is not (9 or 11))throw new InvalidDataException($"Unsupported camera-system bank version {version}.");
        var bank=Header(bytes,storedLength,bankAt,"CSB_CHK_"u8,version);int body=bankAt+16;
        int countAt=body+(version==9?8:12);if(bank.Length<(version==9?12:16))throw new InvalidDataException("Truncated camera bank required collection prefix.");
        Require(bytes,body,version==9?12:16);ulong raw290=BinaryPrimitives.ReadUInt64LittleEndian(bytes[body..]);uint? raw2A0=version==11?Word(bytes,body+8):null;
        uint zones=Word(bytes,countAt);if(zones>MaximumZoneEntries)throw new InvalidDataException("Camera bank zone collection count exceeds bound.");
        int nestedAt=countAt+4;uint? firstType=null,firstClasses=null;DecodedExtent? firstHeader=null;long end=body+bank.Length;
        if(zones!=0){if(nestedAt>end-8)throw new InvalidDataException("Truncated first declared camera bank object header.");Require(bytes,nestedAt,8);
            firstType=Word(bytes,nestedAt);firstClasses=Word(bytes,nestedAt+4);
            if(firstType==0||firstClasses is <1 or >64)throw new InvalidDataException("Unqualified first camera bank object header.");
            firstHeader=At(nestedAt,8);}
        token.ThrowIfCancellationRequested();
        CameraBankFirstZone? firstZone=null;string? firstDiagnostic=null;
        if(firstType==CameraZoneType&&firstClasses==9)try{firstZone=ReadFirstZone(bytes,identity,nestedAt,end,token);}catch(InvalidDataException e){firstDiagnostic=e.Message;}
        return new(identity,revision,version,At(0,16+common.Length),Array.AsReadOnly(list),At(at,16),At(bankAt,16+bank.Length),raw290,raw2A0,(int)zones,At(countAt,4),
            firstType,firstClasses,firstHeader,At(nestedAt,end-nestedAt),At(end,storedLength-end)){FirstZone=firstZone,FirstZoneDiagnostic=firstDiagnostic};
        DecodedExtent At(long offset,long length)=>new(identity,offset,length);
    }
    private static CameraBankFirstZone ReadFirstZone(ReadOnlySpan<byte> data,ResourceIdentity identity,int start,long end,CancellationToken token)
    {
        int at=start+8;Tag(data,ref at,end,"COM_CONT"u8,6);uint refs=BoundedWord(data,ref at,end);
        if(refs>MaximumCommonReferences)throw new InvalidDataException("Unqualified first-zone common reference count.");
        RequireZone(data,at,checked((int)refs*9),end);at+=checked((int)refs*9);
        Tag(data,ref at,end,"LOADCONT"u8,2);Tag(data,ref at,end,"SFE_LOAD"u8,2);RequireZone(data,at,1,end);byte safe=data[at++];
        Tag(data,ref at,end,"SCPT_DAT"u8,2);uint n=BoundedWord(data,ref at,end);
        if(n>4096)throw new InvalidDataException("Unqualified first-zone name count.");RequireZone(data,at,(int)n,end);int nameAt=at;string name;
        try{name=new UTF8Encoding(false,true).GetString(data.Slice(at,(int)n));}catch(DecoderFallbackException){throw new InvalidDataException("Unqualified first-zone name encoding.");}
        at+=(int)n;uint word=BoundedWord(data,ref at,end);Tag(data,ref at,end,"MPA_CHK_"u8,2);int pairAt=at;uint type=BoundedWord(data,ref at,end),id=BoundedWord(data,ref at,end);
        Tag(data,ref at,end,"SENT_CHK"u8,16);token.ThrowIfCancellationRequested();
        return new(name,new(identity,nameAt,n),safe,word,new(type,id,new(identity,pairAt,8)),new(identity,start,at-start),new(identity,at,end-at));
    }
    private static void Tag(ReadOnlySpan<byte> data,ref int at,long end,ReadOnlySpan<byte> tag,uint version)
    {RequireZone(data,at,12,end);if(!data.Slice(at,8).SequenceEqual(tag)||Word(data,at+8)!=version)throw new InvalidDataException($"Unsupported first-zone class at +{at}.");at+=12;}
    private static uint BoundedWord(ReadOnlySpan<byte> data,ref int at,long end){RequireZone(data,at,4,end);uint v=Word(data,at);at+=4;return v;}
    private static void RequireZone(ReadOnlySpan<byte> data,int at,int n,long end)
    {if(at>end-n)throw new InvalidDataException("First-zone prefix exceeds declared bank extent.");Require(data,at,n);}
    private static (long Length,uint Version) Header(ReadOnlySpan<byte> bytes,long total,int at,ReadOnlySpan<byte> tag,uint version)
    {
        Require(bytes,at,16);if(!bytes.Slice(at,8).SequenceEqual(tag)||Word(bytes,at+8)!=version)throw new InvalidDataException($"Unsupported camera bank header at +{at}.");
        uint length=Word(bytes,at+12);if(at+16L+length>total)throw new InvalidDataException($"Camera bank declared extent at +{at} exceeds source.");
        return(length,version);
    }
    private static uint Word(ReadOnlySpan<byte> bytes,int at){Require(bytes,at,4);return BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);}
    private static void Require(ReadOnlySpan<byte> bytes,int at,int length){if(at<0||length<0||at>bytes.Length-length)throw new InvalidDataException($"Truncated camera bank prefix at +{at}.");}
}
