using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;

namespace Deviant.Formats.Scenes;

public sealed record SceneEventNativeReference(uint Type,uint Id,DecodedExtent Extent);
public sealed record SceneEventRawList(IReadOnlyList<uint> Words,DecodedExtent Extent);
public sealed record SceneEventRecord(int Ordinal,string Name,DecodedExtent NameExtent,byte Flag1,byte Flag2,
    IReadOnlyList<SceneEventNativeReference> References,IReadOnlyList<SceneEventRawList> SecondaryLists,DecodedExtent Extent);
public sealed record SceneEventFrame(ResourceIdentity Identity,SourceRevision Revision,uint NativeId,string Name,DecodedExtent NameExtent,
    DecodedExtent PayloadExtent,string PayloadSha256,DecodedExtent EmbeddedChunkExtent,string EmbeddedChunkSha256,
    string EmbeddedChunkKind,ReadOnlyMemory<byte> EmbeddedChunk,IReadOnlyList<SceneEventRecord> Events,
    DecodedExtent UnknownExtent,ReadOnlyMemory<byte> UnknownBytes);

/// <summary>Single-class native FX_EVENTS type2193 FX_EVNT v3. Read only the serialized framing verified by its writer.
/// The embedded chunk is opaque, never executed. Unknown flags, secondary words, and trailing bytes are retained.</summary>
public static class SceneEventReader
{
    public const uint NativeType=2193;
    public const int MaximumPayloadBytes=16*1024*1024,MaximumNameBytes=4096,MaximumEvents=4096,MaximumReferences=65536,MaximumSecondaryWords=65536;
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static SceneEventFrame Read(NativeObjectFrame frame,SourceRevision revision,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(frame);ArgumentNullException.ThrowIfNull(revision);token.ThrowIfCancellationRequested();
        var container=frame.PayloadExtent.Container;
        if(frame.Identity.IndexContentId!=revision.IndexContentId||frame.Identity.MemberPath is null||container.MemberPath is not null||
            container.IndexContentId!=frame.Identity.IndexContentId||container.Ordinal!=frame.Identity.Ordinal||
            frame.PayloadExtent.Offset<0||frame.PayloadExtent.Length!=frame.RawPayload.Length||frame.PayloadExtent.Offset>long.MaxValue-frame.PayloadExtent.Length)
            throw new InvalidDataException("FX event source identity or extent is inconsistent.");
        var raw=frame.RawPayload;
        if(frame.NativeType!=NativeType||frame.ClassCount!=1||raw.Length<24||raw.Length>MaximumPayloadBytes||
            !raw.Span[..16].SequenceEqual(new byte[]{1,0,0,0,70,88,95,69,86,78,84,95,3,0,0,0}))
            throw new InvalidDataException("Unsupported single-class FX_EVNT v3 frame.");
        int at=16,totalReferences=0,totalWords=0,totalLists=0;
        var (name,nameExtent)=ReadName();int byteCount=Count(MaximumPayloadBytes,"embedded chunk");int chunkStart=at;
        Require(byteCount);var chunk=raw.Slice(at,byteCount);at+=byteCount;
        string kind=chunk.Span.StartsWith("\u001bLuaQ"u8)?"Lua 5.1-format chunk (opaque)":"Opaque embedded chunk";
        int eventCount=Count(MaximumEvents,"events");var events=new SceneEventRecord[eventCount];
        for(int i=0;i<eventCount;i++)
        {
            token.ThrowIfCancellationRequested();int start=at;var (eventName,eventNameExtent)=ReadName();Require(2);
            byte flag1=raw.Span[at++],flag2=raw.Span[at++];
            int refCount=Count(MaximumReferences-totalReferences,"typed references");totalReferences+=refCount;
            int listCount=Count(MaximumReferences-totalLists,"secondary lists");totalLists+=listCount;
            Require(checked(refCount*8));var refs=new SceneEventNativeReference[refCount];
            for(int j=0;j<refCount;j++){token.ThrowIfCancellationRequested();int p=at;refs[j]=new(Word(),Word(),Extent(p,8));}
            var lists=new SceneEventRawList[listCount];
            for(int j=0;j<listCount;j++)
            {
                token.ThrowIfCancellationRequested();int p=at;int words=Count(MaximumSecondaryWords-totalWords,"secondary list words");totalWords+=words;
                Require(checked(words*4));var values=new uint[words];for(int k=0;k<words;k++){token.ThrowIfCancellationRequested();values[k]=Word();}
                lists[j]=new(Array.AsReadOnly(values),Extent(p,at-p));
            }
            events[i]=new(i,eventName,eventNameExtent,flag1,flag2,Array.AsReadOnly(refs),Array.AsReadOnly(lists),Extent(start,at-start));
        }
        token.ThrowIfCancellationRequested();return new(frame.Identity,revision,frame.NativeId,name,nameExtent,frame.PayloadExtent,
            Hash(raw.Span),Extent(chunkStart,byteCount),Hash(chunk.Span),kind,chunk,Array.AsReadOnly(events),Extent(at,raw.Length-at),raw[at..]);
        DecodedExtent Extent(int pos,int size)=>new(container,checked(frame.PayloadExtent.Offset+pos),size);
        void Require(int size){if(size<0||at>raw.Length-size)throw new InvalidDataException($"Truncated FX event frame at +{at}.");}
        uint Word(){Require(4);uint value=BinaryPrimitives.ReadUInt32LittleEndian(raw.Span[at..]);at+=4;return value;}
        int Count(int max,string label){uint count=Word();if(count>max)throw new InvalidDataException($"FX event {label} exceeds bounds.");return (int)count;}
        (string,DecodedExtent) ReadName(){int n=Count(MaximumNameBytes,"name bytes");Require(n);int pos=at;at+=n;string label;
            try{label=Utf8.GetString(raw.Span.Slice(pos,n));}catch(DecoderFallbackException){label="<unqualified name bytes>";}
            return (label,Extent(pos,n));}
        static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}

public sealed record SceneEventTarget(SceneEventNativeReference Reference,ReferenceResolution Resolution,
    ResourceIdentity? Entity,ReferenceResolution NodeResolution,ResourceIdentity? Node);
public sealed record SceneEventInspectionRow(SceneEventFrame Frame,SceneEventRecord Event,IReadOnlyList<SceneEventTarget> Targets);
/// <summary>One exact stored event reference to a native entity with a unique scene NODE.
/// This is a reference, not evidence of script ownership or runtime invocation.</summary>
public sealed record SceneEventNodeLink(SceneEventInspectionRow Row,SceneEventTarget Target);
public sealed record SceneEventInspection(SourceRevision Revision,ResourceIdentity Container,IReadOnlyList<SceneEventFrame> Frames,
    IReadOnlyList<SceneEventInspectionRow> Events,IReadOnlyList<string> Diagnostics,
    IReadOnlyDictionary<ResourceIdentity,IReadOnlyList<SceneEventNodeLink>> NodeReferences);

/// <summary>Resolve only typed pairs inside the exact scene section; event source has no spatial origin.</summary>
public static class SceneEventInspector
{
    public static SceneEventInspection Read(SceneSectionDocument section,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(section);token.ThrowIfCancellationRequested();var container=section.SourceContainer;var rev=section.Revision;
        if(container.MemberPath is not null||container.IndexContentId!=rev.IndexContentId||section.Identity!=container with{MemberPath=SceneSectionReader.MemberPath}||
            section.Hierarchy.Container!=container||section.Hierarchy.Revision!=rev||section.Objects.Count>100000)
            throw new ArgumentException("Scene-event inspection requires an exact bounded scene section.",nameof(section));
        var members=new Dictionary<ResourceIdentity,NativeObjectFrame>();var pairs=new Dictionary<(uint,uint),List<ResourceIdentity>>();
        foreach(var f in section.Objects)
        {
            token.ThrowIfCancellationRequested();if(f.Identity.IndexContentId!=container.IndexContentId||f.Identity.Ordinal!=container.Ordinal||
                f.Identity.MemberPath is null||f.PayloadExtent.Container!=container||f.PayloadExtent.Length!=f.RawPayload.Length||f.PayloadExtent.Offset<0||
                f.PayloadExtent.Offset>long.MaxValue-f.PayloadExtent.Length||!members.TryAdd(f.Identity,f))throw new ArgumentException("Foreign or inconsistent scene-event directory member.");
            if(!pairs.TryGetValue((f.NativeType,f.NativeId),out var ids))pairs[(f.NativeType,f.NativeId)]=ids=[];ids.Add(f.Identity);
        }
        var nodes=section.Hierarchy.Nodes.GroupBy(n=>n.Identity).Where(g=>g.Count()==1&&g.First().Record.Revision==rev).Select(g=>g.Key).ToHashSet();
        var frames=new List<SceneEventFrame>();var rows=new List<SceneEventInspectionRow>();var diagnostics=new List<string>();
        var byNode=new Dictionary<ResourceIdentity,List<SceneEventNodeLink>>();
        int totalEvents=0,totalTargets=0;long bytes=0;
        foreach(var source in section.Objects.Where(f=>f.NativeType==SceneEventReader.NativeType))
        {
            token.ThrowIfCancellationRequested();var status=Resolve(source.NativeType,source.NativeId);
            if(status.Status!=ReferenceStatus.Unique){diagnostics.Add($"FX event source {source.NativeId}: ambiguous native identity.");continue;}
            if(bytes>64L*1024*1024-source.RawPayload.Length){diagnostics.Add("FX event source-byte cap reached; additional frames omitted.");break;}
            bytes+=source.RawPayload.Length;
            SceneEventFrame frame;
            try{frame=SceneEventReader.Read(source,rev,token);}catch(InvalidDataException e){diagnostics.Add($"FX event {source.NativeId}: {e.Message}");continue;}
            int count=frame.Events.Sum(e=>e.References.Count);
            if(totalEvents>16384-frame.Events.Count||totalTargets>100000-count){diagnostics.Add("Scene event metadata cap reached; additional frames omitted.");break;}
            totalEvents+=frame.Events.Count;totalTargets+=count;frames.Add(frame);
            foreach(var e in frame.Events)
            {
                token.ThrowIfCancellationRequested();var targets=new List<SceneEventTarget>(e.References.Count);
                foreach(var r in e.References)
                {
                    token.ThrowIfCancellationRequested();var resolved=Resolve(r.Type,r.Id);var nodeResolution=new ReferenceResolution(ReferenceStatus.Unresolved,[],"Not an exact qualified ENTITY node edge.");
                    ResourceIdentity? entity=null,node=null;
                    if(resolved is {Status:ReferenceStatus.Unique,Candidates.Count:1}&&new SceneEntityReader().TryRead(members[resolved.Candidates[0]],out var ent,out _,token)&&ent is not null)
                    {
                        entity=ent.Identity;
                        if(ent.Node is {ResourceType:NodeRecordReader.NativeType} reference&&uint.TryParse(reference.Id,NumberStyles.None,CultureInfo.InvariantCulture,out var id))
                        {
                            nodeResolution=Resolve(NodeRecordReader.NativeType,id);
                            if(nodeResolution is {Status:ReferenceStatus.Unique,Candidates.Count:1}&&nodes.Contains(nodeResolution.Candidates[0]))node=nodeResolution.Candidates[0];
                            else if(nodeResolution.Status==ReferenceStatus.Unique)nodeResolution=new(ReferenceStatus.Unresolved,nodeResolution.Candidates,"Matching NODE frame has no qualified scene hierarchy node.");
                        }
                    }
                    targets.Add(new(r,resolved,entity,nodeResolution,node));
                }
                var row=new SceneEventInspectionRow(frame,e,targets.AsReadOnly());rows.Add(row);
                // The existing total-target cap also bounds this reverse table.
                // Never join by event name, numeric ID alone, or mesh identity.
                foreach(var target in targets)
                {
                    token.ThrowIfCancellationRequested();
                    if(target.Node is not {} qualifiedNode||target.Entity is null||
                       target.Resolution is not {Status:ReferenceStatus.Unique,Candidates.Count:1}||
                       target.NodeResolution is not {Status:ReferenceStatus.Unique,Candidates.Count:1}||
                       target.Resolution.Candidates[0]!=target.Entity||target.NodeResolution.Candidates[0]!=qualifiedNode)continue;
                    if(!byNode.TryGetValue(qualifiedNode,out var links))byNode[qualifiedNode]=links=[];
                    links.Add(new(row,target));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        var nodeReferences=new System.Collections.ObjectModel.ReadOnlyDictionary<ResourceIdentity,IReadOnlyList<SceneEventNodeLink>>(
            byNode.ToDictionary(pair=>pair.Key,pair=>(IReadOnlyList<SceneEventNodeLink>)pair.Value.AsReadOnly()));
        token.ThrowIfCancellationRequested();
        return new(rev,container,frames.AsReadOnly(),rows.AsReadOnly(),diagnostics.AsReadOnly(),nodeReferences);
        ReferenceResolution Resolve(uint type,uint id)
        {
            if(type==0&&id==0)return new(ReferenceStatus.Unresolved,[],"No reference stored.");
            if(!pairs.TryGetValue((type,id),out var identities))return new(ReferenceStatus.Missing,[],"No matching member in this exact section.");
            return new(identities.Count==1?ReferenceStatus.Unique:ReferenceStatus.Ambiguous,identities.AsReadOnly());
        }
    }
}
