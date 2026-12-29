using System.Buffers.Binary;
using Deviant.Assets;

namespace Deviant.Formats.Animation;
public sealed record AnimationPrimaryTrackKeys(ResourceIdentity Identity,SourceRevision Revision,DecodedExtent DataExtent,DecodedExtent PrimaryTableExtent,
    uint SerializedFlags,IReadOnlyList<uint> Keys,ReadOnlyMemory<byte> PrimaryTrackFlags)
{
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
        token.ThrowIfCancellationRequested();
        return new(identity,revision,new(identity,bodyAt,end-bodyAt),new(identity,keysAt,primary*8L),flags,Array.AsReadOnly(keys),perTrack);
        void Skip(long length){token.ThrowIfCancellationRequested();if(length<0||length>end-at)throw new InvalidDataException("Animation metadata table exceeds declared frame.");at+=length;}
        void SkipTable(uint count,int stride){if(count>MaximumTableRows)throw new InvalidDataException("Animation metadata table count exceeds bound.");Skip((long)count*stride);}
        async Task<uint> ReadWord()=>Word(await Read(4).ConfigureAwait(false),0);
        async Task<byte[]> Read(int length){token.ThrowIfCancellationRequested();long start=at;Skip(length);var b=await read(start,length,token).ConfigureAwait(false);if(b.Length!=length)throw new InvalidDataException("Short animation metadata read.");return b;}
    }
    private static uint Word(ReadOnlySpan<byte> bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
