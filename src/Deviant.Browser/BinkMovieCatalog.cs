using System.Buffers.Binary;
using System.Text;
using Deviant.Archives;
using Deviant.Core;
using Deviant.Formats.Containers;

namespace Deviant.Browser;

public sealed record BinkMovie(ResourceRecord Record, uint NativeId, string? StoredName, string Signature,
    int PayloadOffset, long PayloadLength, uint FrameCount, uint Width, uint Height, uint FpsNumerator, uint FpsDenominator, uint AudioTracks)
{
    public string Label => string.IsNullOrWhiteSpace(StoredName) ? $"Unnamed movie ({NativeId})" : StoredName;
    public string Details => $"{Width}×{Height} · {FpsNumerator / (double)FpsDenominator:0.##} fps · {Duration:0.00}s · {PayloadLength / 1048576.0:0.0} MiB";
    public double Duration => FrameCount * (double)FpsDenominator / FpsNumerator;
}

/// <summary>Only the verified direct, single-object VIDEORES family; no signature search through unrelated data.</summary>
public static class BinkMovieCatalog
{
    private const int PrefixBytes = 1024;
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
            if(offset>bytes.Length-44 || offset>payloadEnd || !bytes.Slice(offset,3).SequenceEqual("KB2"u8)) return null;
            var len=8L+Word(bytes,offset+4); var end=checked(offset+len);
            if(len<44 || end>row.StoredSize || row.StoredSize-end is not (0 or 5) || payloadEnd>end+5) return null;
            var frames=Word(bytes,offset+8);var width=Word(bytes,offset+20);var height=Word(bytes,offset+24);
            var fps=Word(bytes,offset+28);var divisor=Word(bytes,offset+32);var tracks=Word(bytes,offset+40);
            if(frames==0 || width is 0 or >16384 || height is 0 or >16384 || fps==0 || divisor==0 || tracks>64) return null;
            return new(row,Word(bytes,33),name,Encoding.ASCII.GetString(bytes.Slice(offset,4)),offset,len,frames,width,height,fps,divisor,tracks);
        }
        catch(Exception e) when(e is ArgumentException or InvalidDataException or OverflowException) {return null;}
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
                if(ReadPrefix(row,bytes) is {} movie) result.Add(movie);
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
        byte[] buffer=new byte[128*1024]; long done=0;
        while(done<movie.PayloadLength)
        {
            token.ThrowIfCancellationRequested();
            int count=(int)Math.Min(buffer.Length,movie.PayloadLength-done);
            await ArchiveReader.ReadExactlyAsync(handle,buffer.AsMemory(0,count),checked(record.Offset+movie.PayloadOffset+done),token);
            await destination.WriteAsync(buffer.AsMemory(0,count),token);done+=count;
        }
        SourceIdentity.EnsureUnchanged(provider,handle,volume.FilePath,volume.Stamp);
        SourceIdentity.EnsureUnchanged(provider,index,snapshot.IndexPath,snapshot.IndexStamp);
    }
}
