using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using Deviant.Assets;
using Deviant.Formats.Containers;

namespace Deviant.Formats.Scenes;

public sealed partial class NodeTranslationRecipeValidator
{
    private static bool TryReadChunkPin(SegsDocument document,ReadOnlySpan<byte> original,out NodeTranslationChunkPin? pin)
    {
        pin=null;
        if(document.Version!=1||document.Chunks.Count<2||document.Chunks.Count!=document.SegmentCount||document.Chunks.Count>256||
            document.AlternativeSizeMatchesRawSuffix!=true||document.DeclaredDecodedLength>16*1024*1024||document.DecodedPrefix.Length!=document.DeclaredDecodedLength||
            document.TableEndOffset!=16+8*document.SegmentCount||document.DataStartOffset!=(document.TableEndOffset+15&~15)||
            document.DataStartOffset<0||document.DataStartOffset>original.Length)return false;
        var first=document.Chunks[0];var next=document.Chunks[1];
        if(first.Ordinal!=0||next.Ordinal!=1||first.EncodedOffsetTag!=1||first.RelativeOffset!=0||first.CompressedLength<6||
            first.DecodedExtent.Offset!=0||first.DecodedLength!=65536||first.DecodedBytes.Length!=65536||
            next.RelativeOffset!=(first.CompressedLength+15&~15)||next.RelativeOffset>original.Length-document.DataStartOffset)return false;
        int slack=next.RelativeOffset-first.CompressedLength;
        if(slack is <0 or >15||original.Slice(document.DataStartOffset+first.CompressedLength,slack).IndexOfAnyExcept((byte)0)>=0)return false;
        var gaps=document.Gaps.Where(g=>g.OrdinalBeforeChunk==1).Take(2).ToArray();
        if(slack==0?gaps.Length!=0:gaps is not [var gap]||gap.Bytes.Length!=slack||gap.Bytes.AsSpan().IndexOfAnyExcept((byte)0)>=0)return false;
        if(Hash(original.Slice(document.DataStartOffset,first.CompressedLength))!=first.PhysicalExtent.PayloadSha256)return false;
        pin=new(document.DataStartOffset,first.CompressedLength,next.RelativeOffset,document.DeclaredDecodedLength,document.DeclaredCompressedSpan,
            document.SegmentCount,first.PhysicalExtent.PayloadSha256!,Hash(first.DecodedBytes),Hash(document.RawSuffix));return true;
    }

