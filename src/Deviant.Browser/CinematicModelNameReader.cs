using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Models;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;

/// <summary>Optional exact model-authored head context, not a live performer or a role alias.
/// All physical source reads are charged to the caller-supplied cap.</summary>
public static class CinematicModelNameReader
{
    public const int MaximumReadBytes=16*1024*1024;
    private static readonly UTF8Encoding Utf8=new(false,true);
    public sealed record Result(QualifiedHeadContext? Evidence,long ReadBytes,string? Diagnostic);
    private sealed record Entry(int Index,uint Type,uint Id,long HeaderAt,byte[] Header,long PayloadAt,int PayloadLength);
    public static async Task<Result> ReadAsync(ArchiveSnapshot source,ResourceIdentity catalog,ResourceIdentity container,uint? rigId,
        AssetMemoryBudget budget,long maximumBytes=MaximumReadBytes,CancellationToken token=default,Action<int>? account=null)
    {
        long consumed=0;token.ThrowIfCancellationRequested();
        if(maximumBytes<1||maximumBytes>MaximumReadBytes)throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        var resolver=new ArchiveResourceResolver(source);var revisions=new FileRevisionProvider();

        try
        {
            using var scratch=budget.Reserve(16L*1024*1024,"optional model name structural metadata");
            if(catalog.IndexContentId!=source.IndexContentId||container.IndexContentId!=source.IndexContentId||
                catalog.MemberPath is not null||container.MemberPath is not null||catalog.Ordinal<0||container.Ordinal<0||
                catalog.Ordinal>=source.Records.Count||container.Ordinal>=source.Records.Count)throw new InvalidDataException("Foreign model identity.");
            var c=source.Records[(int)catalog.Ordinal];var row=source.Records[(int)container.Ordinal];
            if(c.Ordinal!=catalog.Ordinal||row.Ordinal!=container.Ordinal||c.Type!=3||row.Type!=29||c.Validity!=ResourceValidity.Valid||row.Validity!=ResourceValidity.Valid||
                c.StoredSize is <36 or >36884||source.Records.Count(r=>r.Type==3&&r.Id==c.Id)!=1||
                source.Records.Count(r=>r.Type==29&&r.Id==row.Id)!=1)throw new InvalidDataException("Missing or ambiguous catalog/container.");
            var b=await Read(catalog,0,(int)c.StoredSize,token).ConfigureAwait(false);
            uint n=Word(b,16);
            if(!b.AsSpan(0,8).SequenceEqual("COM_CONT"u8)||Word(b,8)!=6||n>4096||Word(b,12)!=4+9L*n||20L+9L*n+16!=b.Length||
                !b.AsSpan(b.Length-16,8).SequenceEqual("LOADCONT"u8)||Word(b,b.Length-8)!=2||Word(b,b.Length-4)!=0)
                throw new InvalidDataException("Unsupported catalog metadata.");
            var refs=Enumerable.Range(0,(int)n).Where(i=>Word(b,20+i*9)==29).Select(i=>Word(b,24+i*9)).ToArray();
            if(refs.Length!=1||refs[0]!=row.Id)throw new InvalidDataException("Catalog model identity disagrees.");
            var logical=await SceneNativeSchemaIndex.LogicalSource.OpenAsync(row.StoredSize,(o,l,t)=>Read(container,o,l,t),token).ConfigureAwait(false);
            var h=await logical.ReadAsync(0,24,token).ConfigureAwait(false);
            uint body=Word(h,12),count=Word(h,20);
            if(!h.AsSpan(0,8).SequenceEqual("DC_INFO "u8)||Word(h,8)!=3||count>NativeObjectDirectoryReader.MaximumObjects||
                body!=8+8L*count||body>2*1024*1024-16)throw new InvalidDataException("Unsupported native directory.");
            var directory=await logical.ReadAsync(0,(int)(16+body),token).ConfigureAwait(false);
            var rigIndices=Enumerable.Range(0,(int)count).Where(i=>Word(directory,24+i*8)==2013).ToArray();
            if(rigIndices.Length!=1||rigId is {} expectedRig&&Word(directory,28+rigIndices[0]*8)!=expectedRig)throw new InvalidDataException("Exact sole rig unavailable.");
            long at=16+body;var dh=await logical.ReadAsync(at,16,token).ConfigureAwait(false);uint version=Word(dh,8);
            if(!dh.AsSpan(0,8).SequenceEqual("DC_DATA "u8)||version is not(22 or 23))throw new InvalidDataException("Unsupported native data header.");
            at+=16;long end=checked(at+Word(dh,12));
            if(end>logical.Length||logical.Direct&&end!=logical.Length)throw new InvalidDataException("Native data extent mismatch.");
            var entries=new List<Entry>();
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();uint type=Word(directory,24+i*8),id=Word(directory,28+i*8);
                if(type is 4091 or 4092||at>end-13)throw new InvalidDataException("Unsupported ordered directory.");
                long start=at;var raw=await logical.ReadAsync(at,13,token).ConfigureAwait(false);uint payload=Word(raw,0);
                int header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,version);
                if(header!=13)
                {
                    if(at>end-18)throw new InvalidDataException("Truncated wrapper.");
                    raw=await logical.ReadAsync(at,18,token).ConfigureAwait(false);header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,version);
                }
                at+=header;if(payload>int.MaxValue||at>end-payload)throw new InvalidDataException("Native member extent mismatch.");
                if(type is 2013 or 2130)entries.Add(new(i,type,id,start,raw,at,(int)payload));
                at+=payload;
            }
            var rigEntry=entries.Single(e=>e.Type==2013);
            if(rigEntry.PayloadLength>NativeMeshPrefixReader.MaximumPayloadBytes)throw new InvalidDataException("Selected rig exceeds metadata limit.");
            using var rigMemory=budget.Reserve(checked(2L*rigEntry.PayloadLength+65536),"optional model rig frame");
            var rig=await Frame(rigEntry,NativeMeshPrefixReader.MaximumPayloadBytes).ConfigureAwait(false);
            if(!new SceneEntityReader().TryRead(rig,out var entity,out _,token)||entity is null||
               !new NativeMeshPrefixReader().TryRead(rig,entity,out var mesh,out _,token)||mesh is null)
                throw new InvalidDataException("Native rig mesh relation unavailable.");
            if(mesh.GroupIndex>=NativeMeshDataReader.MaximumGroups)throw new InvalidDataException("Linked mesh group exceeds supported bounds.");
            var links=new List<Entry>();
            foreach(var lod in mesh.Lods)
            {
                var reference=lod.MeshData;
                if(reference.Namespace!=IdentifierNamespace.Native||reference.ResourceType!=2130||reference.Owner!=rig.Identity||
                    !uint.TryParse(reference.Id,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out uint id))
                    throw new InvalidDataException("Foreign or untyped native mesh relation.");
                var matches=entries.Where(e=>e.Type==2130&&e.Id==id).Take(2).ToArray();
                if(matches.Length!=1)throw new InvalidDataException("Missing or ambiguous linked mesh.");
                if(!links.Contains(matches[0]))links.Add(matches[0]);
            }
            var contexts=new List<QualifiedHeadContext>();
            foreach(var entry in links)
            {
                if(entry.PayloadLength>NativeMeshDataReader.MaximumMetadataBytes)throw new InvalidDataException("Mesh metadata exceeds supported limit.");
                using var payloadMemory=budget.Reserve(checked(entry.PayloadLength*2L+2L*1024*1024),"optional linked mesh metadata");
                var frame=await Frame(entry,NativeMeshDataReader.MaximumMetadataBytes).ConfigureAwait(false);
                if(!new NativeMeshNameReader().TryReadInventoryHints(frame,(int)mesh.GroupIndex,out var hints,out _,4096,4096,1024*1024,token)||
                    hints is null||!hints.ShapeNamesComplete||hints.OmittedShapeNameCountsByGroup.GetValueOrDefault((int)mesh.GroupIndex)!=0)
                    throw new InvalidDataException("Complete linked head label metadata unavailable.");
                var labels=hints.ShapeNames.Select(x=>(Text:Utf8.GetString(x.RawBytes.Span),Extent:x.BytesExtent)).ToArray();
                if(!TryPair(labels.Select(x=>x.Text),out var prefix,out var suffix,out bool conflict))
                {
                    if(conflict)throw new InvalidDataException("Ambiguous stored head context.");
                    continue;
                }
                var left=labels.Single(x=>x.Text==prefix+".L_EyeLid_BS"+suffix);var right=labels.Single(x=>x.Text==prefix+".R_EyeLid_BS"+suffix);
                contexts.Add(new(prefix!,frame.Identity,Convert.ToHexString(SHA256.HashData(frame.RawPayload.Span)),mesh.GroupIndex,left.Text,right.Text,left.Extent,right.Extent));
            }
            token.ThrowIfCancellationRequested();
            if(revisions.Capture(source.IndexPath)!=source.IndexStamp||source.Volumes.Where(v=>v.Package==c.Package||v.Package==row.Package).Any(v=>revisions.Capture(v.FilePath)!=v.Stamp))
                throw new ArchiveException("SourceChanged","Model name source changed.");
            // Repeated exact observations across distinct linked LOD frames are permitted; differing raw namespace, prefix or suffix are not.
            var result=contexts.Select(x=>(x.StoredPrefix,x.LeftLabel,x.RightLabel)).Distinct().Count()==1?contexts[0]:null;
            return new(result,consumed,result is null?"No unique stored bilateral head context.":null);

            async Task<NativeObjectFrame> Frame(Entry e,int max)
            {
                if(e.PayloadLength>max)throw new InvalidDataException("Selected native frame exceeds metadata limit.");
                var fullHeader=await logical.ReadAsync(e.HeaderAt,checked((int)(e.PayloadAt-e.HeaderAt)),token).ConfigureAwait(false);
                var bytes=new byte[e.PayloadLength];
                for(int done=0;done<bytes.Length;){int length=Math.Min(2*1024*1024,bytes.Length-done);var chunk=await logical.ReadAsync(e.PayloadAt+done,length,token).ConfigureAwait(false);chunk.CopyTo(bytes,done);done+=length;}
                return new(container with{MemberPath=$"dc-object/{e.Index}/{e.Type}/{e.Id}"},e.Index,e.Type,e.Id,new(container,24+e.Index*8,8),new(container,e.HeaderAt,fullHeader.Length),new(container,e.PayloadAt,e.PayloadLength),fullHeader,bytes,fullHeader[4],Word(fullHeader,5),Word(fullHeader,9),bytes.Length>=4?Word(bytes,0):null);
            }
        }
        catch(ArchiveException e)when(e.Code=="SourceChanged"){throw;}
        catch(Exception e)when(e is InvalidDataException or DecoderFallbackException or OverflowException or IOException)
        {return new(null,consumed,e.Message);}
        async Task<byte[]> Read(ResourceIdentity id,long at,int length,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(length<0||consumed>maximumBytes-length)throw new InvalidDataException("Optional model name metadata I/O cap reached.");
            consumed+=length;account?.Invoke(length);return await resolver.ReadAsync(id,at,length,ct).ConfigureAwait(false);
        }
    }
    public static string? DisplayName(QualifiedHeadContext evidence)
    {
        if(!TryPair([evidence.LeftLabel,evidence.RightLabel],out var prefix,out _,out _)||
           prefix!=evidence.StoredPrefix||!TryHeadPrefix(prefix!,out var actor,out var variant))return null;
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(actor.ToLowerInvariant())+" "+variant;
    }

    // Some authored characters serialize the exact same bilateral head-context profile
    // without the _CHA_: namespace; other observed writers number both eyelid channels BS1.
    // Retain literal labels and require one identical namespace+prefix+suffix pair.
    public static bool TryPrefix(IEnumerable<string> labels,out string? prefix,out bool conflict)
        =>TryPair(labels,out prefix,out _,out conflict);

    private static bool TryPair(IEnumerable<string> labels,out string? prefix,out string? suffix,out bool conflict)
    {
        const string left=".L_EyeLid_BS",right=".R_EyeLid_BS";
        var contexts=labels.Where(n=>n.Contains("_HEAD_BS"+left,StringComparison.Ordinal)||
            n.Contains("_HEAD_BS"+right,StringComparison.Ordinal)).Take(3).ToArray();
        prefix=null;suffix=null;conflict=false;if(contexts.Length==0)return false;
        if(contexts.Length!=2||!TryLabel(contexts[0],out var a,out var sa,out bool la)||
            !TryLabel(contexts[1],out var b,out var sb,out bool lb)||a!=b||sa!=sb||la==lb)
        {conflict=true;return false;}
        prefix=a;suffix=sa;return true;

        static bool TryLabel(string label,out string? p,out string? s,out bool isLeft)
        {
            int at=label.LastIndexOf("_HEAD_BS"+left,StringComparison.Ordinal);
            isLeft=at>=0;if(!isLeft)at=label.LastIndexOf("_HEAD_BS"+right,StringComparison.Ordinal);
            p=null;s=null;if(at<0)return false;
            int end=at+"_HEAD_BS".Length;
            var nativePrefix=label[..end];var number=label[(end+(isLeft?left.Length:right.Length))..];
            if(number is not ("" or "1")||!TryHeadPrefix(nativePrefix,out _,out _))return false;
            p=nativePrefix;s=number;return true;
        }
    }

    private static bool TryHeadPrefix(string prefix,out string actor,out string variant)
    {
        const string marker="_CHA_:",tail="_HEAD_BS";
        actor="";variant="";
        if(!prefix.EndsWith(tail,StringComparison.Ordinal))return false;
        var name=prefix[(prefix.StartsWith(marker,StringComparison.Ordinal)?marker.Length:0)..^tail.Length];
        int split=name.IndexOf('_');
        if(split is <1 or >64||split==name.Length-1)return false;
        actor=name[..split];variant=name[(split+1)..];
        if(!char.IsAsciiLetter(actor[0])||actor.Any(c=>!char.IsAsciiLetterOrDigit(c))||
           actor.Equals("collidable",StringComparison.OrdinalIgnoreCase)||actor.Equals("collider",StringComparison.OrdinalIgnoreCase)||
           actor.Equals("collision",StringComparison.OrdinalIgnoreCase)||variant.Length>128||
           !char.IsAsciiLetterOrDigit(variant[0])||!char.IsAsciiLetterOrDigit(variant[^1])||
           variant.Any(c=>!(char.IsAsciiLetterOrDigit(c)||c is '_' or '-')))return false;
        return true;
    }
    private static uint Word(ReadOnlySpan<byte> b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
}
