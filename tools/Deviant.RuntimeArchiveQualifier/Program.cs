using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

if(args.Length!=2)throw new ArgumentException("Usage: <BigFile_PC.idx> <scene-manifest.json|--controls>");
var watch=Stopwatch.StartNew();var source=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget(2L*1024*1024*1024);
const string exe="ecf52321921387e683904e089082d76b973326fc093af14e524056715519c1cf";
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
