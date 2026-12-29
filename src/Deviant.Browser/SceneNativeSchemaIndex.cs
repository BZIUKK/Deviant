using System.Buffers.Binary;
using System.Diagnostics;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Containers;
using Deviant.Formats.Scenes;

namespace Deviant.Browser;
public sealed record SceneSchemaCensusProgress(int Visited,int Total);
public sealed record SceneSchemaExample(ResourceIdentity Scene,uint NativeId,int FrameIndex,DecodedExtent Payload);
public sealed record SceneSchemaCensusRow(SceneNativeSchemaProfile Profile,long Instances,int Scenes,IReadOnlyList<SceneSchemaExample> Examples);
public sealed record SceneSchemaSectionReceipt(ResourceIdentity Scene,int Frames,int Profiles);

/// <summary>Opt-in entire exact type29/type2202 DEP scene-root population. Reads only needed directory/frame/class prefixes;
/// source revision-bound count summaries, no full model/container extraction or persistent cache.</summary>
public sealed class SceneNativeSchemaIndex:IDisposable
{
    public const long MaximumPhysicalReadBytes=512L*1024*1024;
    private const int MaximumRoots=4096,MaximumProfiles=4096,MaximumFrames=1_000_000;
    private readonly ArchiveSnapshot snapshot;private readonly FileStamp dependencyStamp;private readonly HashSet<uint> packages;
    private readonly AssetMemoryBudget.Reservation retained;private bool disposed;
    public SourceRevision Revision{get;}public int Candidates{get;}public int QualifiedSections=>Sections.Count;
    public long Frames{get;}public long PhysicalBytesRead{get;}public IReadOnlyList<SceneSchemaCensusRow> Rows{get;}
    public IReadOnlyList<SceneSchemaSectionReceipt> Sections{get;}public IReadOnlyList<string> Diagnostics{get;}
    private SceneNativeSchemaIndex(ArchiveSnapshot snapshot,FileStamp depStamp,HashSet<uint> packages,int candidates,long frames,long physical,
        IReadOnlyList<SceneSchemaCensusRow> rows,IReadOnlyList<SceneSchemaSectionReceipt> sections,IReadOnlyList<string> diagnostics,AssetMemoryBudget.Reservation retained)
    {this.snapshot=snapshot;dependencyStamp=depStamp;this.packages=packages;Candidates=candidates;Frames=frames;PhysicalBytesRead=physical;Rows=rows;Sections=sections;Diagnostics=diagnostics;this.retained=retained;Revision=new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);}
    private sealed class CountRow(SceneNativeSchemaProfile profile){public SceneNativeSchemaProfile Profile=profile;public long Instances;public int Scenes;public List<SceneSchemaExample> Examples=[];}
    public static async Task<SceneNativeSchemaIndex> ReadAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
    {
        token.ThrowIfCancellationRequested();ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(budget);var watch=Stopwatch.StartNew();
        var provider=new FileRevisionProvider();var path=Path.ChangeExtension(snapshot.IndexPath,".dep");var stamp=provider.Capture(path);
        if(!stamp.Exists||stamp.Length<28||stamp.Length>64L*1024*1024)throw new InvalidDataException("Scene dependency sidecar unavailable or exceeds bound.");
        if(provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp)throw new ArchiveException("SourceChanged","Scene schema index source changed.");
        long physical=checked(stamp.Length+snapshot.IndexStamp.Length);if(physical>MaximumPhysicalReadBytes)throw new InvalidDataException("Scene schema input limit.");
        IReadOnlyList<int> owners;
        using(var depMemory=budget.Reserve(stamp.Length+1024*1024,"scene schema dependency metadata"))
        {
            byte[] dep=new byte[checked((int)stamp.Length)];await using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true))
            {if(f.Length!=stamp.Length)throw new ArchiveException("SourceChanged","Scene dependency extent changed.");await f.ReadExactlyAsync(dep,token).ConfigureAwait(false);}
            if(provider.Capture(path)!=stamp)throw new ArchiveException("SourceChanged","Scene dependency source changed.");
            owners=new SceneDependencyReader().FindSceneOwners(dep,snapshot,token);
        }
        if(owners.Count>MaximumRoots)throw new InvalidDataException("Scene schema root count exceeds bound.");
        var entries=new Dictionary<SceneNativeSchemaKey,CountRow>();var sections=new List<SceneSchemaSectionReceipt>();var diagnostics=new List<string>();var packages=new HashSet<uint>();long frames=0;
        using var scratch=budget.Reserve(8L*1024*1024,"scene schema streamed prefix scratch and summaries");
        using var pinned=ArchiveSourceSession.Acquire(snapshot,(size,category)=>budget.Reserve(size,category));var resolver=new ArchiveResourceResolver(snapshot);
        int visited=0;
        foreach(int ord in owners.OrderBy(o=>snapshot.Records[o].Package).ThenBy(o=>snapshot.Records[o].Offset))
        {
            token.ThrowIfCancellationRequested();if(watch.Elapsed>TimeSpan.FromMinutes(3))throw new InvalidDataException("Scene schema census time cap.");
            if(visited%4==0)progress?.Report(new(visited,owners.Count));visited++;
            var row=snapshot.Records[ord];packages.Add(row.Package);var identity=new ResourceIdentity(snapshot.IndexContentId,ord);
            try
            {
                if(row.Type!=29||row.Validity!=ResourceValidity.Valid||row.StoredSize<16)throw new InvalidDataException("Source unavailable.");
                var logical=await LogicalSource.OpenAsync(row.StoredSize,ReadPhysical,token).ConfigureAwait(false);
                var local=await ReadDirectoryAsync(identity,logical,token).ConfigureAwait(false);
                int count=local.Sum(x=>x.Value.Count);
                if(frames>MaximumFrames-count)throw new InvalidDataException("Scene schema frame cap.");
                if(entries.Count+local.Keys.Count(k=>!entries.ContainsKey(k))>MaximumProfiles)throw new InvalidDataException("Scene schema distinct profile cap.");
                frames+=count;sections.Add(new(identity,count,local.Count));
                foreach(var (key,value) in local)
                {
                    if(!entries.TryGetValue(key,out var entry))entries[key]=entry=new(value.Profile);
                    entry.Instances+=value.Count;entry.Scenes++;if(entry.Examples.Count<4)entry.Examples.Add(value.Example);
                }
            }
            catch(ArchiveException e) when(e.Code!="SourceChanged"&&e.Code!="AssetMemoryLimit"){diagnostics.Add($"Scene {ord}: {e.Code}: {e.Message}");}
            catch(InvalidDataException e) when(!e.Message.Contains("census",StringComparison.OrdinalIgnoreCase)&&!e.Message.Contains("cap",StringComparison.OrdinalIgnoreCase)){diagnostics.Add($"Scene {ord}: {e.Message}");}
            async Task<byte[]> ReadPhysical(long offset,int length,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();if(length<0||physical>MaximumPhysicalReadBytes-length)throw new InvalidDataException("Scene schema census physical I/O cap.");
                if(watch.Elapsed>TimeSpan.FromMinutes(3))throw new InvalidDataException("Scene schema census time cap.");physical+=length;
                return await resolver.ReadAsync(identity,offset,length,ct).ConfigureAwait(false);
            }
        }
        token.ThrowIfCancellationRequested();progress?.Report(new(owners.Count,owners.Count));
        var rows=entries.Values.Select(e=>new SceneSchemaCensusRow(e.Profile,e.Instances,e.Scenes,e.Examples.AsReadOnly())).OrderByDescending(e=>e.Instances).ThenBy(e=>e.Profile.Key.NativeType).ToArray();
        var memory=budget.Reserve(checked(4096L+rows.Length*2048L+sections.Count*256L+diagnostics.Sum(s=>256L+s.Length*2L)),"scene schema retained summary");
        var index=new SceneNativeSchemaIndex(snapshot,stamp,packages,owners.Count,frames,physical,Array.AsReadOnly(rows),sections.AsReadOnly(),diagnostics.AsReadOnly(),memory);
        try{index.EnsureCurrent(snapshot);return index;}catch{index.Dispose();throw;}
    }
    private sealed record Local(SceneNativeSchemaProfile Profile,int Count,SceneSchemaExample Example);
    private static async Task<Dictionary<SceneNativeSchemaKey,Local>> ReadDirectoryAsync(ResourceIdentity identity,LogicalSource source,CancellationToken token)
    {
        var h=await source.ReadAsync(0,24,token).ConfigureAwait(false);if(!h.AsSpan(0,8).SequenceEqual("DC_INFO "u8)||Word(h,8)!=3)throw new InvalidDataException("Unqualified DC_INFO header.");
        uint dl=Word(h,12),count=Word(h,20);if(count>NativeObjectDirectoryReader.MaximumObjects||dl!=8L+count*8L)throw new InvalidDataException("Invalid DC_INFO rows.");
        var directory=await source.ReadAsync(24,checked((int)count*8),token).ConfigureAwait(false);long dataAt=16L+dl;
        var dh=await source.ReadAsync(dataAt,16,token).ConfigureAwait(false);uint v=Word(dh,8),size=Word(dh,12);
        if(!dh.AsSpan(0,8).SequenceEqual("DC_DATA "u8)||v is not (22 or 23))throw new InvalidDataException("Unqualified DC_DATA header.");
        long at=dataAt+16,end=checked(at+size);if(end>source.Length||source.Direct&&end!=source.Length)throw new InvalidDataException("Invalid DC_DATA extent.");
        int environments=0;bool qualifiedEnvironment=false;var summaries=new Dictionary<SceneNativeSchemaKey,Local>();
        for(int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();uint type=Word(directory,i*8),native=Word(directory,i*8+4);if(type is 4091 or 4092||at>end-13)throw new InvalidDataException("Unqualified native frame directory.");
            var raw=await source.ReadAsync(at,13,token).ConfigureAwait(false);uint payload=Word(raw,0);int header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,v);
            if(raw[4]==1&&v==23){if(at>end-18)throw new InvalidDataException("Truncated native wrapper.");raw=await source.ReadAsync(at,18,token).ConfigureAwait(false);header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,v);}
            at=checked(at+header);if(at>end-payload)throw new InvalidDataException("Native frame exceeds declared body.");
            var profile=await SceneNativeSchemaRegistry.ReadPrefixAsync(type,at,payload,source.ReadAsync,token).ConfigureAwait(false);
            if(type==SceneEnvironmentReader.NativeType){environments++;qualifiedEnvironment=profile.Key==new SceneNativeSchemaKey(type,"SCN_GLBL:17",1,1)&&payload==167;}
            if(summaries.TryGetValue(profile.Key,out var previous))summaries[profile.Key]=previous with{Count=previous.Count+1};
            else {if(summaries.Count>=MaximumProfiles)throw new InvalidDataException("Scene schema distinct profile cap.");summaries.Add(profile.Key,new(profile,1,new(identity,native,i,new(identity,at,payload))));}
            at+=payload;
        }
        if(environments!=1||!qualifiedEnvironment)throw new InvalidDataException("Scene root lacks one exact SCN_GLBL v17 environment.");
        return summaries;
    }
    private sealed class LogicalSource
    {
        private sealed record Segment(long Logical,long Physical,int Stored,int Decoded,bool Compressed);
        private readonly Func<long,int,CancellationToken,Task<byte[]>> read;private Segment[] segments=[];private int cached=-1;private byte[] cache=[];private long decoded,suffix;
        private LogicalSource(Func<long,int,CancellationToken,Task<byte[]>> read){this.read=read;}
        public bool Direct{get;private set;}public long Length{get;private set;}
        public static async Task<LogicalSource> OpenAsync(long stored,Func<long,int,CancellationToken,Task<byte[]>> read,CancellationToken token)
        {
            var s=new LogicalSource(read);var h=await read(0,16,token).ConfigureAwait(false);
            if(h.AsSpan(0,5).SequenceEqual("QZIP\0"u8)){s.Direct=true;s.Length=stored-5;return s;}
            if(!h.AsSpan(0,4).SequenceEqual("segs"u8)||Half(h,4)!=1)throw new InvalidDataException("Unqualified scene SEGS header.");
            int count=Half(h,6);uint dec=Word(h,8),span=Word(h,12);if(count is <1 or >16384||dec==0||dec>512L*1024*1024||span==0)throw new InvalidDataException("Scene SEGS table bounds.");
            long start=(16L+8L*count+15)&~15L;long end=checked(start+span);if(end>stored)throw new InvalidDataException("Scene SEGS span outside source.");
            var table=await read(16,count*8,token).ConfigureAwait(false);var segments=new Segment[count];long logical=0;
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();int cs=Half(table,i*8),ds=Half(table,i*8+2);uint off=Word(table,i*8+4);bool compressed=(off&1)!=0;long rel=off&~1u;
                if(ds==0)ds=65536;if(cs==0&&!compressed)cs=65536;
                if(cs==0||!compressed&&cs!=ds||rel>span-cs)throw new InvalidDataException("Scene SEGS chunk extent invalid.");
                segments[i]=new(logical,start+rel,cs,ds,compressed);logical+=ds;
            }
            var ordered=segments.OrderBy(x=>x.Physical).ToArray();if(logical!=dec||ordered[^1].Physical+ordered[^1].Stored!=end||ordered.Zip(ordered.Skip(1)).Any(p=>p.First.Physical+p.First.Stored>p.Second.Physical))throw new InvalidDataException("Scene SEGS table overlap or extent disagreement.");
            s.segments=segments;s.decoded=dec;s.suffix=end;s.Length=checked(dec+stored-end);return s;
        }
        public async Task<byte[]> ReadAsync(long offset,int length,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();if(offset<0||length<0||length>2*1024*1024||offset>Length-length)throw new InvalidDataException("Scene schema logical prefix out of bounds.");
            if(Direct)return await read(offset+5,length,token).ConfigureAwait(false);
            byte[] result=new byte[length];int written=0;
            while(written<length)
            {
                token.ThrowIfCancellationRequested();if(offset>=decoded){var split=await read(suffix+offset-decoded,length-written,token).ConfigureAwait(false);split.CopyTo(result,written);break;}
                int lo=0,hi=segments.Length-1;while(lo<hi){int mid=(lo+hi+1)/2;if(segments[mid].Logical<=offset)lo=mid;else hi=mid-1;}
                var seg=segments[lo];if(cached!=lo){var raw=await read(seg.Physical,seg.Stored,token).ConfigureAwait(false);cache=seg.Compressed?SegsContainerReader.DecodeDeclaredZlibSegment(raw,seg.Decoded):raw;cached=lo;}
                int rel=checked((int)(offset-seg.Logical)),take=Math.Min(length-written,seg.Decoded-rel);if(take<=0)throw new InvalidDataException("Scene schema segment boundary.");
                cache.AsSpan(rel,take).CopyTo(result.AsSpan(written));written+=take;offset+=take;
            }
            return result;
        }
    }
    public void EnsureCurrent(ArchiveSnapshot expected)
    {
        ObjectDisposedException.ThrowIf(disposed,this);if(expected.IndexContentId!=Revision.IndexContentId||expected.PhysicalSourceStamp!=Revision.PhysicalSourceStamp)throw new ArchiveException("SourceChanged","Foreign scene schema revision.");
        var provider=new FileRevisionProvider();if(provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp||provider.Capture(Path.ChangeExtension(snapshot.IndexPath,".dep"))!=dependencyStamp||snapshot.Volumes.Where(v=>packages.Contains(v.Package)).Any(v=>provider.Capture(v.FilePath)!=v.Stamp))throw new ArchiveException("SourceChanged","Scene schema source changed.");
    }
    public void Dispose(){if(disposed)return;disposed=true;retained.Dispose();}
    private static uint Word(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(b[offset..]);private static ushort Half(ReadOnlySpan<byte> b,int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(b[offset..]);
}
