using System.Buffers.Binary;
using Deviant.Assets;

namespace Deviant.Formats.Animation;
public sealed record AnimationExternalReferenceMetadata(DecodedExtent ReferenceExtent,uint Word0,uint NameHash,uint Word2,string StoredText,
    ushort SentinelWord,ushort ConstantIndex,byte SentinelFlag,DecodedExtent ConstantExtent,ReadOnlyMemory<byte> ConstantVectors);

public sealed record AnimationPrimaryTrackKeys(ResourceIdentity Identity,SourceRevision Revision,DecodedExtent DataExtent,DecodedExtent PrimaryTableExtent,
    uint SerializedFlags,IReadOnlyList<uint> Keys,ReadOnlyMemory<byte> PrimaryTrackFlags)
{
    public AnimationExternalReferenceMetadata? ExternalReference {get;init;}
    public bool HasQualifiedTrackFlags=>PrimaryTrackFlags.Length==Keys.Count;
}

/// <summary>Bounded ANIMDATA v14 variant2 primary-key metadata only; exact framed prefix and counted optional tables.
/// Does not read curve streams or assert animation sampling support.</summary>
public static class AnimationPrimaryTrackKeyReader
{
    public const int MaximumKeys=8192,MaximumTableRows=65536;
    public static async Task<AnimationPrimaryTrackKeys> ReadAsync(ResourceIdentity identity,SourceRevision revision,uint type,long total,
        Func<long,int,CancellationToken,Task<byte[]>> read,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(type!=AnimationDataReader.ResourceType||identity.MemberPath is not null||identity.IndexContentId!=revision.IndexContentId||
            total<48||total>AnimationDataReader.MaximumResourceBytes)throw new InvalidDataException("Animation track source extent or revision unsupported.");
        long at=0,end=total,bodyAt=0;
        foreach(var (tag,version) in new[]{("COM_CONT",6u),("LOADCONT",2u),("ANIMDATA",14u)})
        {
            var h=await Read(16).ConfigureAwait(false);
            if(!h.AsSpan(0,8).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(tag))||Word(h,8)!=version)throw new InvalidDataException($"Unsupported animation {tag} frame.");
            uint length=Word(h,12);if(length>end-at)throw new InvalidDataException("Animation frame exceeds source.");
            if(tag=="ANIMDATA"){bodyAt=at;if(at+length!=total)throw new InvalidDataException("Animation frame endpoint differs.");end=at+length;}
            else Skip(length);
        }
        var prefix=await Read(28).ConfigureAwait(false);
        if(Word(prefix,0)!=2)throw new InvalidDataException("ANIMDATA variant unsupported.");
        uint gate4=Word(prefix,4),gate8=Word(prefix,8),flags=Word(prefix,12),primary=Word(prefix,20),secondary=0;
        if(primary is 0 or >MaximumKeys)throw new InvalidDataException("Primary key count outside metadata bound.");
        if((flags&0x400)!=0){secondary=await ReadWord().ConfigureAwait(false);if(secondary>MaximumTableRows)throw new InvalidDataException("Secondary key count exceeds bound.");}
        if(gate4 is 0 or uint.MaxValue||gate8==0){uint n=await ReadWord().ConfigureAwait(false);SkipTable(n,(flags&0x80)!=0?12:8);}
        if((flags&0x4000)!=0){uint n=await ReadWord().ConfigureAwait(false);SkipTable(n,12);}
        if((flags&0x40)==0)throw new InvalidDataException("No qualified primary track key table.");
        long keysAt=at;var rows=await Read(checked((int)primary*8)).ConfigureAwait(false);var keys=new uint[primary];
        for(int i=0;i<keys.Length;i++){token.ThrowIfCancellationRequested();keys[i]=Word(rows,i*8);}
        SkipTable(secondary,8);if((flags&0x100)!=0){uint n=await ReadWord().ConfigureAwait(false);SkipTable(n,12);}
        byte[] perTrack=[];
        if(gate4 is not (0 or uint.MaxValue)&&gate8!=0&&(flags&0x9000)==0&&(flags&2)!=0)
        {
            if((flags&0x2000)!=0)Skip(5);
            perTrack=await Read((int)primary).ConfigureAwait(false);Skip(secondary);
        }
        // Optional observed external-reference profile. Keep the original keys and
        // unqualified stream flags even when the extra metadata has exact framing.
        AnimationExternalReferenceMetadata? external=null;
        if(gate4 is not (0 or uint.MaxValue)&&gate8!=0&&flags is 0x7ACE or 0x7ECE&&
            keys[^1]==uint.MaxValue&&keys.Count(k=>k==uint.MaxValue)==1)
        {
            try
            {
                long start=at;uint w0=await ReadWord().ConfigureAwait(false),hash=await ReadWord().ConfigureAwait(false),w2=await ReadWord().ConfigureAwait(false);
                uint length=await ReadWord().ConfigureAwait(false);
                if(length is <2 or >512)throw new InvalidDataException("External name extent unsupported.");
                var name=await Read((int)length).ConfigureAwait(false);
                long referenceEnd=at;
                if(w0!=1||w2!=0||name[^1]!=(byte)';'||name.Take(name.Length-1).Any(b=>b<32||b>126||b==(byte)';')||Crc32(name.AsSpan(0,name.Length-1))!=hash)
                    throw new InvalidDataException("External reference tuple or literal unsupported.");
                var height=await Read(5).ConfigureAwait(false);
                if(!float.IsFinite(BitConverter.Int32BitsToSingle((int)Word(height,1))))throw new InvalidDataException("External profile scalar nonfinite.");
                var trackFlags=await Read((int)primary).ConfigureAwait(false);Skip(secondary);
                ushort sentinelWord=BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(rows.Length-4)),constantIndex=BinaryPrimitives.ReadUInt16LittleEndian(rows.AsSpan(rows.Length-2));
                if(sentinelWord!=0||trackFlags[^1]!=0x90)throw new InvalidDataException("External sentinel row unsupported.");
                uint constantCount=await ReadWord().ConfigureAwait(false);
                if(constantCount>MaximumTableRows||constantIndex+3u>constantCount||constantCount*16L>end-at)throw new InvalidDataException("External constant table exceeds bound.");
                long constantsAt=at;Skip(constantIndex*16L);long vectorAt=at;var vectors=await Read(48).ConfigureAwait(false);
                // Exact identity Q/T/S profile observed in the native records; the
                // auxiliary fourth scale lane is retained, not interpreted as scale.
                for(int i=0;i<12;i++)
                {float v=BitConverter.Int32BitsToSingle((int)Word(vectors,i*4));if(!float.IsFinite(v)||(i!=11&&v!=(i is 3 or 8 or 9 or 10?1f:0f)))throw new InvalidDataException("External sentinel constants unsupported.");}
                Skip(constantsAt+constantCount*16L-at);
                external=new(new(identity,start,referenceEnd-start),w0,hash,w2,System.Text.Encoding.ASCII.GetString(name),sentinelWord,constantIndex,trackFlags[^1],new(identity,vectorAt,48),vectors);
            }
            catch(InvalidDataException e)when(!e.Message.Contains("census cap",StringComparison.Ordinal)){/* Optional unsupported fields do not erase exact primary keys. */}
        }
        token.ThrowIfCancellationRequested();
        return new(identity,revision,new(identity,bodyAt,end-bodyAt),new(identity,keysAt,primary*8L),flags,Array.AsReadOnly(keys),perTrack){ExternalReference=external};
        void Skip(long length){token.ThrowIfCancellationRequested();if(length<0||length>end-at)throw new InvalidDataException("Animation metadata table exceeds declared frame.");at+=length;}
        void SkipTable(uint count,int stride){if(count>MaximumTableRows)throw new InvalidDataException("Animation metadata table count exceeds bound.");Skip((long)count*stride);}
        async Task<uint> ReadWord()=>Word(await Read(4).ConfigureAwait(false),0);
        async Task<byte[]> Read(int length){token.ThrowIfCancellationRequested();long start=at;Skip(length);var b=await read(start,length,token).ConfigureAwait(false);if(b.Length!=length)throw new InvalidDataException("Short animation metadata read.");return b;}
    }
    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {uint crc=uint.MaxValue;foreach(byte b in bytes){crc^=b;for(int bit=0;bit<8;bit++)crc=(crc>>1)^((crc&1)!=0?0xEDB88320u:0u);}return ~crc;}
    private static uint Word(ReadOnlySpan<byte> bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
