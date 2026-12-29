using System.Buffers.Binary;
using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;
public sealed record CinematicRigKeyMetadata(ResourceIdentity Skeleton,ResourceIdentity NodeArray,SourceRevision Revision,
    IReadOnlyList<uint> Keys,DecodedExtent SkeletonExtent,DecodedExtent NodeArrayExtent);

/// <summary>Exact selected model SKELETON/NODEAR metadata; frame extent walking only, never geometry loads.</summary>
public static class CinematicRigKeyReader
{
    public const int MaximumSelectedPayload=4*1024*1024;
    public static async Task<CinematicRigKeyMetadata> ReadAsync(CinematicCharacterCatalogMetadata model,SourceRevision revision,long storedSize,
        Func<long,int,CancellationToken,Task<byte[]>> read,AssetMemoryBudget budget,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();if(!model.HasUniqueRigDirectoryCandidate||model.Container is not {} container||container.IndexContentId!=revision.IndexContentId)
            throw new InvalidDataException("Unqualified authored model rig directory.");
        var logical=await SceneNativeSchemaIndex.LogicalSource.OpenAsync(storedSize,read,token).ConfigureAwait(false);
        var h=await logical.ReadAsync(0,24,token).ConfigureAwait(false);if(!h.AsSpan(0,8).SequenceEqual("DC_INFO "u8)||Word(h,8)!=3)throw new InvalidDataException("Unsupported rig directory.");
        uint body=Word(h,12),count=Word(h,20);if(count>NativeObjectDirectoryReader.MaximumObjects||body!=8+count*8L||body>2*1024*1024-16)throw new InvalidDataException("Rig directory bounds.");
        var directory=await logical.ReadAsync(0,(int)(16+body),token).ConfigureAwait(false);
        if(Convert.ToHexString(SHA256.HashData(directory)).ToLowerInvariant()!=model.DirectorySha256)throw new ArchiveException("SourceChanged","Authored rig directory changed.");
        var matches=Enumerable.Range(0,(int)count).Where(i=> (Word(directory,24+i*8)==2013||Word(directory,24+i*8)==2138)&&Word(directory,28+i*8)==model.SkeletonIds[0]).ToArray();
        if(matches.Length!=2||matches.Select(i=>Word(directory,24+i*8)).Distinct().Count()!=2)throw new InvalidDataException("Ambiguous rig directory members.");
        long dataAt=16+body;var dh=await logical.ReadAsync(dataAt,16,token).ConfigureAwait(false);uint v=Word(dh,8),size=Word(dh,12);
        if(!dh.AsSpan(0,8).SequenceEqual("DC_DATA "u8)||v is not(22 or 23))throw new InvalidDataException("Unsupported rig data header.");
        long at=dataAt+16,end=checked(at+size);if(end>logical.Length||logical.Direct&&end!=logical.Length)throw new InvalidDataException("Rig data extent mismatch.");
        NativeObjectFrame? skeleton=null,nodeArray=null;using var scratch=budget.Reserve(64L*1024*1024,"selected rig structural metadata");
        for(int i=0;i<=matches.Max();i++)
        {
            token.ThrowIfCancellationRequested();uint type=Word(directory,24+i*8),id=Word(directory,28+i*8);if(type is 4091 or 4092||at>end-13)throw new InvalidDataException("Unsupported ordered rig object directory.");
            long headerAt=at;var raw=await logical.ReadAsync(at,13,token).ConfigureAwait(false);uint payload=Word(raw,0);int header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,v);
            if(raw[4]==1&&v==23){if(at>end-18)throw new InvalidDataException("Truncated native wrapper.");raw=await logical.ReadAsync(at,18,token).ConfigureAwait(false);header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,v);}
            at=checked(at+header);if(at>end-payload)throw new InvalidDataException("Rig member exceeds data extent.");
            if(matches.Contains(i))
            {
                if(payload>MaximumSelectedPayload)throw new InvalidDataException("Selected rig payload exceeds metadata bound.");
                var fullHeader=await logical.ReadAsync(headerAt,header,token).ConfigureAwait(false);var content=new byte[(int)payload];
                for(int done=0;done<content.Length;){int n=Math.Min(2*1024*1024,content.Length-done);var b=await logical.ReadAsync(at+done,n,token).ConfigureAwait(false);b.CopyTo(content,done);done+=n;}
                var frame=new NativeObjectFrame(container with{MemberPath=$"dc-object/{i}/{type}/{id}"},i,type,id,new(container,24+i*8,8),new(container,headerAt,header),new(container,at,payload),fullHeader,content,fullHeader[4],Word(fullHeader,5),Word(fullHeader,9),payload>=4?Word(content,0):null);
                if(type==2013)skeleton=frame;else nodeArray=frame;
            }
            at+=payload;
        }
        if(skeleton is null||nodeArray is null)throw new InvalidDataException("Missing selected rig member.");
        if(!new SceneEntityReader().TryRead(skeleton,out var entity,out var error,token)||entity is null)throw new InvalidDataException(error??"Skeleton entity unavailable.");
        if(!new NativeSkeletonReader().TryRead(skeleton,entity,out var sk,out error,token)||sk is null)throw new InvalidDataException(error??"Skeleton structure unavailable.");
        var prefix=new NativeNodeArrayReader().Read(nodeArray,revision,[],token:token);var bodyDoc=new NativeNodeArrayBodyReader().Read(prefix,token:token);
        if(bodyDoc.Value is not {} nodes)throw new InvalidDataException(string.Join("; ",bodyDoc.Diagnostics));
        if(!new NativeSkeletonNodeArrayBindingReader().TryRead(sk,revision,nodes,out var binding,out error,token)||binding is null)
            throw new InvalidDataException(error??"Exact skeleton node-array binding unavailable.");
        return new(binding.SkeletonIdentity,binding.NodeArrayIdentity,revision,Array.AsReadOnly(binding.Entries.Select(e=>e.Descriptor.Key).ToArray()),binding.SkeletonExtent,binding.NodeArrayExtent);
    }
    private static uint Word(ReadOnlySpan<byte> b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
}
