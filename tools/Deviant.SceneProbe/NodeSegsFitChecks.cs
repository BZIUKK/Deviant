using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

// Pure in-memory acceptance fixture. No archive/index/sidecar output or native
// save/load claim. Never grows the resource or uses neighboring index space.
internal static class NodeSegsFitChecks
{
    private const string Index="e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private const string PhysicalRevision="4134d0e3465f6c8b37d03022fc026b60057dfb5ef96d013dd8c138bbb771a002";
    private const string DependencySha="c47f0fde7bd550ac88fca73ce67c97500460b788af5add98d18e756892ffee9e";
    private static readonly SegsDecodeLimits Limits=new(2*1024*1024,16*1024*1024,256);
    private sealed record Pin(int Ordinal,uint Id,int CatalogOrdinal,uint CatalogId,int CatalogBytes,string CatalogSha,
        string Member,uint NativeId,int LocalOffset,string WholeNodeSha,string ChangedNodeSha,
        string Volume,long Offset,int Stored,uint SuffixBytes,string FullSha,string SuffixSha,int Segments,int DataStart,
        uint Decoded,uint Span,int ChunkBytes,int NextOffset,string ChunkSha,string DecodedChunkSha);
    private static readonly Pin[] Cases=
    [
        new(64905,5729,64904,2667,137,"be013aa6e78b471b585f02224aa90c0eb0d3ed900059c128a679f001182a007c",
            "dc-object/3/2002/394760",394760,2464,"02633a0a39afe1dc5faeb057544dd19c5425a9bb31c4caa5bbf483a555175544",
            "5fb127515280d1fbe45cca6318ccc4392d07ea033e89cdc9d6b8e25ac5844cad",
            "BigFile_PC.d05",600524800,445131,188752,"5384f1c480f425e5b8597a588997354fd73ea59dd25a15d0db71e2206d7636ae",
            "0ca3b23ca24a166bce900dc37c709f07a8d87f643c28d29a56b45272f28a3845",15,144,938163,256235,17432,17440,
            "c22edb4545596ea427b5dbe678d7a5856ce22e8d942fe40ae73e7f06ed75e2f5","7a47640ad5024242d983e1b1e2d8897800dc5a280cfc83b647e69e0a5487326b"),
        new(136772,6728,136771,3088,380,"2732dc53f5750c1e8b1ab4ce279bbf05c5644654fd32a45016e4a8d0cb3e0b76",
            "dc-object/3/2002/462670",462670,2100,"f6f7c4d064d6a1f7260c32d18ddffc8bc9cd387965398cbd2190213490d68fe9",
            "c2baf83fa446e8ea19bc3431d931ee32a32675d8aa26ad0c4dc77ffaa119bd56",
            "BigFile_PC.d11",37285888,1680080,182140,"7662032b4eac615a2bfbba8797e1902e2813b407c99c000de79b5ff5f6c5fcd3",
            "619bdf31dbf18b1094d187dd899d41811707bf28816ea551ab44f669a3a4dfb7",53,448,3413933,1497492,13029,13040,
            "7d14804737c51cf2f8d1f96481879b4169a087bf913039e750c15a96ab7668bd","c096dbeccacf1062cc0ca4f445b27166dc5e35d43f098d77da9ad120488daa48")
    ];

