using System.Buffers.Binary;
using System.Text;
using Deviant.Archives;
using Deviant.Core;
using Deviant.Formats.Containers;

namespace Deviant.Browser;

public sealed record BinkMovie(ResourceRecord Record, uint NativeId, string? StoredName, string Signature,
    int PayloadOffset, long PayloadLength, uint FrameCount, uint Width, uint Height, uint FpsNumerator, uint FpsDenominator, uint AudioTracks, int HeaderLength, int MetadataSuffixLength)
{
    public int FrameTableOffset => checked(48 + (int)AudioTracks * 12);
    public string Label => string.IsNullOrWhiteSpace(StoredName) ? $"Unnamed movie ({NativeId})" : StoredName;
    public string Details => $"{Width}×{Height} · {FpsNumerator / (double)FpsDenominator:0.##} fps · {Duration:0.00}s · {PayloadLength / 1048576.0:0.0} MiB";
    public double Duration => FrameCount * (double)FpsDenominator / FpsNumerator;
}

/// <summary>Only the verified direct, single-object VIDEORES family; no signature search through unrelated data.</summary>
public static class BinkMovieCatalog
{
    private const int PrefixBytes = 2048;
    private const int MaximumHeaderBytes = 4 * 1024 * 1024;
    private const uint NativeType = 20001;
    public static BinkMovie? ReadPrefix(ResourceRecord row, ReadOnlySpan<byte> bytes)
    {
        if (row.Type != 29 || row.Validity != ResourceValidity.Valid || bytes.Length < 155 ||
            !bytes[..13].SequenceEqual("QZIP\0DC_INFO "u8) || Word(bytes,13)!=3 ||
            Word(bytes,17)!=16 || Word(bytes,25)!=1 || Word(bytes,29)!=NativeType)
            return null;
        try
        {
            if (!bytes.Slice(37,8).SequenceEqual("DC_DATA "u8) || Word(bytes,45)!=23 ||
                Word(bytes,49)!=row.StoredSize-53) return null;
            var frame = bytes[53..];
            var payloadStart = checked(53+NativeObjectDirectoryReader.GetFrameHeaderLength(frame,23));
            var payloadEnd = checked((long)payloadStart+Word(frame,0));
            if (payloadStart != 105 || payloadEnd > row.StoredSize || payloadEnd < 149) return null;
            var common = bytes[payloadStart..];
            if(Word(common,0)!=3 || !common.Slice(4,8).SequenceEqual("COM_CONT"u8) || Word(common,12)!=6 ||
                Word(common,16)!=0 || !common.Slice(20,8).SequenceEqual("LOADCONT"u8) || Word(common,28)!=2 ||
                !common.Slice(32,8).SequenceEqual("VIDEORES"u8)) return null;
            const int video=137;
            uint version=Word(bytes,video+8); byte flag=bytes[video+12];
            if (version>1 || flag>1) return null;
            string? name=null; int offset=video+18-flag;
            if(version==1)
            {
                var count=Word(bytes,video+13);
                if(count>512 || count>(uint)(bytes.Length-video-17)) return null;
                name=new UTF8Encoding(false,true).GetString(bytes.Slice(video+17,(int)count));
                if(name.Any(char.IsControl)) return null;
                offset=checked(video+22-flag+(int)count);
            }
            // KB2j has a 48-byte fixed header followed by three 4-byte arrays per
            // audio track and (frame count + 1) 32-bit frame-table entries.
            if(offset>bytes.Length-48 || offset>payloadEnd || !bytes.Slice(offset,4).SequenceEqual("KB2j"u8)) return null;
            var len=8L+Word(bytes,offset+4);
            var frames=Word(bytes,offset+8);var width=Word(bytes,offset+20);var height=Word(bytes,offset+24);
            var fps=Word(bytes,offset+28);var divisor=Word(bytes,offset+32);var tracks=Word(bytes,offset+40);
            if(frames==0 || width is 0 or >16384 || height is 0 or >16384 || fps==0 || divisor==0 || tracks>64) return null;
            int table=checked(48+(int)tracks*12);
            long headerLength=table+4L*(frames+1L);
            if(headerLength>MaximumHeaderBytes || headerLength>=len || offset+table>bytes.Length-4) return null;
            if((Word(bytes,offset+table)&~1u)!=headerLength) return null;
            int suffixLength;
            if(payloadEnd==offset && row.StoredSize==offset+len)
                suffixLength=0; // whole Bink follows VIDEORES metadata, no inserted bytes.
            else if(payloadEnd==offset+headerLength+5 && row.StoredSize==offset+len+5)
                suffixLength=5; // VIDEORES owns the Bink header/index plus a five-byte metadata suffix.
            else return null;
            if(row.AlternativeSize!=0 && row.AlternativeSize!=row.StoredSize-payloadEnd) return null;
            return new(row,Word(bytes,33),name,Encoding.ASCII.GetString(bytes.Slice(offset,4)),offset,len,frames,width,height,fps,divisor,tracks,checked((int)headerLength),suffixLength);
        }
        catch(Exception e) when(e is ArgumentException or InvalidDataException or OverflowException) {return null;}
    }
    /// <summary>Validates the complete logical frame-index table and optional VIDEORES suffix.
    /// The latter is not Bink data and is never passed to the decoder.</summary>
    public static bool ValidateFrameIndex(BinkMovie movie,ReadOnlySpan<byte> tableAndSuffix)
    {
        if(movie.FrameCount==0 || movie.AudioTracks>64 || movie.MetadataSuffixLength is not (0 or 5))return false;
        long tableLength=4L*(movie.FrameCount+1L);
        if(tableLength>MaximumHeaderBytes || movie.FrameTableOffset+tableLength!=movie.HeaderLength ||
            tableAndSuffix.Length!=tableLength+movie.MetadataSuffixLength ||
            movie.HeaderLength>=movie.PayloadLength)return false;
        uint last=0;
        for(int at=0;at<tableLength;at+=4)
        {
            uint current=Word(tableAndSuffix,at)&~1u;
            if(at==0 ? current!=movie.HeaderLength : current<=last || current>movie.PayloadLength)return false;
            last=current;
        }
        if(last!=movie.PayloadLength)return false;
        // Exact VIDEORES v0/v1 suffix observed in all qualified split KB2j records:
        // float 1.0 followed by 0. Unknown suffixes remain unsupported, not silently stripped.
        return movie.MetadataSuffixLength==0 || tableAndSuffix[^5..].SequenceEqual(new byte[]{0,0,0x80,0x3F,0});
    }