    private static NodeTranslationValidationReceipt? FitAndVerify(NodeTranslationRecipe recipe,ReadOnlyMemory<byte> original,
        SegsDocument document,NativeObjectDirectoryDocument directory,SceneHierarchy originalGraph,NativeObjectFrame frame,byte[] edited,CancellationToken token)
    {
        var pin=recipe.Chunk;var source=original.Span;
        if(frame.PayloadExtent.Offset<0||frame.PayloadExtent.Offset>65536-PayloadBytes||edited.Length!=PayloadBytes)return null;
        var patch=edited.AsSpan();var raw=frame.RawPayload.Span;
        for(int i=0;i<PayloadBytes;i++)if(!Words.Any(offset=>i>=offset&&i<offset+4)&&patch[i]!=raw[i])return null;
        int start=checked((int)frame.PayloadExtent.Offset);var decoded=document.Chunks[0].DecodedBytes.ToArray();
        patch.CopyTo(decoded.AsSpan(start,PayloadBytes));
        byte[]? best=null;CompressionLevel chosen=default;
        foreach(var level in new[]{CompressionLevel.Optimal,CompressionLevel.SmallestSize,CompressionLevel.Fastest})
        {
            token.ThrowIfCancellationRequested();
            using var output=new MemoryStream();using(var encoder=new ZLibStream(output,level,true))encoder.Write(decoded);
            var candidate=output.ToArray();
            if(candidate.Length>pin.AllocatedBytes||candidate.Length>ushort.MaxValue||candidate.Length<6)continue;
            if(best is null||candidate.Length==pin.OriginalCompressedBytes){best=candidate;chosen=level;}
            if(candidate.Length==pin.OriginalCompressedBytes)break;
        }
        if(best is null)return null;
        var clone=TryBuildSameSize(original,document,pin,best,decoded);
        if(clone is null||clone.Length!=source.Length||!clone.AsSpan(0,16).SequenceEqual(source[..16])||
            !clone.AsSpan(18,pin.DataStart-18).SequenceEqual(source.Slice(18,pin.DataStart-18))||
            !clone.AsSpan(pin.DataStart+pin.AllocatedBytes).SequenceEqual(source[(pin.DataStart+pin.AllocatedBytes)..]))return null;
        var newHash=Hash(clone);var container=frame.PayloadExtent.Container;
        var read=new SegsContainerReader().Parse(clone,container,recipe.Revision,new SourceExtent("detached-memory",0,clone.Length,newHash),
            recipe.SourceRow.AlternativeSize,Limits,token);
        if(read.Value is not { } next||read.Diagnostics.Count!=0||next.AlternativeSizeMatchesRawSuffix!=true||next.SegmentCount!=document.SegmentCount||
            next.DeclaredCompressedSpan!=document.DeclaredCompressedSpan||next.DeclaredDecodedLength!=document.DeclaredDecodedLength||
            !next.DecodedPrefix.AsSpan(0,65536).SequenceEqual(decoded)||!next.DecodedPrefix.AsSpan(65536).SequenceEqual(document.DecodedPrefix.AsSpan(65536))||
            !next.RawSuffix.AsSpan().SequenceEqual(document.RawSuffix)||next.Chunks.Count!=document.Chunks.Count)return null;
        for(int i=1;i<next.Chunks.Count;i++)
        {
            token.ThrowIfCancellationRequested();var a=next.Chunks[i];var b=document.Chunks[i];
            if(a.CompressedLength!=b.CompressedLength||a.DecodedLengthWord!=b.DecodedLengthWord||a.EncodedOffsetTag!=b.EncodedOffsetTag||
                a.PhysicalExtent.PayloadSha256!=b.PhysicalExtent.PayloadSha256||!a.DecodedBytes.AsSpan().SequenceEqual(b.DecodedBytes))return null;
        }
        var aGaps=next.Gaps.Where(g=>g.OrdinalBeforeChunk!=1).ToArray();var bGaps=document.Gaps.Where(g=>g.OrdinalBeforeChunk!=1).ToArray();
        if(aGaps.Length!=bGaps.Length||!aGaps.Zip(bGaps).All(pair=>pair.First.OrdinalBeforeChunk==pair.Second.OrdinalBeforeChunk&&pair.First.Bytes.AsSpan().SequenceEqual(pair.Second.Bytes)))return null;
        var rebuilt=new NativeObjectDirectoryLoader().Read(read,token).Value;
        if(rebuilt is null||rebuilt.Objects.Count!=directory.Objects.Count||!rebuilt.RawDirectory.AsSpan().SequenceEqual(directory.RawDirectory))return null;
        foreach(var pair in rebuilt.Objects.Zip(directory.Objects))
        {
            token.ThrowIfCancellationRequested();var a=pair.First;var b=pair.Second;
            if(a.Identity!=b.Identity||a.NativeType!=b.NativeType||a.NativeId!=b.NativeId||a.PayloadExtent!=b.PayloadExtent||
                !a.RawHeader.AsSpan().SequenceEqual(b.RawHeader)||!a.RawPayload.Span.SequenceEqual(a.Identity==recipe.Node?edited:b.RawPayload.Span))return null;
        }
        var newGraph=ReadGraph(rebuilt,read.Extents,token);
        if(!TryLeaf(rebuilt,newGraph,recipe.Node,out var editedLeaf,out var parentChain,token)||!parentChain.SequenceEqual(recipe.ParentChain))return null;
        var oldLeaf=originalGraph.Nodes.Single(n=>n.Identity==recipe.Node);
        if(!SceneTransformMath.TryRead(oldLeaf.LocalTransform!,out var expectedLocal)||!SceneTransformMath.TryRead(editedLeaf!.LocalTransform!,out var actualLocal)||
            !SceneTransformMath.TryRead(editedLeaf.WorldTransform!,out var actualWorld)||
            Hash(editedLeaf.Record.RawPayload.Span)!=recipe.ChangedNodeSha256||Hash(editedLeaf.Record.RawPayload.Span.Slice(StoredWorldOffset,64))!=recipe.StoredWorldSha256)return null;
        expectedLocal.Translation=new(BitConverter.UInt32BitsToSingle(recipe.After.X),BitConverter.UInt32BitsToSingle(recipe.After.Y),BitConverter.UInt32BitsToSingle(recipe.After.Z));
        var expectedWorld=expectedLocal;
        if(oldLeaf.ParentIdentity is { } parent)
        {
            var ancestor=originalGraph.Nodes.Single(n=>n.Identity==parent);
            if(!SceneTransformMath.TryRead(ancestor.WorldTransform!,out var parentWorld))return null;
            expectedWorld=expectedLocal*parentWorld;
        }
        if(actualLocal!=expectedLocal||actualWorld!=expectedWorld)return null;
        var oldNodes=originalGraph.Nodes.ToDictionary(n=>n.Identity);
        if(newGraph.Nodes.Count!=oldNodes.Count)return null;
        foreach(var item in newGraph.Nodes)
        {
            token.ThrowIfCancellationRequested();
            if(!oldNodes.TryGetValue(item.Identity,out var old)||item.TransformStatus!=old.TransformStatus)return null;
            if(item.Identity!=recipe.Node&&(!SameMatrix(item.LocalTransform,old.LocalTransform)||!SameMatrix(item.WorldTransform,old.WorldTransform)))return null;
        }
        // Restore the exact stored-byte preimage, not a recompression of it.
        source.Slice(16,2).CopyTo(clone.AsSpan(16,2));source.Slice(pin.DataStart,pin.AllocatedBytes).CopyTo(clone.AsSpan(pin.DataStart,pin.AllocatedBytes));
        if(!clone.AsSpan().SequenceEqual(source)||Hash(source)!=recipe.ResourceExtent.PayloadSha256!.ToLowerInvariant())return null;
        return new(Schema,Hash(source),newHash,recipe.ChangedNodeSha256,source.Length,pin.OriginalCompressedBytes,best.Length,pin.AllocatedBytes,chosen.ToString());
    }

