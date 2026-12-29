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
public sealed record ParticleProfileCensus(int Sections,int Emitters,int QualifiedEmitters,int Shapes,int QualifiedShapes,int ExactShapeLinks,int ExactShaderLinks,int AbsentShapeLinks,int AbsentShaderLinks,int OtherShapeLinks,int OtherShaderLinks,int UnknownSuffixes,long PhysicalBytesRead,IReadOnlyList<string> Diagnostics);
public sealed record LightProfileCensusRow(uint Type,int Observed,int Qualified,int UniqueLocalReferences,int AbsentReferences,int OtherReferences,int UnknownSuffixes);
public sealed record LightProfileCensus(int Sections,IReadOnlyList<LightProfileCensusRow> Rows,long PhysicalBytesRead,IReadOnlyList<string> Diagnostics);
public sealed record CameraProfileCensus(int Sections,int Observed,int Qualified,int UniqueNodes,int AbsentNodes,int OtherNodes,int UnknownSuffixes,long PhysicalBytesRead,IReadOnlyList<string> Diagnostics);
public sealed record SceneSchemaSectionReceipt(ResourceIdentity Scene,int Frames,int Profiles);

/// <summary>Opt-in entire exact type29/type2202 DEP scene-root population. Reads only needed directory/frame/class prefixes;
/// source revision-bound count summaries, no full model/container extraction or persistent cache.</summary>
public sealed class SceneNativeSchemaIndex:IDisposable
{
    public const long MaximumPhysicalReadBytes=512L*1024*1024;
    private const int MaximumRoots=4096,MaximumProfiles=4096,MaximumFrames=1_000_000;
    private readonly ArchiveSnapshot snapshot;private readonly FileStamp dependencyStamp;private readonly HashSet<uint> packages;
    private readonly AssetMemoryBudget.Reservation retained;private bool disposed;
    private ParticleProfileCensus? particleCensus;private LightProfileCensus? lightCensus;private CameraProfileCensus? cameraCensus;
    public SourceRevision Revision{get;}public int Candidates{get;}public int QualifiedSections=>Sections.Count;
    public long Frames{get;}public long PhysicalBytesRead{get;}public IReadOnlyList<SceneSchemaCensusRow> Rows{get;}
    public IReadOnlyList<SceneSchemaSectionReceipt> Sections{get;}public IReadOnlyList<string> Diagnostics{get;}
    public ParticleProfileCensus? ParticleCoverage=>particleCensus;
    public LightProfileCensus? LightCoverage=>lightCensus;
    public CameraProfileCensus? CameraCoverage=>cameraCensus;
    public IReadOnlyList<SceneStoredComponentFrame> LightCameraRows{get;private set;}=[];
    public IReadOnlyList<ParticleEmitterIndexRow> ParticleRows{get;private set;}=[];
    public ParticleInstanceLinkCoverage? ParticleInstanceCoverage{get;private set;}
    public long ParticleInstancePrefixCount=>Rows.Where(r=>r.Profile.Key.NativeType==2220&&r.Profile.Key.Chain=="COM_CONT:6/LOADCONT:2/ENTITY  :7/PEMITINS:1"&&r.Profile.Key.DeclaredClasses==4&&r.Profile.Key.ObservedClasses==4).Sum(r=>r.Instances);
    private SceneNativeSchemaIndex(ArchiveSnapshot snapshot,FileStamp depStamp,HashSet<uint> packages,int candidates,long frames,long physical,
        IReadOnlyList<SceneSchemaCensusRow> rows,IReadOnlyList<SceneSchemaSectionReceipt> sections,IReadOnlyList<string> diagnostics,AssetMemoryBudget.Reservation retained)
    {this.snapshot=snapshot;dependencyStamp=depStamp;this.packages=packages;Candidates=candidates;Frames=frames;PhysicalBytesRead=physical;Rows=rows;Sections=sections;Diagnostics=diagnostics;this.retained=retained;Revision=new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);}
    private sealed class CountRow(SceneNativeSchemaProfile profile){public SceneNativeSchemaProfile Profile=profile;public long Instances;public int Scenes;public List<SceneSchemaExample> Examples=[];}
    public static Task<SceneNativeSchemaIndex> ReadAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
        =>ReadCoreAsync(snapshot,budget,token,progress,false,false);
    public static Task<SceneNativeSchemaIndex> ReadComponentIndexAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
        =>ReadCoreAsync(snapshot,budget,token,progress,true,true,true,true);
    public static Task<SceneNativeSchemaIndex> ReadParticleIndexAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
        =>ReadCoreAsync(snapshot,budget,token,progress,true,false);
    public static async Task<ParticleProfileCensus> VerifyParticleProfilesAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
    {using var index=await ReadCoreAsync(snapshot,budget,token,progress,true,false).ConfigureAwait(false);return index.particleCensus!;}
    public static async Task<LightProfileCensus> VerifyLightProfilesAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
    {using var index=await ReadCoreAsync(snapshot,budget,token,progress,false,true).ConfigureAwait(false);return index.lightCensus!;}
    public static async Task<CameraProfileCensus> VerifyCameraProfilesAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default,IProgress<SceneSchemaCensusProgress>? progress=null)
    {using var index=await ReadCoreAsync(snapshot,budget,token,progress,false,false,true).ConfigureAwait(false);return index.cameraCensus!;}
    private static async Task<SceneNativeSchemaIndex> ReadCoreAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token,IProgress<SceneSchemaCensusProgress>? progress,bool verifyParticles,bool verifyLights,bool verifyCameras=false,bool captureComponents=false)
    {
        token.ThrowIfCancellationRequested();ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(budget);var watch=Stopwatch.StartNew();
        var provider=new FileRevisionProvider();var path=Path.ChangeExtension(snapshot.IndexPath,".dep");var stamp=provider.Capture(path);
        if(!stamp.Exists||stamp.Length<28||stamp.Length>64L*1024*1024)throw new InvalidDataException("Scene dependency sidecar unavailable or exceeds bound.");
        if(provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp)throw new ArchiveException("SourceChanged","Scene schema index source changed.");
        long physicalLimit=(verifyParticles||verifyLights||verifyCameras)?128L*1024*1024:MaximumPhysicalReadBytes;long physical=checked(stamp.Length+snapshot.IndexStamp.Length);if(physical>physicalLimit)throw new InvalidDataException("Scene schema input limit.");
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
        using var scratch=budget.Reserve(8L*1024*1024+(verifyParticles?8L*1024*1024:0)+(captureComponents?32L*1024*1024:0),"scene schema streamed prefix scratch and summaries");
        using var pinned=ArchiveSourceSession.Acquire(snapshot,(size,category)=>budget.Reserve(size,category));var resolver=new ArchiveResourceResolver(snapshot);
        var particleTotals=verifyParticles?new ParticleTotals():null;var lights=verifyLights?new LightTotals(captureComponents):null;var cameras=verifyCameras?new CameraTotals(captureComponents):null;int visited=0;
        foreach(int ord in owners.OrderBy(o=>snapshot.Records[o].Package).ThenBy(o=>snapshot.Records[o].Offset))
        {
            token.ThrowIfCancellationRequested();if(watch.Elapsed>TimeSpan.FromMinutes(3))throw new InvalidDataException("Scene schema census time cap.");
            if(visited%4==0)progress?.Report(new(visited,owners.Count));visited++;
            var row=snapshot.Records[ord];packages.Add(row.Package);var identity=new ResourceIdentity(snapshot.IndexContentId,ord);
            try
            {
                if(row.Type!=29||row.Validity!=ResourceValidity.Valid||row.StoredSize<16)throw new InvalidDataException("Source unavailable.");
                var logical=await LogicalSource.OpenAsync(row.StoredSize,ReadPhysical,token).ConfigureAwait(false);
                var particleLocal=verifyParticles?new ParticleTotals():null;var lightLocal=verifyLights?new LightTotals(captureComponents):null;var cameraLocal=verifyCameras?new CameraTotals(captureComponents):null;var local=await ReadDirectoryAsync(identity,logical,token,particleLocal,lightLocal,cameraLocal,budget,new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp),()=>particleTotals is not null&&particleLocal is not null&&particleTotals.InstanceSampled+particleLocal.InstanceSampled<SceneParticleIndex.MaximumInstancePrefixes&&physical<physicalLimit-32L*1024*1024&&watch.Elapsed<TimeSpan.FromSeconds(150)).ConfigureAwait(false);
                if(particleLocal is not null)particleTotals!.Add(particleLocal);if(lightLocal is not null)lights!.Add(lightLocal);if(cameraLocal is not null)cameras!.Add(cameraLocal);
                if(captureComponents)SceneStoredComponentIndex.CheckCaps(particleTotals!.Frames.Count,lights!.Frames!.Count,cameras!.Frames!.Count,lights.NameCharacters);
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
                ct.ThrowIfCancellationRequested();if(length<0||physical>physicalLimit-length)throw new InvalidDataException("Scene schema census physical I/O cap.");
                if(watch.Elapsed>TimeSpan.FromMinutes(3))throw new InvalidDataException("Scene schema census time cap.");physical+=length;
                return await resolver.ReadAsync(identity,offset,length,ct).ConfigureAwait(false);
            }
        }
        token.ThrowIfCancellationRequested();progress?.Report(new(owners.Count,owners.Count));
        var rows=entries.Values.Select(e=>new SceneSchemaCensusRow(e.Profile,e.Instances,e.Scenes,e.Examples.AsReadOnly())).OrderByDescending(e=>e.Instances).ThenBy(e=>e.Profile.Key.NativeType).ToArray();
        var particleRows=particleTotals is null?Array.Empty<ParticleEmitterIndexRow>():SceneParticleIndex.Join(particleTotals.Frames).Select(row=>
            row with{Instances=particleTotals.InstanceSummaries.GetValueOrDefault(row.Emitter.Identity)}).ToArray();
        var componentRows=captureComponents?lights!.Frames!.Concat(cameras!.Frames!).OrderBy(f=>f.Identity.Ordinal).ThenBy(f=>f.NativeType).ThenBy(f=>f.NativeId).ToArray():[];
        var componentBytes=componentRows.Sum(f=>1024L+2L*(f.StoredName?.Length??0)+f.Fields.Count*128L);
        var memory=budget.Reserve(checked(componentBytes+4096L+rows.Length*2048L+sections.Count*256L+diagnostics.Sum(s=>256L+s.Length*2L)+
            (particleTotals?.Frames.Count??0)*1024L+particleRows.Length*256L+(particleTotals?.InstanceSummaries.Count??0)*256L),"scene schema retained summary");
        var index=new SceneNativeSchemaIndex(snapshot,stamp,packages,owners.Count,frames,physical,Array.AsReadOnly(rows),sections.AsReadOnly(),diagnostics.AsReadOnly(),memory);
        if(particleTotals is not null){index.particleCensus=particleTotals.Result(physical,diagnostics);index.ParticleRows=Array.AsReadOnly(particleRows);index.ParticleInstanceCoverage=new(index.ParticleInstancePrefixCount,particleTotals.InstanceSampled,particleTotals.InstanceExact,particleTotals.InstanceNodeExact,particleTotals.InstanceAbsent,particleTotals.InstanceOther,particleTotals.InstanceTruncated);}if(lights is not null)index.lightCensus=lights.Result(physical,diagnostics);if(cameras is not null)index.cameraCensus=cameras.Result(physical,diagnostics);if(captureComponents)index.LightCameraRows=Array.AsReadOnly(componentRows);
        try{index.EnsureCurrent(snapshot);return index;}catch{index.Dispose();throw;}
    }
    private sealed class ParticleTotals
    {
        public int Sections,Emitters,QualifiedEmitters,Shapes,QualifiedShapes,ExactShapeLinks,ExactShaderLinks,AbsentShapeLinks,AbsentShaderLinks,OtherShapeLinks,OtherShaderLinks,UnknownSuffixes;
        private readonly List<string> diagnostics=[];
        public readonly List<ParticleIndexFrame> Frames=[];
        public int InstancePrefixes,InstanceSampled,InstanceExact,InstanceNodeExact,InstanceAbsent,InstanceOther,InstanceTruncated;
        public readonly Dictionary<ResourceIdentity,(int Emitter,int Node)> InstanceCandidates=[];
        public readonly Dictionary<ResourceIdentity,ParticleEmitterInstanceSummary> InstanceSummaries=[];
        public void ObserveInstance(ParticleInstanceClassification value)
        {
            if(!value.UniqueSource){InstanceOther++;return;}
            if(value.Emitter.Type==0&&value.Emitter.Id==0){InstanceAbsent++;return;}
            if(value.Emitter is not {Status:ReferenceStatus.Unique,Target:{ } target}){InstanceOther++;return;}
            if(InstanceCandidates.Count>=SceneParticleIndex.MaximumFrames&&!InstanceCandidates.ContainsKey(target)){InstanceTruncated++;return;}
            var old=InstanceCandidates.GetValueOrDefault(target);
            InstanceCandidates[target]=(old.Emitter+1,old.Node+(value.Node is {Status:ReferenceStatus.Unique,Target:not null}?1:0));
        }
        public void FinishInstances()
        {
            var qualified=Frames.Where(f=>f.NativeType==SceneParticleReader.EmitterType&&f.Qualified&&f.UniqueSource).Select(f=>f.Identity).ToHashSet();
            bool full=InstanceSampled==InstancePrefixes&&InstanceTruncated==0;
            foreach(var id in qualified){var counts=InstanceCandidates.GetValueOrDefault(id);InstanceSummaries.Add(id,new(counts.Emitter,counts.Node,full));InstanceExact+=counts.Emitter;InstanceNodeExact+=counts.Node;}
            foreach(var (target,counts) in InstanceCandidates)if(!qualified.Contains(target))InstanceOther+=counts.Emitter;
            InstanceCandidates.Clear();
        }
        public void Note(string message){if(diagnostics.Count<4096)diagnostics.Add(message);}
        public void Add(ParticleTotals p){if(Frames.Count>SceneParticleIndex.MaximumFrames-p.Frames.Count)throw new InvalidDataException("Particle index census frame cap.");Frames.AddRange(p.Frames);InstancePrefixes+=p.InstancePrefixes;InstanceSampled+=p.InstanceSampled;InstanceExact+=p.InstanceExact;InstanceNodeExact+=p.InstanceNodeExact;InstanceAbsent+=p.InstanceAbsent;InstanceOther+=p.InstanceOther;InstanceTruncated+=p.InstanceTruncated;foreach(var pair in p.InstanceSummaries)InstanceSummaries.Add(pair.Key,pair.Value);if(p.Emitters+p.Shapes>0)Sections++;Emitters+=p.Emitters;QualifiedEmitters+=p.QualifiedEmitters;Shapes+=p.Shapes;QualifiedShapes+=p.QualifiedShapes;ExactShapeLinks+=p.ExactShapeLinks;ExactShaderLinks+=p.ExactShaderLinks;AbsentShapeLinks+=p.AbsentShapeLinks;AbsentShaderLinks+=p.AbsentShaderLinks;OtherShapeLinks+=p.OtherShapeLinks;OtherShaderLinks+=p.OtherShaderLinks;UnknownSuffixes+=p.UnknownSuffixes;foreach(var d in p.diagnostics)Note(d);}
        public ParticleProfileCensus Result(long bytes,IReadOnlyList<string> rootDiagnostics)=>new(Sections,Emitters,QualifiedEmitters,Shapes,QualifiedShapes,ExactShapeLinks,ExactShaderLinks,AbsentShapeLinks,AbsentShaderLinks,OtherShapeLinks,OtherShaderLinks,UnknownSuffixes,bytes,Array.AsReadOnly(rootDiagnostics.Concat(diagnostics).Take(4096).ToArray()));
    }
    private sealed class LightTotals(bool capture)
    {
        public readonly List<SceneStoredComponentFrame>? Frames=capture?[]:null;
        public long NameCharacters;
        public int Sections;public readonly Dictionary<uint,LightProfileCensusRow> Rows=[];
        private readonly List<string> diagnostics=[];
        public void Note(string message){if(diagnostics.Count<4096)diagnostics.Add(message);}
        public LightProfileCensusRow Get(uint type)=>Rows.GetValueOrDefault(type)??new(type,0,0,0,0,0,0);
        public void Add(LightTotals p){if(Frames is not null&&p.Frames is not null){SceneStoredComponentIndex.CheckCaps(0,Frames.Count+p.Frames.Count,0,NameCharacters+p.NameCharacters);Frames.AddRange(p.Frames);NameCharacters+=p.NameCharacters;}if(p.Rows.Count>0)Sections++;foreach(var (t,r) in p.Rows){var a=Get(t);Rows[t]=new(t,a.Observed+r.Observed,a.Qualified+r.Qualified,a.UniqueLocalReferences+r.UniqueLocalReferences,a.AbsentReferences+r.AbsentReferences,a.OtherReferences+r.OtherReferences,a.UnknownSuffixes+r.UnknownSuffixes);}foreach(var d in p.diagnostics)Note(d);}
        public LightProfileCensus Result(long bytes,IReadOnlyList<string> rootDiagnostics)=>new(Sections,Array.AsReadOnly(Rows.Values.OrderBy(r=>r.Type).ToArray()),bytes,Array.AsReadOnly(rootDiagnostics.Concat(diagnostics).Take(4096).ToArray()));
    }
    private sealed class CameraTotals(bool capture)
    {
        public readonly List<SceneStoredComponentFrame>? Frames=capture?[]:null;
        public int Sections,Observed,Qualified,UniqueNodes,AbsentNodes,OtherNodes,UnknownSuffixes;private readonly List<string> diagnostics=[];
        public void Note(string message){if(diagnostics.Count<4096)diagnostics.Add(message);}
        public void Add(CameraTotals p){if(Frames is not null&&p.Frames is not null){SceneStoredComponentIndex.CheckCaps(0,0,Frames.Count+p.Frames.Count,0);Frames.AddRange(p.Frames);}if(p.Observed>0)Sections++;Observed+=p.Observed;Qualified+=p.Qualified;UniqueNodes+=p.UniqueNodes;AbsentNodes+=p.AbsentNodes;OtherNodes+=p.OtherNodes;UnknownSuffixes+=p.UnknownSuffixes;foreach(var d in p.diagnostics)Note(d);}
        public CameraProfileCensus Result(long bytes,IReadOnlyList<string> rootDiagnostics)=>new(Sections,Observed,Qualified,UniqueNodes,AbsentNodes,OtherNodes,UnknownSuffixes,bytes,Array.AsReadOnly(rootDiagnostics.Concat(diagnostics).Take(4096).ToArray()));
    }
    private sealed record Local(SceneNativeSchemaProfile Profile,int Count,SceneSchemaExample Example);
    private static async Task<Dictionary<SceneNativeSchemaKey,Local>> ReadDirectoryAsync(ResourceIdentity identity,LogicalSource source,CancellationToken token,ParticleTotals? particles,LightTotals? lights,CameraTotals? cameras,AssetMemoryBudget budget,SourceRevision revision,Func<bool> canReadInstance)
    {
        var h=await source.ReadAsync(0,24,token).ConfigureAwait(false);if(!h.AsSpan(0,8).SequenceEqual("DC_INFO "u8)||Word(h,8)!=3)throw new InvalidDataException("Unqualified DC_INFO header.");
        uint dl=Word(h,12),count=Word(h,20);if(count>NativeObjectDirectoryReader.MaximumObjects||dl!=8L+count*8L)throw new InvalidDataException("Invalid DC_INFO rows.");
        var directory=await source.ReadAsync(24,checked((int)count*8),token).ConfigureAwait(false);long dataAt=16L+dl;
        var dh=await source.ReadAsync(dataAt,16,token).ConfigureAwait(false);uint v=Word(dh,8),size=Word(dh,12);
        if(!dh.AsSpan(0,8).SequenceEqual("DC_DATA "u8)||v is not (22 or 23))throw new InvalidDataException("Unqualified DC_DATA header.");
        long at=dataAt+16,end=checked(at+size);if(end>source.Length||source.Direct&&end!=source.Length)throw new InvalidDataException("Invalid DC_DATA extent.");
        var nativePairs=particles is null&&lights is null&&cameras is null?null:new Dictionary<(uint,uint),int>();
        var nativePositions=particles is null&&lights?.Frames is null&&cameras?.Frames is null?null:new Dictionary<(uint,uint),int>();
        if(nativePairs is not null)for(int i=0;i<count;i++){var pair=(Word(directory,i*8),Word(directory,i*8+4));nativePairs[pair]=nativePairs.GetValueOrDefault(pair)+1;
            if(nativePositions is not null&&pair.Item1 is 2002 or 2019 or 2020 or 2133)nativePositions.TryAdd(pair,i);}
        int environments=0;bool qualifiedEnvironment=false;var summaries=new Dictionary<SceneNativeSchemaKey,Local>();
        for(int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();uint type=Word(directory,i*8),native=Word(directory,i*8+4);if(type is 4091 or 4092||at>end-13)throw new InvalidDataException("Unqualified native frame directory.");
            long headerAt=at;var raw=await source.ReadAsync(at,13,token).ConfigureAwait(false);uint payload=Word(raw,0);int header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,v);
            if(raw[4]==1&&v==23){if(at>end-18)throw new InvalidDataException("Truncated native wrapper.");raw=await source.ReadAsync(at,18,token).ConfigureAwait(false);header=NativeObjectDirectoryReader.GetFrameHeaderLength(raw,v);}
            at=checked(at+header);if(at>end-payload)throw new InvalidDataException("Native frame exceeds declared body.");
            Action<SceneParticleInstancePrefix?>? observer=null;
            if(particles is not null&&type==2220&&canReadInstance())observer=value=>
            {
                particles.InstanceSampled++;
                if(value is null){particles.InstanceTruncated++;return;}
                particles.ObserveInstance(SceneParticleIndex.ClassifyInstance(identity,native,value,nativePairs!,nativePositions!));
            };
            var profile=await SceneNativeSchemaRegistry.ReadPrefixAsync(type,at,payload,source.ReadAsync,token,observer).ConfigureAwait(false);
            if(particles is not null&&type==2220&&profile.Key is {Chain:"COM_CONT:6/LOADCONT:2/ENTITY  :7/PEMITINS:1",DeclaredClasses:4,ObservedClasses:4})particles.InstancePrefixes++;
            if(particles is not null&&type is SceneParticleReader.EmitterType or SceneParticleReader.ShapeType)
            {
                if(type==SceneParticleReader.EmitterType)particles.Emitters++;else particles.Shapes++;
                if(particles.Frames.Count>=SceneParticleIndex.MaximumFrames)throw new InvalidDataException("Particle index census frame cap.");
                var memberIdentity=identity with{MemberPath=$"dc-object/{i}/{type}/{native}"};
                bool uniqueSource=nativePairs!.GetValueOrDefault((type,native))==1;
                var captured=new ParticleIndexFrame(memberIdentity,type,native,new(identity,at,payload),false,uniqueSource,null,null,null,null,null,null,0);
                try
                {
                    if(payload>16*1024*1024)throw new InvalidDataException("Particle frame exceeds selected payload bound.");
                    using var particleLease=budget.Reserve(checked(payload*3L+4L*1024*1024),"selected particle schema verification");
                    var fullHeader=await source.ReadAsync(headerAt,header,token).ConfigureAwait(false);var content=new byte[(int)payload];
                    for(int done=0;done<content.Length;){token.ThrowIfCancellationRequested();int length=Math.Min(2*1024*1024,content.Length-done);var part=await source.ReadAsync(at+done,length,token).ConfigureAwait(false);part.CopyTo(content,done);done+=length;}
                    var member=new NativeObjectFrame(identity with{MemberPath=$"dc-object/{i}/{type}/{native}"},i,type,native,new(identity,24+i*8,8),new(identity,headerAt,header),new(identity,at,payload),fullHeader,content,fullHeader[4],Word(fullHeader,5),Word(fullHeader,9),payload>=4?Word(content,0):null);
                    var decoded=SceneParticleReader.Read(member,revision,token);if(decoded.UnknownBytes.Length>0)particles.UnknownSuffixes++;
                    var reference=type==SceneParticleReader.EmitterType?decoded.References.Single(r=>r.NativeObjectOffset==0x468):decoded.References.Single(r=>r.NativeObjectOffset==0x220);
                    bool unique=nativePairs!.GetValueOrDefault((reference.Type,reference.Id))==1;
                    var relation=SceneParticleIndex.Resolve(identity,reference.Type,reference.Id,type==SceneParticleReader.EmitterType?SceneParticleReader.ShapeType:2133,nativePairs!,nativePositions!);
                    ParticleIndexLink? node=null;
                    if(type==SceneParticleReader.EmitterType&&new SceneEntityReader().TryRead(member,out var entity,out _,token)&&entity is not null)
                    {
                        int pos=checked((int)(entity.FieldExtents["Node"].Offset-at));
                        node=SceneParticleIndex.Resolve(identity,Word(content,pos),Word(content,pos+4),NodeRecordReader.NativeType,nativePairs!,nativePositions!);
                    }
                    float? Field(string label)=>decoded.Fields.SingleOrDefault(f=>f.Name==label)?.Float;
                    captured=captured with{Qualified=true,Node=node,Relation=relation,LifeTime=Field("LifeTime"),WindStrength=Field("WindStrength"),
                        SpawnVel=Field("SpawnVel"),MaxParticleSize=Field("MaxParticleSize"),UnknownBytes=decoded.UnknownBytes.Length};
                    if(type==SceneParticleReader.EmitterType){particles.QualifiedEmitters++;if(reference.Type==0&&reference.Id==0)particles.AbsentShapeLinks++;else if(reference.Type==SceneParticleReader.ShapeType&&unique)particles.ExactShapeLinks++;else{particles.OtherShapeLinks++;particles.Note($"Scene {identity.Ordinal} emitter {native}: shape {reference.Type}/{reference.Id} missing, foreign or ambiguous.");}}
                    else {particles.QualifiedShapes++;if(reference.Type==0&&reference.Id==0)particles.AbsentShaderLinks++;else if(reference.Type==2133&&unique)particles.ExactShaderLinks++;else{particles.OtherShaderLinks++;particles.Note($"Scene {identity.Ordinal} shape {native}: shader {reference.Type}/{reference.Id} missing, other or ambiguous.");}}
                }
                catch(InvalidDataException error) when(!error.Message.Contains("census",StringComparison.OrdinalIgnoreCase)&&!error.Message.Contains("cap",StringComparison.OrdinalIgnoreCase)){particles.Note($"Scene {identity.Ordinal} particle {type}/{native}: {error.Message}");}
                particles.Frames.Add(captured);
            }
            if(lights is not null&&SceneLightReader.IsLightType(type))
            {
                var totals=lights.Get(type) with{Observed=lights.Get(type).Observed+1};lights.Rows[type]=totals;
                SceneStoredComponentFrame? captured=lights.Frames is null?null:NewComponent(type,native,i,at,payload);
                if(captured is not null)SceneStoredComponentIndex.CheckCaps(0,lights.Frames!.Count+1,0,lights.NameCharacters);
                try
                {
                    if(payload>1024*1024)throw new InvalidDataException("Light frame exceeds selected payload bound.");
                    using var lease=budget.Reserve(checked(payload*3L+65536),"selected light profile verification");
                    var fullHeader=await source.ReadAsync(headerAt,header,token).ConfigureAwait(false);
                    var content=await source.ReadAsync(at,(int)payload,token).ConfigureAwait(false);
                    var member=new NativeObjectFrame(identity with{MemberPath=$"dc-object/{i}/{type}/{native}"},i,type,native,new(identity,24+i*8,8),new(identity,headerAt,header),new(identity,at,payload),fullHeader,content,fullHeader[4],Word(fullHeader,5),Word(fullHeader,9),payload>=4?Word(content,0):null);
                    var light=SceneLightReader.Read(member,revision,token);
                    if(captured is not null)
                    {
                        var r=light.Reference;bool absent=!SceneLightReader.HasConditionalTextureValues(r.Type,r.Id);int matches=nativePairs!.GetValueOrDefault((r.Type,r.Id));
                        long names=lights.NameCharacters+light.Name.Length;SceneStoredComponentIndex.CheckCaps(0,lights.Frames!.Count+1,0,names);lights.NameCharacters=names;
                        captured=captured with{Qualified=light.SubclassQualified,Node=NodeLink(member,content,at),StoredName=light.Name,Fields=SceneStoredComponentIndex.SelectFields(light),
                            Reference=new(r.Type,r.Id,absent?ReferenceStatus.Unresolved:matches==1?ReferenceStatus.Unique:matches==0?ReferenceStatus.Missing:ReferenceStatus.Ambiguous,absent),UnknownBytes=light.UnknownBytes.Length};
                    }
                    if(!light.SubclassQualified){lights.Note($"Scene {identity.Ordinal} light {type}/{native}: unsupported subclass.");}
                    else {var r=light.Reference;bool absent=!SceneLightReader.HasConditionalTextureValues(r.Type,r.Id);bool unique=!absent&&nativePairs!.GetValueOrDefault((r.Type,r.Id))==1;
                    totals=totals with{Qualified=totals.Qualified+1,UniqueLocalReferences=totals.UniqueLocalReferences+(unique?1:0),AbsentReferences=totals.AbsentReferences+(absent?1:0),OtherReferences=totals.OtherReferences+(!absent&&!unique?1:0),UnknownSuffixes=totals.UnknownSuffixes+(light.UnknownBytes.Length>0?1:0)};lights.Rows[type]=totals;}
                }
                catch(InvalidDataException error) when(!error.Message.Contains("census",StringComparison.OrdinalIgnoreCase)&&!error.Message.Contains("cap",StringComparison.OrdinalIgnoreCase)){lights.Note($"Scene {identity.Ordinal} light {type}/{native}: {error.Message}");}
                if(captured is not null)lights.Frames!.Add(captured);
            }
            if(cameras is not null&&type==SceneCameraReader.NativeType)
            {
                cameras.Observed++;
                SceneStoredComponentFrame? captured=cameras.Frames is null?null:NewComponent(type,native,i,at,payload);
                if(captured is not null)SceneStoredComponentIndex.CheckCaps(0,0,cameras.Frames!.Count+1,0);
                try
                {
                    if(payload>1024*1024)throw new InvalidDataException("Camera frame exceeds selected payload bound.");
                    using var lease=budget.Reserve(checked(payload*3L+65536),"selected camera profile verification");
                    var fullHeader=await source.ReadAsync(headerAt,header,token).ConfigureAwait(false);var content=await source.ReadAsync(at,(int)payload,token).ConfigureAwait(false);
                    var member=new NativeObjectFrame(identity with{MemberPath=$"dc-object/{i}/{type}/{native}"},i,type,native,new(identity,24+i*8,8),new(identity,headerAt,header),new(identity,at,payload),fullHeader,content,fullHeader[4],Word(fullHeader,5),Word(fullHeader,9),payload>=4?Word(content,0):null);
                    var camera=SceneCameraReader.Read(member,revision,token);
                    if(captured is not null)captured=captured with{Qualified=true,Node=NodeLink(member,content,at),Fields=SceneStoredComponentIndex.SelectFields(camera),UnknownBytes=camera.UnknownBytes.Length};
                    cameras.Qualified++;if(camera.UnknownBytes.Length>0)cameras.UnknownSuffixes++;
                    if(!new SceneEntityReader().TryRead(member,out var entity,out _,token)||entity is null)throw new InvalidDataException("Camera entity prefix unavailable.");
                    var slot=entity.FieldExtents["Node"];int pos=checked((int)(slot.Offset-member.PayloadExtent.Offset));uint nodeType=Word(content,pos),nodeId=Word(content,pos+4);
                    if(nodeType==0&&nodeId==0)cameras.AbsentNodes++;else if(nodeType==2002&&nativePairs!.GetValueOrDefault((nodeType,nodeId))==1)cameras.UniqueNodes++;else cameras.OtherNodes++;
                }
                catch(InvalidDataException error) when(!error.Message.Contains("census",StringComparison.OrdinalIgnoreCase)&&!error.Message.Contains("cap",StringComparison.OrdinalIgnoreCase)){cameras.Note($"Scene {identity.Ordinal} camera {native}: {error.Message}");}
                if(captured is not null)cameras.Frames!.Add(captured);
            }
            if(type==SceneEnvironmentReader.NativeType){environments++;qualifiedEnvironment=profile.Key==new SceneNativeSchemaKey(type,"SCN_GLBL:17",1,1)&&payload==167;}
            if(summaries.TryGetValue(profile.Key,out var previous))summaries[profile.Key]=previous with{Count=previous.Count+1};
            else {if(summaries.Count>=MaximumProfiles)throw new InvalidDataException("Scene schema distinct profile cap.");summaries.Add(profile.Key,new(profile,1,new(identity,native,i,new(identity,at,payload))));}
            at+=payload;
        }
        if(environments!=1||!qualifiedEnvironment)throw new InvalidDataException("Scene root lacks one exact SCN_GLBL v17 environment.");
        particles?.FinishInstances();
        return summaries;
        SceneStoredComponentFrame NewComponent(uint type,uint native,int i,long pos,uint length)=>new(identity with{MemberPath=$"dc-object/{i}/{type}/{native}"},type,native,new(identity,pos,length),false,nativePairs!.GetValueOrDefault((type,native))==1,null,null,[],null,0);
        ParticleIndexLink? NodeLink(NativeObjectFrame member,byte[] content,long pos)
        {
            if(!new SceneEntityReader().TryRead(member,out var entity,out _,token)||entity is null)return null;
            int field=checked((int)(entity.FieldExtents["Node"].Offset-pos));
            return SceneParticleIndex.Resolve(identity,Word(content,field),Word(content,field+4),NodeRecordReader.NativeType,nativePairs!,nativePositions!);
        }
    }
    internal sealed class LogicalSource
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
