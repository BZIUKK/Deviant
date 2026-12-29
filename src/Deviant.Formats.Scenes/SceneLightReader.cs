using System.Buffers.Binary;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;
public enum LightStoredKind { Float32,UInt32,Byte }
public sealed record LightStoredField(string Name,LightStoredKind Kind,uint Raw,DecodedExtent Extent){public float? Float=>Kind==LightStoredKind.Float32?BitConverter.UInt32BitsToSingle(Raw):null;}
public sealed record LightStoredReference(uint Type,uint Id,DecodedExtent Extent);
public sealed record SceneLightProfile(ResourceIdentity Identity,SourceRevision Revision,uint NativeType,uint NativeId,string Name,DecodedExtent NameExtent,
    ReadOnlyMemory<byte> RawName,string SubclassTag,uint SubclassVersion,bool SubclassQualified,DecodedExtent BaseExtent,DecodedExtent SubclassExtent,
    IReadOnlyList<LightStoredField> Fields,LightStoredReference Reference,DecodedExtent UnknownExtent,ReadOnlyMemory<byte> UnknownBytes);

/// <summary>LIGHTABC v25 and exact four native light subclasses. Read-only stored values; no unit conversion,
/// shadow renderer inference, asset execution or scene-specific name matching. Callback-derived conditional framing.</summary>
public static class SceneLightReader
{
    public static bool IsLightType(uint type)=>type is 2048 or 2049 or 2050 or 2178;
    public const uint BaseVersion=25;public const int MaximumName=4096;
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static bool HasConditionalTextureValues(uint type,uint id)=>type!=0&&type!=uint.MaxValue&&id!=0;
    public static (string Tag,uint Version) ExpectedSubclass(uint type)=>type switch{2048=>("SPTLIGHT",33),2049=>("PTLIGHT_",28),2050=>("DIRLIGHT",30),2178=>("PRJLIGHT",8),_=>throw new InvalidDataException("Unknown numeric light class.")};
    public static async Task<long?> LocateSubclassAsync(long bodyAt,long bodyLength,Func<long,int,CancellationToken,Task<byte[]>> read,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(bodyAt<0||bodyLength<116||bodyAt>long.MaxValue-bodyLength)return null;
        var pair=await read(bodyAt+70,8,token).ConfigureAwait(false);if(pair.Length!=8)return null;
        long nameAt=112+(HasConditionalTextureValues(Word(pair,0),Word(pair,4))?16:0);if(nameAt>bodyLength-4)return null;
        var length=await read(bodyAt+nameAt,4,token).ConfigureAwait(false);if(length.Length!=4)return null;uint n=Word(length,0);
        if(n>MaximumName||nameAt+4L+n>bodyLength-12)return null;return nameAt+4L+n;
    }
    public static SceneLightProfile Read(NativeObjectFrame frame,SourceRevision revision,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(frame);ArgumentNullException.ThrowIfNull(revision);token.ThrowIfCancellationRequested();var raw=frame.RawPayload;var container=frame.PayloadExtent.Container;
        if(frame.Identity.IndexContentId!=revision.IndexContentId||frame.Identity.MemberPath is null||container.MemberPath is not null||container.IndexContentId!=frame.Identity.IndexContentId||container.Ordinal!=frame.Identity.Ordinal||
            frame.PayloadExtent.Length!=raw.Length||frame.PayloadExtent.Offset<0||frame.PayloadExtent.Offset>long.MaxValue-raw.Length||raw.Length>1024*1024)
            throw new InvalidDataException("Invalid light source extent or revision.");
        if(!IsLightType(frame.NativeType)||frame.ClassCount!=5||!new SceneEntityReader().TryRead(frame,out var entity,out _,token)||entity is null)throw new InvalidDataException("Unqualified light numeric class or parent chain.");
        int at=entity.NextClassOffset;Require(12);if(!raw.Span.Slice(at,8).SequenceEqual("LIGHTABC"u8)||Word(raw.Span,at+8)!=BaseVersion)throw new InvalidDataException("Unsupported LIGHTABC version.");at+=12;int start=at;var fields=new List<LightStoredField>();
        for(int i=0;i<3;i++)B($"Raw base byte +{i}");uint baseFlags=U("Raw base flags word");for(int i=7;i<18;i++)B($"Raw base byte +{i}");U("Raw base word +18");
        F("Color R");F("Color G");F("Color B");F("Intensity");F("Raw light data 0x58");F("Raw light data 0x5C");F("Raw 0x238");F("Raw stored float +50");F("Radius");F("Raw 0x23C");F("Raw 0x240");F("Raw light data 0x74");
        if(at-start!=70)throw new InvalidDataException("Light base field layout disagrees with reference window.");int refAt=at;uint type=U32(),id=U32();var reference=new LightStoredReference(type,id,At(refAt,8));
        if(HasConditionalTextureValues(type,id))for(int i=0;i<4;i++)F($"Raw referenced values 0x{0x1b0+4*i:X}");
        F("Raw post-reference float 0");F("Raw post-reference float 1");F("ShadowAttenuationFar");F("Raw light data 0x78");B("Raw 0x1EE");F("Raw light data 0x68");F("Raw light data 0x6C");F("Raw light data 0x70");B("Raw additional flag");U("Raw 0x1C0");
        uint nameLength=U32();if(nameLength>MaximumName)throw new InvalidDataException("Light name exceeds bound.");int nameAt=at;Require((int)nameLength);var nameBytes=raw.Slice(at,(int)nameLength);at+=(int)nameLength;string name;
        try{name=Utf8.GetString(nameBytes.Span);}catch(DecoderFallbackException){name="<unqualified name bytes>";}
        var baseEnd=at;Require(12);string tag=Encoding.ASCII.GetString(raw.Span.Slice(at,8));uint version=Word(raw.Span,at+8);at+=12;int subAt=at;
        bool qualified=(tag,version)==ExpectedSubclass(frame.NativeType);
        if(qualified)
        {
            switch(frame.NativeType)
            {
                case 2048:
                    for(int i=0;i<8;i++)F($"Raw SPTLIGHT 0x{0x4d0+4*i:X}");B("Raw SPTLIGHT 0x7A4");F("Raw SPTLIGHT 0x7A8");F("Raw SPTLIGHT 0x7AC");F("Raw SPTLIGHT 0x7B0");break;
                case 2049:B("Raw PTLIGHT face flags 0x4E0");F("Raw PTLIGHT 0x4D0");F("Raw PTLIGHT 0x4D4");break;
                case 2050:
                    if((baseFlags&2)==0)break; // 271a04 stores base word to light+80; 268eeb/268ef2 tests bit 1.
                    uint count=U("Shadow split count");if(count>64||count>(raw.Length-at-13)/4)throw new InvalidDataException("Directional shadow split count exceeds bounds.");
                    F("LightFar");F("Raw DIRLIGHT 0x564");F("Raw DIRLIGHT 0x568");for(int i=0;i<count;i++)F($"Raw split[{i}]");B("Raw DIRLIGHT 0x52D");break;
                case 2178:
                    F("ProjectionWidth");F("ProjectionHeight");F("ProjectionPenumbraWidth");F("ProjectionPenumbraHeight");F("Raw PRJLIGHT 0x4D8");F("ProjectionFar");
                    for(int i=0;i<5;i++)F($"Raw PRJLIGHT 0x{0x4e4+4*i:X}");break;
            }
        }
        token.ThrowIfCancellationRequested();return new(frame.Identity,revision,frame.NativeType,frame.NativeId,name,At(nameAt,(int)nameLength),nameBytes,tag,version,qualified,At(start,baseEnd-start),At(subAt,at-subAt),fields.AsReadOnly(),reference,At(at,raw.Length-at),raw[at..]);
        DecodedExtent At(int offset,int length)=>new(container,checked(frame.PayloadExtent.Offset+offset),length);
        void Require(int length){if(length<0||at>raw.Length-length)throw new InvalidDataException($"Truncated required LIGHTABC field at +{at}.");}
        uint U32(){Require(4);uint v=Word(raw.Span,at);at+=4;return v;}
        uint U(string label){int n=at;uint v=U32();fields.Add(new(label,LightStoredKind.UInt32,v,At(n,4)));return v;}
        void F(string label){int n=at;fields.Add(new(label,LightStoredKind.Float32,U32(),At(n,4)));}
        void B(string label){int n=at;Require(1);fields.Add(new(label,LightStoredKind.Byte,raw.Span[at++],At(n,1)));}
    }
    private static uint Word(ReadOnlySpan<byte> bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