    // Private, validation-only buffer; never returns any encoded data to callers.
    private static byte[]? TryBuildSameSize(ReadOnlyMemory<byte> original,SegsDocument document,NodeTranslationChunkPin expectedPin,byte[] compressed,byte[] expectedDecoded)
    {
        var source=original.Span;
        if(!TryReadChunkPin(document,source,out var current)||current!=expectedPin||expectedDecoded.Length!=65536||compressed.Length<6||
            compressed.Length>ushort.MaxValue||compressed.Length>expectedPin.AllocatedBytes||!IndependentInflate(compressed,expectedDecoded)||
            BinaryPrimitives.ReadUInt16LittleEndian(source[16..])!=expectedPin.OriginalCompressedBytes||Word(source,20)!=1||
            Word(source,28)!=document.Chunks[1].EncodedOffsetTag)return null;
        var copy=original.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(16,2),checked((ushort)compressed.Length));
        copy.AsSpan(expectedPin.DataStart,expectedPin.AllocatedBytes).Clear();compressed.CopyTo(copy.AsSpan(expectedPin.DataStart));return copy;
    }
    private static bool IndependentInflate(byte[] compressed,byte[] expected)
    {
        uint a=1,b=0;foreach(byte value in expected){a=(a+value)%65521;b=(b+a)%65521;}
        if(compressed.Length<6||BinaryPrimitives.ReadUInt32BigEndian(compressed.AsSpan(compressed.Length-4))!=((b<<16)|a))return false;
        try
        {
            using var input=new MemoryStream(compressed,false);using var zlib=new ZLibStream(input,CompressionMode.Decompress);
            var output=new byte[expected.Length];zlib.ReadExactly(output);
            return zlib.ReadByte()==-1&&output.AsSpan().SequenceEqual(expected);
        }
        catch(InvalidDataException){return false;}catch(IOException){return false;}
    }
    private static bool SameMatrix(SourceTransform? a,SourceTransform? b)=>a is null?b is null:b is not null&&Encode(a).AsSpan().SequenceEqual(Encode(b));
}