    public static async Task<int> RunAsync(string path)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));var token=timeout.Token;
        int checks=0,fits=0;
        void Check(bool ok,string text){if(!ok)throw new InvalidOperationException(text);Console.WriteLine("PASS "+text);checks++;}
        try
        {
            var archive=await new ArchiveReader().OpenAsync(path,cancellationToken:token);
            var revision=new SourceRevision(archive.IndexContentId,archive.PhysicalSourceStamp);
            Check(revision==new SourceRevision(Index,PhysicalRevision),"pinned archive revision");
            var candidates=await ReadOwnerCandidates(archive,token);
            Check(candidates is not null,"pinned complete DEP framing and exact IDX owner rows");
            var resolver=new ArchiveResourceResolver(archive);var reader=new SegsContainerReader();
            foreach(var pin in Cases)
            {
                token.ThrowIfCancellationRequested();
                var identity=new ResourceIdentity(Index,pin.Ordinal);var member=identity with {MemberPath=pin.Member};
                var row=archive.Records[pin.Ordinal];var catalog=archive.Records[pin.CatalogOrdinal];
                Check(SourceEligible(pin,revision,row,catalog,candidates!,resolver),$"{pin.Ordinal} unique exact archive and stored DEP owner candidates (not live ownership)");
                var ownerTable=await resolver.ReadAsync(new(Index,pin.CatalogOrdinal),0,pin.CatalogBytes,token);
                Check(OwnerTable(pin,catalog,ownerTable),$"{pin.Ordinal} exact COM_CONT v6 owner-table pin and unique companion reference");
                var original=await resolver.ReadAsync(identity,0,pin.Stored,token);
                var extent=new SourceExtent(pin.Volume,pin.Offset,pin.Stored,pin.FullSha);
                var parsed=reader.Parse(original,identity,revision,extent,pin.SuffixBytes,Limits,token);
                var doc=parsed.Value??throw new InvalidDataException("Pinned SEGS parse failed: "+string.Join(';',parsed.Diagnostics));
                Check(PinnedLayout(pin,doc,original)&&parsed.Extents is [var actual]&&actual==extent,$"{pin.Ordinal} exact header/chunk0/next offset/zero slack/raw suffix pins");
                var originalDirectory=new NativeObjectDirectoryLoader().Read(parsed,token).Value??throw new InvalidDataException("Original directory unavailable");
                var beforeNode=originalDirectory.Objects.Single(f=>f.Identity==member&&f.NativeId==pin.NativeId&&f.NativeType==NodeRecordReader.NativeType);
                Check(beforeNode.RawPayload.Length==196&&beforeNode.PayloadExtent.Offset+32==pin.LocalOffset&&Hash(beforeNode.RawPayload.Span)==pin.WholeNodeSha,
                    $"{pin.Ordinal} original whole NODE preimage matches pinned detached round-trip");
                byte[] changed=doc.Chunks[0].DecodedBytes.ToArray();
                int[] at=[pin.LocalOffset+12,pin.LocalOffset+8,pin.LocalOffset+4];float[] delta=[.125f,-.25f,.5f];
                for(int i=0;i<3;i++)Write(changed,at[i],BitConverter.SingleToUInt32Bits(BitConverter.UInt32BitsToSingle(Word(changed,at[i]))+delta[i]));
                Check(Hash(changed.AsSpan(pin.LocalOffset-32,196))==pin.ChangedNodeSha&&
                    Enumerable.Range(0,changed.Length).All(i=>at.Any(offset=>i>=offset&&i<offset+4)||changed[i]==doc.Chunks[0].DecodedBytes[i]),
                    $"{pin.Ordinal} exact three-word change matches detached whole payload proof");
                var trials=new List<(CompressionLevel Level,byte[] Bytes)>();
                foreach(var level in new[]{CompressionLevel.Optimal,CompressionLevel.SmallestSize,CompressionLevel.Fastest})
                {
                    using var output=new MemoryStream();using(var z=new ZLibStream(output,level,true))z.Write(changed);
                    var compressed=output.ToArray();trials.Add((level,compressed));
                    Console.WriteLine($"TRIAL {pin.Ordinal} {level} length={compressed.Length}, original={pin.ChunkBytes}, allocated={pin.NextOffset}, sha={Hash(compressed)}");
                }
                // Prefer identical length, else first fitting output. A refusal is a
                // useful result; never grow the indexed resource or use nearby space.
                var choice=trials.FirstOrDefault(row=>row.Bytes.Length==pin.ChunkBytes);
                if(choice.Bytes is null)choice=trials.FirstOrDefault(row=>row.Bytes.Length<=pin.NextOffset&&row.Bytes.Length<=ushort.MaxValue);
                byte[]? detached=null;
                if(choice.Bytes is null)Console.WriteLine($"NO FIT {pin.Ordinal}: all bounded standard zlib outputs exceed the existing first-chunk allocation");
                else
                {
                    var block=choice.Bytes;
                    Check(IndependentInflate(block,changed),$"{pin.Ordinal} independent zlib length/end and Adler-32 verification");
                    detached=TryFit(pin,doc,original,block,changed);
                    Check(detached is not null&&detached.Length==original.Length,$"{pin.Ordinal} detached same-size resource fits only its existing chunk0 allocation");
                    var changedResource=detached!;fits++;
                    Check(Enumerable.Range(0,original.Length).All(i=>i is 16 or 17||i>=pin.DataStart&&i<pin.DataStart+pin.NextOffset||original[i]==changedResource[i]),
                        $"{pin.Ordinal} only first table length and allocated chunk0+zero slack can differ");
                    Check(changedResource.AsSpan(pin.DataStart+block.Length,pin.NextOffset-block.Length).IndexOfAnyExcept((byte)0)<0,
                        $"{pin.Ordinal} remaining first slack consists solely of zeros");
                    var reparsed=reader.Parse(changedResource,identity,revision,new SourceExtent("detached-memory",0,changedResource.Length,Hash(changedResource)),pin.SuffixBytes,Limits,token);
                    var next=reparsed.Value??throw new InvalidDataException("Detached normal SEGS reader refused: "+string.Join(';',reparsed.Diagnostics));
                    Check(next.DecodedPrefix.AsSpan(0,65536).SequenceEqual(changed)&&
                        next.DecodedPrefix.AsSpan(65536).SequenceEqual(doc.DecodedPrefix.AsSpan(65536))&&
                        next.RawSuffix.AsSpan().SequenceEqual(doc.RawSuffix)&&next.AlternativeSizeMatchesRawSuffix==true&&
                        next.DeclaredCompressedSpan==doc.DeclaredCompressedSpan&&next.DeclaredDecodedLength==doc.DeclaredDecodedLength&&next.SegmentCount==doc.SegmentCount,
                        $"{pin.Ordinal} normal SEGS reader decoded exact change, preserved suffix/span/count/alternative");
                    Check(next.Chunks.Skip(1).Zip(doc.Chunks.Skip(1)).All(pair=>pair.First.CompressedLength==pair.Second.CompressedLength&&
                        pair.First.DecodedLengthWord==pair.Second.DecodedLengthWord&&pair.First.EncodedOffsetTag==pair.Second.EncodedOffsetTag&&
                        pair.First.PhysicalExtent.PayloadSha256==pair.Second.PhysicalExtent.PayloadSha256&&pair.First.DecodedBytes.AsSpan().SequenceEqual(pair.Second.DecodedBytes)),
                        $"{pin.Ordinal} all unaffected chunks physical payload hashes/table entries/decoded bytes identical");
                    var otherGaps=next.Gaps.Where(g=>g.OrdinalBeforeChunk!=1).ToArray();var oldGaps=doc.Gaps.Where(g=>g.OrdinalBeforeChunk!=1).ToArray();
                    Check(otherGaps.Length==oldGaps.Length&&otherGaps.Zip(oldGaps).All(pair=>pair.First.OrdinalBeforeChunk==pair.Second.OrdinalBeforeChunk&&pair.First.Bytes.AsSpan().SequenceEqual(pair.Second.Bytes)),
                        $"{pin.Ordinal} all other original gaps unchanged (large/unknown gaps never touched)");
                    var directory=new NativeObjectDirectoryLoader().Read(reparsed,token).Value??throw new InvalidDataException("Detached DC_INFO/DC_DATA reader refused");
                    var node=directory.Objects.Single(f=>f.Identity==member);
                    Check(Hash(node.RawPayload.Span)==pin.ChangedNodeSha&&directory.Objects.Count==originalDirectory.Objects.Count&&
                        directory.RawDirectory.AsSpan().SequenceEqual(originalDirectory.RawDirectory)&&
                        directory.Objects.Zip(originalDirectory.Objects).All(pair=>pair.First.Identity==pair.Second.Identity&&
                            pair.First.PayloadExtent==pair.Second.PayloadExtent&&pair.First.RawHeader.AsSpan().SequenceEqual(pair.Second.RawHeader)&&
                            (pair.First.Identity==member||pair.First.RawPayload.Span.SequenceEqual(pair.Second.RawPayload.Span))),
                        $"{pin.Ordinal} ordinary native directory re-read exact edited NODE, every other frame/header untouched");
                    var inverse=changedResource.ToArray();original.AsSpan(16,2).CopyTo(inverse.AsSpan(16,2));
                    original.AsSpan(pin.DataStart,pin.NextOffset).CopyTo(inverse.AsSpan(pin.DataStart,pin.NextOffset));
                    Check(inverse.AsSpan().SequenceEqual(original)&&Hash(inverse)==pin.FullSha&&Hash(original)==pin.FullSha,
                        $"{pin.Ordinal} exact original compressed-resource inverse, preimage unchanged");
                    Console.WriteLine($"FIT {pin.Ordinal} level={choice.Level} old={pin.ChunkBytes} new={block.Length} allocated={pin.NextOffset} unchangedResource={pin.Stored} detachedSha={Hash(changedResource)}");
                    var corrupt=block.ToArray();corrupt[^1]^=1;
                    Check(TryFit(pin,doc,original,corrupt,changed) is null,$"{pin.Ordinal} invalid Adler trailer refused");
                }
                // Synthetic negative controls use byte copies only. Never change source.
                Check(TryFit(pin,doc,original,new byte[pin.NextOffset+1],changed) is null,$"{pin.Ordinal} one byte past allocated first chunk refuses");
                var originalBlock=original.AsSpan(pin.DataStart,pin.ChunkBytes).ToArray();var originalDecoded=doc.Chunks[0].DecodedBytes;
                Check(TryFit(pin,doc,original,originalBlock,originalDecoded) is { } unchanged&&unchanged.AsSpan().SequenceEqual(original),
                    $"{pin.Ordinal} valid baseline no-op fit is byte-identical");
                var nonzeroGap=original.ToArray();nonzeroGap[pin.DataStart+pin.ChunkBytes]=1;
                Check(TryFit(pin,doc,nonzeroGap,originalBlock,originalDecoded) is null,$"{pin.Ordinal} nonzero original slack refuses independently of compression fit");
                var invalidTable=original.ToArray();invalidTable[20]^=2;
                Check(TryFit(pin,doc,invalidTable,originalBlock,originalDecoded) is null,$"{pin.Ordinal} changed original table/offset tag refuses independently of compression fit");
                var sameLengthBadAdler=originalBlock.ToArray();sameLengthBadAdler[^1]^=1;
                Check(TryFit(pin,doc,original,sameLengthBadAdler,doc.Chunks[0].DecodedBytes) is null,$"{pin.Ordinal} independent same-length Adler failure refuses");
                var alteredOwners=candidates!.ToDictionary(pair=>pair.Key,pair=>pair.Value.ToList());alteredOwners[(29,pin.Id)].Add(pin.CatalogOrdinal+1);
                Check(!SourceEligible(pin,revision,row,catalog,alteredOwners,resolver)&&
                    !SourceEligible(pin,revision with {PhysicalSourceStamp=new string('0',64)},row,catalog,candidates!,resolver),
                    $"{pin.Ordinal} ambiguous owner or foreign revision refused");
                Check(Hash(original)==pin.FullSha,$"{pin.Ordinal} original in-memory resource unchanged by all controls");
            }
            Console.WriteLine($"Detached compressed NODE fit: {checks} checks, {fits}/{Cases.Length} fits. Parser-only proof; no native file writes or game acceptance.");return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }

    private static bool SourceEligible(Pin pin,SourceRevision revision,ResourceRecord row,ResourceRecord catalog,
        Dictionary<(uint,uint),List<long>> candidates,ArchiveResourceResolver resolver)
    {
        if(revision!=new SourceRevision(Index,PhysicalRevision)||row.Ordinal!=pin.Ordinal||row.Type!=29||row.Flags!=1||row.Id!=pin.Id||row.StoredSize!=pin.Stored||
            row.AlternativeSize!=pin.SuffixBytes||row.VolumeName!=pin.Volume||row.Offset!=pin.Offset||row.Validity!=ResourceValidity.Valid||
            catalog.Ordinal!=pin.CatalogOrdinal||catalog.Type!=3||catalog.Id!=pin.CatalogId||catalog.Validity!=ResourceValidity.Valid)return false;
        return resolver.Resolve(new(IdentifierNamespace.Archive,pin.Id.ToString(CultureInfo.InvariantCulture),null,29)) is {Status:ReferenceStatus.Unique,Candidates:[var resource]}&&resource.Ordinal==pin.Ordinal&&
            resolver.Resolve(new(IdentifierNamespace.Archive,pin.CatalogId.ToString(CultureInfo.InvariantCulture),null,3)) is {Status:ReferenceStatus.Unique,Candidates:[var owner]}&&owner.Ordinal==pin.CatalogOrdinal&&
            candidates.GetValueOrDefault((29u,pin.Id)) is [var catalogOrdinal]&&catalogOrdinal==pin.CatalogOrdinal&&
            candidates.GetValueOrDefault((2002u,pin.NativeId)) is [var localOwner]&&localOwner==pin.Ordinal&&
            candidates.GetValueOrDefault((3u,pin.CatalogId)) is {Count:0};
    }
    private static async Task<Dictionary<(uint,uint),List<long>>?> ReadOwnerCandidates(ArchiveSnapshot archive,CancellationToken token)
    {
        var path=Path.ChangeExtension(archive.IndexPath,".dep");var info=new FileInfo(path);
        if(!info.Exists||info.Length is <28 or >64*1024*1024)return null;
        long length=info.Length;var stamp=info.LastWriteTimeUtc;
        byte[] bytes;
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan))
        {bytes=new byte[checked((int)length)];await stream.ReadExactlyAsync(bytes,token);if(stream.ReadByte()!=-1)return null;}
        info.Refresh();if(info.Length!=length||info.LastWriteTimeUtc!=stamp||Hash(bytes)!=DependencySha||!bytes.AsSpan(0,20).SequenceEqual(IndexLayout.Magic)||Big(bytes,20)!=18||Big(bytes,24)!=archive.Records.Count)return null;
        var keys=Cases.SelectMany(pin=>new[]{(29u,pin.Id),(2002u,pin.NativeId),(3u,pin.CatalogId)}).ToHashSet();
        var hits=keys.ToDictionary(k=>k,_=>new List<long>());int at=28;long count=0;
        foreach(var owner in archive.Records)
        {
            if((owner.Ordinal&1023)==0)token.ThrowIfCancellationRequested();
            if(at>bytes.Length-16||Big(bytes,at)!=owner.Type||Big(bytes,at+4)!=owner.Flags||Big(bytes,at+8)!=owner.Id)return null;
            uint refs=Big(bytes,at+12);at+=16;count+=refs;if(count>2_000_000||refs>(bytes.Length-at)/20)return null;
            for(int i=0;i<refs;i++,at+=20)if(hits.TryGetValue((Big(bytes,at),Big(bytes,at+4)),out var found))found.Add(owner.Ordinal);
        }
        return at==bytes.Length&&count==1_002_543?hits:null;
    }
    private static bool OwnerTable(Pin pin,ResourceRecord row,byte[] bytes)
    {
        if(bytes.Length!=pin.CatalogBytes||Hash(bytes)!=pin.CatalogSha||!bytes.AsSpan(0,8).SequenceEqual("COM_CONT"u8)||Word(bytes,8)!=6)return false;
        uint body=Word(bytes,12),count=Word(bytes,16);if(count>4096||20+9L*count!=bytes.Length||body<4+9L*count||body>row.StoredSize-16)return false;
        var companions=new List<(uint Id,byte Trailer)>();for(int i=0;i<count;i++)if(Word(bytes,20+9*i)==29)companions.Add((Word(bytes,24+9*i),bytes[28+9*i]));
        return companions is [(var id,1)]&&id==pin.Id;
    }
    private static bool PinnedLayout(Pin pin,SegsDocument doc,byte[] original) =>
        original.Length==pin.Stored&&Hash(original)==pin.FullSha&&doc.Version==1&&doc.SegmentCount==pin.Segments&&doc.DataStartOffset==pin.DataStart&&
        doc.DeclaredDecodedLength==pin.Decoded&&doc.DeclaredCompressedSpan==pin.Span&&doc.RawSuffix.Length==pin.SuffixBytes&&Hash(doc.RawSuffix)==pin.SuffixSha&&doc.AlternativeSizeMatchesRawSuffix==true&&
        doc.Chunks.Count==pin.Segments&&doc.Chunks[0].EncodedOffsetTag==1&&doc.Chunks[0].RelativeOffset==0&&doc.Chunks[0].CompressedLength==pin.ChunkBytes&&
        doc.Chunks[0].DecodedLength==65536&&doc.Chunks[0].DecodedExtent.Offset==0&&doc.Chunks[0].PhysicalExtent.PayloadSha256==pin.ChunkSha&&Hash(doc.Chunks[0].DecodedBytes)==pin.DecodedChunkSha&&
        doc.Chunks[1].RelativeOffset==pin.NextOffset&&doc.Gaps.Where(g=>g.OrdinalBeforeChunk==1).ToArray() is [var gap]&&gap.Bytes.Length==pin.NextOffset-pin.ChunkBytes&&
        gap.Bytes.AsSpan().IndexOfAnyExcept((byte)0)<0;
    private static byte[]? TryFit(Pin pin,SegsDocument doc,byte[] original,byte[] compressed,byte[] expected)
    {
        if(original.Length!=pin.Stored||doc.DataStartOffset!=pin.DataStart||doc.Chunks.Count<2||doc.Chunks[0].CompressedLength!=pin.ChunkBytes||doc.Chunks[0].RelativeOffset!=0||
            doc.Chunks[1].RelativeOffset!=pin.NextOffset||pin.NextOffset<=pin.ChunkBytes||pin.DataStart+pin.NextOffset>original.Length||
            BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(16,2))!=pin.ChunkBytes||Word(original,20)!=1||Word(original,28)!=(uint)doc.Chunks[1].EncodedOffsetTag||
            original.AsSpan(pin.DataStart+pin.ChunkBytes,pin.NextOffset-pin.ChunkBytes).IndexOfAnyExcept((byte)0)>=0||
            compressed.Length<6||compressed.Length>ushort.MaxValue||compressed.Length>pin.NextOffset||expected.Length!=65536||!IndependentInflate(compressed,expected))return null;
        var clone=original.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(clone.AsSpan(16,2),checked((ushort)compressed.Length));
        clone.AsSpan(pin.DataStart,pin.NextOffset).Clear();compressed.CopyTo(clone.AsSpan(pin.DataStart));return clone;
    }
    private static bool IndependentInflate(byte[] compressed,byte[] expected)
    {
        try
        {
            if(compressed.Length<6||Big(compressed,compressed.Length-4)!=Adler(expected))return false;
            using var input=new MemoryStream(compressed,false);using var z=new ZLibStream(input,CompressionMode.Decompress,false);
            var result=new byte[expected.Length];z.ReadExactly(result);
            return z.ReadByte()==-1&&result.AsSpan().SequenceEqual(expected);
        }
        catch(InvalidDataException){return false;}catch(IOException){return false;}
    }
    private static uint Adler(byte[] bytes){uint a=1,b=0;foreach(byte value in bytes){a=(a+value)%65521;b=(b+a)%65521;}return (b<<16)|a;}
    private static uint Word(byte[] bytes,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at,4));
    private static uint Big(byte[] bytes,int at)=>BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at,4));
    private static void Write(byte[] bytes,int at,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at,4),value);
    private static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