    private static async Task<bool> ValidateLayoutAsync(Microsoft.Win32.SafeHandles.SafeFileHandle handle,BinkMovie movie,CancellationToken token)
    {
        int length=checked(movie.HeaderLength-movie.FrameTableOffset+movie.MetadataSuffixLength);
        var tableAndSuffix=new byte[length];
        await ArchiveReader.ReadExactlyAsync(handle,tableAndSuffix,checked(movie.Record.Offset+movie.PayloadOffset+movie.FrameTableOffset),token);
        return ValidateFrameIndex(movie,tableAndSuffix);
    }

    private static uint Word(ReadOnlySpan<byte> bytes,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    public static async Task<IReadOnlyList<BinkMovie>> DiscoverAsync(ArchiveSnapshot snapshot,CancellationToken token=default)
    {
        var provider=new FileRevisionProvider();using var index=SourceIdentity.OpenPinned(snapshot.IndexPath);
        SourceIdentity.EnsureUnchanged(provider,index,snapshot.IndexPath,snapshot.IndexStamp);
        var result=new List<BinkMovie>();
        foreach(var volume in snapshot.Volumes.Where(v=>v.Stamp.Exists && v.Stamp.Error is null))
        {
            token.ThrowIfCancellationRequested();
            using var handle=SourceIdentity.OpenPinned(volume.FilePath);
            SourceIdentity.EnsureUnchanged(provider,handle,volume.FilePath,volume.Stamp);
            foreach(var row in snapshot.Records.Where(r=>r.Type==29 && r.Package==volume.Package && r.Validity==ResourceValidity.Valid).OrderBy(r=>r.Offset))
            {
                token.ThrowIfCancellationRequested();
                var bytes=new byte[(int)Math.Min(PrefixBytes,row.StoredSize)];
                await ArchiveReader.ReadExactlyAsync(handle,bytes,row.Offset,token);
                if(ReadPrefix(row,bytes) is {} movie && await ValidateLayoutAsync(handle,movie,token)) result.Add(movie);
            }
            SourceIdentity.EnsureUnchanged(provider,handle,volume.FilePath,volume.Stamp);
        }
        SourceIdentity.EnsureUnchanged(provider,index,snapshot.IndexPath,snapshot.IndexStamp);
        return result.OrderBy(m=>m.Label,StringComparer.OrdinalIgnoreCase).ThenBy(m=>m.Record.Ordinal).ToArray();
    }

    public static async Task ExtractAsync(ArchiveSnapshot snapshot,BinkMovie movie,Stream destination,CancellationToken token=default)
    {
        var record=snapshot.Records.FirstOrDefault(r=>r.Ordinal==movie.Record.Ordinal);
        if(record is null || !IndexLayout.SameStoredRecord(record,movie.Record)) throw new InvalidDataException("Movie source record changed.");
        var volume=snapshot.Volumes.Single(v=>v.Package==record.Package);
        var provider=new FileRevisionProvider();using var index=SourceIdentity.OpenPinned(snapshot.IndexPath);
        SourceIdentity.EnsureUnchanged(provider,index,snapshot.IndexPath,snapshot.IndexStamp);
        using var handle=SourceIdentity.OpenPinned(volume.FilePath);
        SourceIdentity.EnsureUnchanged(provider,handle,volume.FilePath,volume.Stamp);
        var prefix=new byte[(int)Math.Min(PrefixBytes,record.StoredSize)];
        await ArchiveReader.ReadExactlyAsync(handle,prefix,record.Offset,token);
        if(ReadPrefix(record,prefix)!=movie) throw new InvalidDataException("Movie metadata changed.");
        if(!await ValidateLayoutAsync(handle,movie,token)) throw new InvalidDataException("Movie Bink frame index or VIDEORES suffix is invalid.");
        byte[] buffer=new byte[128*1024];
        var physicalHeader=checked(record.Offset+movie.PayloadOffset);
        await CopyAsync(physicalHeader,movie.HeaderLength);
        await CopyAsync(checked(physicalHeader+movie.HeaderLength+movie.MetadataSuffixLength),movie.PayloadLength-movie.HeaderLength);

        async Task CopyAsync(long from,long length)
        {
            long done=0;
            while(done<length)
            {
                token.ThrowIfCancellationRequested();
                int count=(int)Math.Min(buffer.Length,length-done);
                await ArchiveReader.ReadExactlyAsync(handle,buffer.AsMemory(0,count),checked(from+done),token);
                await destination.WriteAsync(buffer.AsMemory(0,count),token);done+=count;
            }
        }
        SourceIdentity.EnsureUnchanged(provider,handle,volume.FilePath,volume.Stamp);
        SourceIdentity.EnsureUnchanged(provider,index,snapshot.IndexPath,snapshot.IndexStamp);
    }
}
