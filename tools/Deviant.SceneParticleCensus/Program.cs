using Deviant.Archives;
using Deviant.Browser;
var snapshot=await new ArchiveReader().OpenAsync(args[0]);using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(3));var budget=new AssetMemoryBudget(512L*1024*1024);
using var index=await SceneNativeSchemaIndex.ReadComponentIndexAsync(snapshot,budget,stop.Token);
var result=index.ParticleCoverage??throw new InvalidOperationException("Particle coverage unavailable.");
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
if(index.ParticleRows.Count!=240||index.ParticleRows.Select(r=>r.Emitter.Identity).Distinct().Count()!=240||
    index.ParticleRows.Select(r=>r.SceneOrdinal).Distinct().Count()!=42||index.ParticleRows.Select(r=>r.Shape?.Identity).Distinct().Count()!=112)
    throw new InvalidOperationException("Compact exact emitter/shape join differs from census.");
if(index.ParticleInstancePrefixCount!=23331||index.ParticleRows.Any(r=>r.Shape?.Relation is not {Type:2133,Status:Deviant.Assets.ReferenceStatus.Unique,Target:not null}))
    throw new InvalidOperationException("Prefix count or unique shader join differs.");
Console.WriteLine($"INDEX rows={index.ParticleRows.Count} uniqueShapes={index.ParticleRows.Select(r=>r.Shape?.Identity).Distinct().Count()} roots={index.ParticleRows.Select(r=>r.SceneOrdinal).Distinct().Count()} navigablePairs={index.ParticleRows.Count(r=>r.CanNavigate)} instancePrefixes={index.ParticleInstancePrefixCount} retained={budget.UsedBytes}");
var light=index.LightCoverage??throw new InvalidOperationException("Light coverage unavailable.");
var camera=index.CameraCoverage??throw new InvalidOperationException("Camera coverage unavailable.");
var expected=new Dictionary<uint,int>{{2007,217},{2048,3567},{2049,1364},{2050,54},{2178,2606}};
if(index.LightCameraRows.Count!=7808||index.LightCameraRows.Select(r=>r.Identity).Distinct().Count()!=7808||
    index.LightCameraRows.Any(r=>!r.Qualified)||!index.LightCameraRows.GroupBy(r=>r.NativeType).ToDictionary(g=>g.Key,g=>g.Count()).OrderBy(p=>p.Key).SequenceEqual(expected.OrderBy(p=>p.Key))||
    camera.Qualified!=217||camera.UniqueNodes!=217||light.Rows.Sum(r=>r.Qualified)!=7591||light.Diagnostics.Count!=0||camera.Diagnostics.Count!=0)
    throw new InvalidOperationException("Combined exact camera/light rows differ from qualified census.");
foreach(var g in index.LightCameraRows.GroupBy(r=>r.NativeType).OrderBy(g=>g.Key))
    Console.WriteLine($"COMPONENT type={g.Key} rows={g.Count()} qualified={g.Count(r=>r.Qualified)} uniqueNode={g.Count(r=>r.CanNavigate)} roots={g.Select(r=>r.SceneOrdinal).Distinct().Count()}");
Console.WriteLine($"COMBINED visibleRows={index.ParticleRows.Count+index.LightCameraRows.Count} physical={index.PhysicalBytesRead} retained={budget.UsedBytes} peak={budget.PeakBytes}");
index.EnsureCurrent(snapshot);index.Dispose();
if(budget.UsedBytes!=0)throw new InvalidOperationException("Particle census leaked memory budget.");
if(result.Sections!=42||result.Emitters!=240||result.Shapes!=112)throw new InvalidOperationException("Particle census scope differs from independently verified root inventory.");
if(result.QualifiedEmitters!=result.Emitters||result.QualifiedShapes!=result.Shapes)throw new InvalidOperationException("Unqualified particle payload(s) remain; see exact diagnostics.");
if(result.ExactShapeLinks!=result.Emitters||result.ExactShaderLinks!=result.Shapes||result.UnknownSuffixes!=0||result.Diagnostics.Count!=0)throw new InvalidOperationException("Stored shape/shader linkage or endpoint coverage differs; see diagnostics.");
if(result.PhysicalBytesRead>128L*1024*1024)throw new InvalidOperationException("Selected payload census exceeded physical bound.");
Console.WriteLine("PASS all exact root particle profile bodies qualified; bounded selected payload reads; memory budget released.");
using(var cancel=new CancellationTokenSource())
{
    var progress=new CancelAfterRoots(cancel);
    try
    {
        using var unexpected=await SceneNativeSchemaIndex.ReadComponentIndexAsync(snapshot,budget,cancel.Token,progress);
        throw new InvalidOperationException("Mid-cancel published an index.");
    }
    catch(OperationCanceledException) when(cancel.IsCancellationRequested&&progress.Visited>=4)
    {if(budget.UsedBytes!=0)throw new InvalidOperationException("Cancelled index leaked reservation.");Console.WriteLine("PASS cancellation after actual root reads publishes no partial index and drains budget.");}
}
sealed class CancelAfterRoots(CancellationTokenSource cancel):IProgress<SceneSchemaCensusProgress>
{
    public int Visited{get;private set;}
    public void Report(SceneSchemaCensusProgress p){Visited=p.Visited;if(p.Visited>=4)cancel.Cancel();}
}
