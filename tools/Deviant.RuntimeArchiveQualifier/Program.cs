using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Narrative;

if(args.Length!=2)throw new ArgumentException("Usage: <BigFile_PC.idx> <scene-manifest.json|--controls>");
var watch=Stopwatch.StartNew();var source=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget(2L*1024*1024*1024);
const string exe="ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf";
if(args[1]=="--model-names")
{
    const string left=".L_EyeLid_BS",right=".R_EyeLid_BS",head="_CHA_:KARA_MAID01_HEAD_BS";
    if(!CinematicModelNameReader.TryPrefix([head+left,"unrelated",head+right],out var prefix,out var conflict)||prefix!=head||conflict||
        CinematicModelNameReader.TryPrefix([head+left],out _,out conflict)||!conflict||
        CinematicModelNameReader.TryPrefix([head+left,head+right,head+left],out _,out conflict)||!conflict||
        CinematicModelNameReader.TryPrefix(["unrelated"],out _,out conflict)||conflict)
        throw new InvalidOperationException("Head context positive, missing, duplicate or unrelated gate.");
    // Independently qualified catalog/rig records across gameplay and cinematic model variants.
    // Sampling IDs do not supply any names to the reader.
    var cases=new (long Catalog,long Container,uint Rig)[] {
        (40895,41096,429),(120814,120915,493),(4171,4172,804),
        (4307,4408,5),(9327,9328,16),(4425,4426,17),(4513,4514,18),
        (4606,4607,182),(4687,4688,20),(32477,32478,21),(9421,9422,22),
        (9513,9514,23),(4773,4774,24),(4839,4940,25),(4944,5045,26),
        (5049,5050,76),(5142,5143,28),(23230,23231,29),(32557,32558,30),
        (9560,9661,31),(29152,29153,32),(29284,29285,276),(5218,5219,50),
        (5366,5367,54),(5443,5444,207),(39909,39910,57),(29396,29397,58),
        (50717,50718,197),(5517,5518,63),(5588,5589,72),(5656,5657,75),(9800,9901,81)
    };
    long cap=256L*1024*1024,total=0;int named=0;
    using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(4));
    foreach(var (catalog,container,rig) in cases)
    {
        var result=await CinematicModelNameReader.ReadAsync(source,new(source.IndexContentId,catalog),new(source.IndexContentId,container),rig,budget,
            Math.Min(CinematicModelNameReader.MaximumReadBytes,(cap-total)/(cases.Length-Array.IndexOf(cases,(catalog,container,rig)))),stop.Token);
        total+=result.ReadBytes;
        if(result.Evidence is {} proof){if(CinematicModelNameReader.DisplayName(proof) is not {} display||display.Length==0)throw new InvalidOperationException("Qualified model display name missing.");named++;}
        Console.WriteLine($"MODEL {source.Records[(int)catalog].Id} catalog {catalog} rig {rig}: {result.Evidence?.StoredPrefix??result.Diagnostic}; physical bytes {result.ReadBytes}");
    }
    if(named!=2||total>cap||budget.UsedBytes!=0)throw new InvalidOperationException("Optional name sample budget exceeded/leaked.");
    Console.WriteLine($"Exact names {named}/{cases.Length}, physical read {total:N0}/{cap:N0}; memory peak {budget.PeakBytes:N0}.");
    return;
}
if(args[1]=="--cinematic-model-names")
{
    // Qualify alias declarations from a bounded set of actual script trailers. Registry and
    // source reads count against the same 256MiB sample budget, including the preceding sample.
    const long cap=256L*1024*1024;long total=0;
    using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(5));var token=stop.Token;
    using(var registry=await SceneGameObjectRegistryIndex.ReadAsync(source,budget,token))
    {
        var scripts=source.Records.Where(r=>r.Type==4288&&r.Validity==ResourceValidity.Valid&&r.StoredSize is >0 and <1024*1024)
            .OrderBy(r=>Math.Abs(r.Ordinal-232195)).Take(24).ToArray();
        var targets=new Dictionary<uint,string>();
        foreach(var script in scripts)
        {
            token.ThrowIfCancellationRequested();
            if(total+registry.SourceBytesRead+script.StoredSize>cap-32L*1024*1024)break;
            var links=await registry.ReadScriptAsync(script.Ordinal,token);
            foreach(var link in links.Where(l=>l.RegistryStatus==GameObjectRegistryStatus.Unique&&l.Declaration?.CharacterCatalog is not null))
            {
                targets.TryAdd(link.Declaration!.CharacterCatalog!.CatalogId,link.Declaration.StoredLabel??"Unknown role");
                if(targets.Count==32)break;
            }
            if(targets.Count==32)break;
        }
        total+=registry.SourceBytesRead;
        Console.WriteLine($"Exact authored cinematic catalog candidates {targets.Count}, registry + script physical reads {registry.SourceBytesRead:N0}");
        var resolver=new ArchiveResourceResolver(source);int named=0,visited=0;
        foreach(var (id,label) in targets)
        {
            token.ThrowIfCancellationRequested();var c=source.Records.Where(r=>r.Type==3&&r.Id==id&&r.Validity==ResourceValidity.Valid).Take(2).ToArray();
            if(c.Length!=1||c[0].StoredSize is <36 or >36884)continue;
            var catalog=new ResourceIdentity(source.IndexContentId,c[0].Ordinal);
            total+=c[0].StoredSize;var raw=await resolver.ReadAsync(catalog,0,(int)c[0].StoredSize,token);
            uint n=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(16));
            if(n>4096||20L+9L*n+16!=raw.Length)continue;
            var ids=Enumerable.Range(0,(int)n).Where(i=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(20+i*9))==29)
                .Select(i=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(24+i*9))).ToArray();
            if(ids.Length!=1)continue;
            var models=source.Records.Where(r=>r.Type==29&&r.Id==ids[0]&&r.Validity==ResourceValidity.Valid).Take(2).ToArray();
            if(models.Length!=1)continue;
            var result=await CinematicModelNameReader.ReadAsync(source,catalog,new(source.IndexContentId,models[0].Ordinal),null,budget,
                Math.Min(CinematicModelNameReader.MaximumReadBytes,(cap-total)/(targets.Count-visited)),token);
            visited++;total+=result.ReadBytes;if(result.Evidence is not null)named++;
            Console.WriteLine($"CINEMATIC {id} catalog {catalog.Ordinal} model {models[0].Ordinal} role '{label}': {result.Evidence?.StoredPrefix??result.Diagnostic}; bytes {result.ReadBytes}");
        }
        Console.WriteLine($"Cinematic exact names {named}/{visited}, cumulative physical metadata read {total:N0}/{cap:N0}.");
        if(named<2||total>cap||visited<19||visited>32)throw new InvalidOperationException("Sample count or I/O limit failed.");
    }
    if(budget.UsedBytes!=0)throw new InvalidOperationException("Sample memory leak.");
    return;
}
if(args[1]=="--named-cinematic-controls")
{
    // Distinct direct cinematic catalogs already proven through authored clip handoffs.
    var cases=new (uint Catalog,long Container)[] {(2705,295356),(2412,111071),(1222,145366),(2535,211245)};
    long total=0;int named=0;
    foreach(var (id,container) in cases)
    {
        var c=source.Records.Single(r=>r.Type==3&&r.Id==id&&r.Validity==ResourceValidity.Valid);
        var result=await CinematicModelNameReader.ReadAsync(source,new(source.IndexContentId,c.Ordinal),new(source.IndexContentId,container),null,budget);
        total+=result.ReadBytes;if(result.Evidence is {} evidence){if(id==2705&&CinematicModelNameReader.DisplayName(evidence)!="Markus REVO01")throw new InvalidOperationException("Exact native variant name changed.");named++;}
        Console.WriteLine($"CINEMATIC CONTROL {id} catalog {c.Ordinal} model {container}: {result.Evidence?.StoredPrefix??result.Diagnostic}; bytes {result.ReadBytes}");
    }
    var actor=new ResourceIdentity(source.IndexContentId,40895);var model=new ResourceIdentity(source.IndexContentId,41096);
    var foreign=await CinematicModelNameReader.ReadAsync(source,actor with{IndexContentId="foreign"},model,429,budget);
    var broken=await CinematicModelNameReader.ReadAsync(source,actor,model,430,budget);
    var capped=await CinematicModelNameReader.ReadAsync(source,actor,model,429,budget,1);
    total+=foreign.ReadBytes+broken.ReadBytes+capped.ReadBytes;
    using var cancel=new CancellationTokenSource();cancel.Cancel();
    try{await CinematicModelNameReader.ReadAsync(source,actor,model,429,budget,token:cancel.Token);throw new InvalidOperationException("Cancel accepted.");}catch(OperationCanceledException){}
    if(named!=1||foreign.Evidence is not null||broken.Evidence is not null||capped.Evidence is not null||budget.UsedBytes!=0)
        throw new InvalidOperationException("Required identity/limit/cancel gate failed.");
    Console.WriteLine($"Cinematic controls: {named}/{cases.Length} exact names; bytes {total:N0}; identity/cap/cancel negatives passed.");return;
}
if(args[1]=="--controls")
{
    RuntimeGraphLineage kara=new(982,44,43,493,2107,260,242), connor=new(1551,35,34,429,3343,303,552), unknown=new(3149,63,62,804,6869,15,14);
    var result=await GameplayRuntimeArchiveQualifier.ReadAsync(source,[kara,kara,connor,unknown],budget);
    if(result.Count!=3||result.Any(r=>r.Model is null||r.Database is null||r.Diagnostic is not null))throw new InvalidOperationException("Positive actual archive joins failed: "+JsonSerializer.Serialize(result));
    if(result.Single(r=>r.Runtime==kara).Model!.HeadContext?.StoredPrefix!="_CHA_:KARA_MAID01_HEAD_BS"||result.Single(r=>r.Runtime==connor).Model!.HeadContext?.StoredPrefix!="_CHA_:CONNOR_INT02_HEAD_BS"||result.Single(r=>r.Runtime==unknown).Model!.HeadContext is not null)throw new InvalidOperationException("Exact stored head contexts or unknown fallback changed.");
    var negative=await GameplayRuntimeArchiveQualifier.ReadAsync(source,[kara with{CatalogEntry=259},connor with{GraphId=43},unknown with{ContainerChild=13}],budget);
    if(negative.Single(r=>r.Runtime.CatalogId==982).Model is not null||negative.Single(r=>r.Runtime.CatalogId==1551).Database is not null||negative.Single(r=>r.Runtime.CatalogId==3149).Model is not null)throw new InvalidOperationException("Broken required catalog/graph/member accepted.");
    var conflict=await GameplayRuntimeArchiveQualifier.ReadAsync(source,[kara,kara with{SourceSkeletonId=9999},connor],budget);
    if(conflict.Count!=3||conflict.Where(r=>r.Runtime.CatalogId==982).Any(r=>r.Model is not null||r.Database is not null)||conflict.Single(r=>r.Runtime==connor).Model is null)throw new InvalidOperationException("Conflicting tuple erased unrelated valid evidence or admitted ambiguity.");
    try{await GameplayRuntimeArchiveQualifier.ReadAsync(source with{IndexContentId="foreign"},[kara],budget);throw new InvalidOperationException("Foreign index accepted.");}catch(InvalidDataException){}
    var declaredControls=await GameplayRuntimeArchiveQualifier.DiscoverDeclaredAsync(source,
        [new(982,44,43,[1]),new(1551,35,34,[2]),new(3149,63,62,[3]),new(uint.MaxValue,2,2,[4])],budget);
    if(declaredControls.Count!=4||declaredControls[0].Candidate!=kara||declaredControls[1].Candidate!=connor||declaredControls[2].Candidate!=unknown||declaredControls[3].Candidate is not null||declaredControls[3].Diagnostic is null)throw new InvalidOperationException("Declared archive source discovery controls failed: "+JsonSerializer.Serialize(declaredControls));
    if(budget.UsedBytes!=0)throw new InvalidOperationException("Archive qualifier retained unexpected memory.");
    Console.WriteLine($"11 exact actual archive-join/discovery controls passed ({watch.Elapsed.TotalSeconds:F2}s); no geometry or animation curve load.");return;
}
var path=Path.GetFullPath(args[1]);if(new FileInfo(path).Length>16*1024*1024)throw new InvalidDataException("Manifest exceeds bounded size.");
var bytes=await File.ReadAllBytesAsync(path);using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
if(root.GetProperty("executableSha256").GetString()!=exe||root.GetProperty("indexSha256").GetString()!=source.IndexContentId||root.GetProperty("archiveLineageVerified").GetBoolean()||root.GetProperty("playbackVerified").GetBoolean())throw new InvalidDataException("Foreign runtime manifest or unsupported proof claim.");
var qualification=root.GetProperty("qualification").GetString();
var declared=qualification=="archetype-declared primary catalog/database lineages only; independently verify archived records";
if(!declared && qualification!="same-owner runtime source lineages only; independently verify exact archived records and optional names")throw new InvalidDataException("Require offline-validated runtime lineage manifest, not a raw partition.");
if(declared && (root.GetProperty("observedActiveCharacter").GetBoolean()||root.TryGetProperty("qualifiedRuntimeLineages",out _)))throw new InvalidDataException("Archetype evidence cannot claim observed active actor ownership.");
var options=new JsonSerializerOptions{PropertyNameCaseInsensitive=true,WriteIndented=true};
var discoveries=declared?await GameplayRuntimeArchiveQualifier.DiscoverDeclaredAsync(source,
    root.GetProperty("declaredCatalogGraphs").Deserialize<DeclaredCatalogGraph[]>(options)??throw new InvalidDataException("Missing declared catalog/database tuples."),budget):null;
var candidates=declared?discoveries!.Where(d=>d.Candidate is not null).Select(d=>d.Candidate!).ToArray():
    root.GetProperty("qualifiedRuntimeLineages").Deserialize<RuntimeGraphLineage[]>(options)??throw new InvalidDataException("Missing runtime lineage candidates.");
var output=await GameplayRuntimeArchiveQualifier.ReadAsync(source,candidates,budget);
Console.WriteLine(JsonSerializer.Serialize(new{schema=declared?"deviant.archetype-archive-qualification/v1":"deviant.runtime-archive-qualification/v1",sourceRevision=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp),executableSha256=exe,manifestSha256=Convert.ToHexString(SHA256.HashData(bytes)),archiveOnly=true,actualClipPlaybackVerified=false,observedActiveCharacterVerified=false,declaredArchiveDiscoveries=discoveries,elapsedSeconds=watch.Elapsed.TotalSeconds,results=output},options));
