using System.Buffers.Binary;
using System.Text;

namespace Deviant.Formats.Animation;

public sealed record GameplayAnimationGraphLabel(string StoredName, ushort GraphNodeId, uint GraphRowIndex,
    uint ClipNativeId, int NameOffset, int ReferenceOffset);
public sealed record GameplayAnimationGraphDocument(uint ContainerNativeId, IReadOnlyList<GameplayAnimationGraphLabel> Labels,
    int ParsedPrefixLength, int RemainingBytes);

/// <summary>Read the exact MG_DATA v37 gameplay graph prefix, stored node names and kind-2 clip references.
/// These are graph-node labels, not original animation filenames or character identities.</summary>
public static class GameplayAnimationGraphReader
{
    public const uint ResourceType=15000;
    public const int MaximumBytes=16*1024*1024;
    private const int MaxNodes=32768, MaxStringBytes=1024;
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static GameplayAnimationGraphDocument Decode(ReadOnlyMemory<byte> bytes,CancellationToken token=default)
    {
        if(bytes.Length>MaximumBytes)throw new InvalidDataException("MG_DATA resource exceeds size limit.");
        int p=0;token.ThrowIfCancellationRequested();
        int comEnd=Section("COM_CONT",6);
        uint? container=null;var references=Count(4096,"COM_CONT references");
        for(int i=0;i<references;i++)
        {
            var type=U32();var id=U32();Skip(1);
            if(type!=29)continue;
            if(container.HasValue)throw new InvalidDataException("MG_DATA has ambiguous container references.");
            container=id;
        }
        if(p!=comEnd||container is null)throw new InvalidDataException("MG_DATA requires a single exact type29 COM_CONT reference.");
        var loadEnd=Section("LOADCONT",2);if(p!=loadEnd)throw new InvalidDataException("Unexpected LOADCONT body.");
        var end=Section("MG_DATA_",37);
        if(end!=bytes.Length||U32()!=1)throw new InvalidDataException("Unsupported MG_DATA v37 envelope/variant.");
        // v37 native entry: 0x14041C300 -> 0x14041C7E0, 0x14041C990, 0x140407F40.
        // Stored request-name and float-parameter name tables precede the graph header.
        for(int i=0,count=Count(MaxNodes,"request names");i<count;i++) _=Name();
        for(int i=0,count=Count(MaxNodes,"parameter names");i<count;i++){_=Name();Skip(4);}
        // 0x1404061A0: 17 global counts, 40 node-kind counts, 13 auxiliary counts.
        int nodes=Count(MaxNodes,"graph nodes");Skip(16*4);
        var kindCounts=new int[40];for(int i=0;i<40;i++)kindCounts[i]=Count(MaxNodes,"graph kind rows");
        Skip(13*4);
        var labels=new List<(string Name,ushort Node,uint Row,int Offset)>();var ids=new HashSet<ushort>();var usedRows=new HashSet<uint>();
        // 0x140405E50: kind/index/name plus stored per-kind row selection. Native pointer math at EF9..F2C.
        for(int i=0;i<nodes;i++)
        {
            token.ThrowIfCancellationRequested();var kind=U32();var node=U16();Skip(8);var (name,nameOffset)=Name();var row=U32();
            if(kind>=40||!ids.Add(node))throw new InvalidDataException("Invalid or duplicate MG_DATA graph node identity.");
            if(kind!=2)continue;
            if(row>=kindCounts[2]||!usedRows.Add(row))throw new InvalidDataException("Invalid or duplicate MG_DATA kind2 row index.");
            labels.Add((name,node,row,nameOffset));
        }
        if(labels.Count!=kindCounts[2])throw new InvalidDataException("MG_DATA kind2 name and row counts disagree.");
        if(kindCounts[1]!=0)throw new InvalidDataException("MG_DATA unsupported kind1 table before clip records.");
        // 0x140410410: three dwords per kind0 row. 0x1404102E0 -> 0x140424210 -> 0x14052C410:
        // kind2 serialized row is 2x40-byte transforms + 8 + 4 + 4x11 + 6 + typed pair.
        Skip(checked(kindCounts[0]*12));var clipStart=p;
        var clipPairs=new (uint Id,int Offset)[kindCounts[2]];
        for(int i=0;i<clipPairs.Length;i++)
        {
            token.ThrowIfCancellationRequested();Skip(142);var referenceOffset=p;var type=U32();var id=U32();
            if(type!=NativeAnimationDataReader.NativeType)throw new InvalidDataException("MG_DATA kind2 clip reference is not type2033.");
            clipPairs[i]=(id,referenceOffset);
        }
        if(p>end||p!=clipStart+kindCounts[2]*150)throw new InvalidDataException("MG_DATA clip table exceeds source extent.");
        var result=labels.Select(l=>new GameplayAnimationGraphLabel(l.Name,l.Node,l.Row,clipPairs[l.Row].Id,l.Offset,clipPairs[l.Row].Offset)).ToArray();
        return new(container.Value,Array.AsReadOnly(result),p,end-p);
        int Section(string tag,uint version){Require(16);if(!bytes.Span.Slice(p,8).SequenceEqual(Encoding.ASCII.GetBytes(tag)))throw new InvalidDataException($"Expected {tag} framing.");p+=8;if(U32()!=version)throw new InvalidDataException($"Unsupported {tag} version.");var length=U32();if(length>bytes.Length-p)throw new InvalidDataException($"Truncated {tag} body.");return checked(p+(int)length);}
        void Require(int count){if(count<0||count>bytes.Length-p)throw new InvalidDataException("Truncated MG_DATA prefix.");}
        void Skip(int count){Require(count);p+=count;}
        uint U32(){Require(4);var n=BinaryPrimitives.ReadUInt32LittleEndian(bytes.Span[p..]);p+=4;return n;}
        ushort U16(){Require(2);var n=BinaryPrimitives.ReadUInt16LittleEndian(bytes.Span[p..]);p+=2;return n;}
        int Count(int maximum,string field){token.ThrowIfCancellationRequested();uint n=U32();if(n>maximum)throw new InvalidDataException($"MG_DATA {field} exceeds configured limit.");return (int)n;}
        (string Name,int Offset) Name(){var length=Count(MaxStringBytes,"name bytes");Require(length);var offset=p;var raw=bytes.Span.Slice(p,length);p+=length;string name;try{name=Utf8.GetString(raw);}catch(DecoderFallbackException){name="";}if(name.Any(char.IsControl))name="";return(name,offset);}
    }
}
