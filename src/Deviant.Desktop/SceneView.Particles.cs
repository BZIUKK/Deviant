using System.IO;
using Deviant.Core;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Scenes;

namespace Deviant.Desktop;

public partial class SceneView
{
    private SceneNativeSchemaIndex? particleIndex;
    private bool particleIndexActive,particleNavigationActive;
    private const int ParticlePageSize=32;
    private int particlePage;
    private ParticleBrowseRow[] particleFiltered=[];
    private IReadOnlyDictionary<long,string> particleSceneLabels=new Dictionary<long,string>();
    public SceneNativeSchemaIndex? CurrentParticleIndex=>particleIndex;
    private sealed record ParticleBrowseRow(ParticleEmitterIndexRow Value,string SceneLabel)
    {
        public string Label=>$"{SceneLabel} (#{Value.SceneOrdinal}) | Emitter {Value.Emitter.NativeId} | " +
            (Value.Shape is { } s?$"Shape {s.NativeId}":$"Shape {Value.Emitter.Relation?.Status.ToString()??"unqualified"}")+
            (Value.CanNavigate?"":" | No qualified node");
    }

    public async Task ReadGlobalParticleIndexAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||session is not {} current||particleNavigationActive)return;
        if(!schemaTask.IsCompleted){await schemaTask;return;}
        if(particleIndex is not null){try{particleIndex.EnsureCurrent(current.Snapshot);return;}catch{ReleaseParticleIndex();}}
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);schemaCancellation=own;
        schemaTask=ReadParticleIndexCoreAsync(current,own);
        try{await schemaTask;}finally{if(ReferenceEquals(schemaCancellation,own))schemaCancellation=null;schemaTask=Task.CompletedTask;}
    }

    private async Task ReadParticleIndexCoreAsync(ISceneCatalogSession current,CancellationTokenSource own)
    {
        SceneNativeSchemaIndex? candidate=null;schemaActive=true;particleIndexActive=true;schemaProgress=null;activityTerminalStage=null;
        UpdateSchemaButtons();UpdateLoadingProgress();ParticleIndexStatus.Text="Finding stored particle emitters in recognized scene roots.";
        try
        {
            using var foreground=ForegroundWorkProvider?.Invoke();if(BackgroundDrainProvider is {} drain)await drain(own.Token);
            var budget=LinkedScriptBudgetProvider?.Invoke()??new AssetMemoryBudget();
            var progress=new Progress<SceneSchemaCensusProgress>(p=>
            {
                if(particleIndexActive&&ReferenceEquals(schemaCancellation,own)&&!own.IsCancellationRequested)
                {schemaProgress=p;ParticleIndexStatus.Text=$"Reading particle metadata {p.Visited}/{p.Total}";UpdateLoadingProgress();}
            });
            candidate=await Task.Run(()=>SceneNativeSchemaIndex.ReadParticleIndexAsync(current.Snapshot,budget,own.Token,progress),own.Token);
            own.Token.ThrowIfCancellationRequested();if(!ReferenceEquals(current,session))return;
            // Existing catalogue labels are optional, not particle identity evidence. Do not discover/render additional scenes to get names.
            IReadOnlyDictionary<long,string> labels=new Dictionary<long,string>();
            try
            {
                var page=await current.QueryAsync(null,0,1000,own.Token);
                labels=page.Entries.Where(d=>d.Revision==candidate.Revision)
                    .GroupBy(d=>d.Identity.Ordinal).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Label);
            }
            catch(InvalidDataException){}
            catch(ArchiveException error) when(error.Code=="SourceChanged"){throw;}
            catch(ArchiveException){}
            catch(IOException){}
            own.Token.ThrowIfCancellationRequested();if(!ReferenceEquals(current,session))return;candidate.EnsureCurrent(current.Snapshot);
            particleIndex=candidate;candidate=null;particleSceneLabels=labels;
            var coverage=particleIndex.ParticleCoverage!;
            ParticleIndexStatus.Text=$"{coverage.QualifiedEmitters}/{coverage.Emitters} emitter bodies, {coverage.QualifiedShapes}/{coverage.Shapes} shape bodies in {coverage.Sections} particle-containing roots; {particleIndex.QualifiedSections}/{particleIndex.Candidates} scene roots qualified. " +
                $"{particleIndex.ParticleInstancePrefixCount:N0} PEMITINS class prefixes (not verified instance links). {coverage.Diagnostics.Count} unqualified findings. Stored fields only; no simulation or instance behavior inferred.";
            FilterParticleRows();
        }
        catch(OperationCanceledException){ParticleIndexStatus.Text="Particle search cancelled; no partial index retained.";}
        catch(Exception error){ParticleIndexStatus.Text=$"Particle search unavailable: {error.Message}";}
        finally{candidate?.Dispose();particleIndexActive=false;schemaActive=false;schemaProgress=null;UpdateSchemaButtons();UpdateLoadingProgress();}
    }

    private void ReleaseParticleIndex()
    {
        particleIndex?.Dispose();particleIndex=null;particleFiltered=[];particlePage=0;particleSceneLabels=new Dictionary<long,string>();
        if(ParticleIndexRows is null)return;
        ParticleIndexRows.ItemsSource=null;ParticleIndexDetails.Text="";ParticleIndexRange.Text="";
        ParticleIndexStatus.Text="Find stored particle emitters across recognized scene roots on demand.";UpdateParticleButtons();
    }

    private void UpdateParticleButtons()
    {
        if(FindParticleEmittersButton is null||OpenParticleEmitterButton is null)return;
        FindParticleEmittersButton.IsEnabled=session is not null&&!schemaActive&&!particleNavigationActive&&particleIndex is null;
        CancelParticleSearchButton.IsEnabled=particleIndexActive;
        ParticlePreviousButton.IsEnabled=!particleNavigationActive&&particlePage>0;
        ParticleNextButton.IsEnabled=!particleNavigationActive&&(particlePage+1)*ParticlePageSize<particleFiltered.Length;
        OpenParticleEmitterButton.IsEnabled=!schemaActive&&!particleNavigationActive&&particleIndex is not null&&
            ParticleIndexRows.SelectedItem is ParticleBrowseRow {Value.CanNavigate:true};
    }

    private void FilterParticleRows()
    {
        if(ParticleIndexRows is null||ParticleIndexSearch is null||ParticleIndexRange is null)return;
        var filter=ParticleIndexSearch.Text.Trim();
        particleFiltered=particleIndex?.ParticleRows.Select(r=>new ParticleBrowseRow(r,particleSceneLabels.GetValueOrDefault(r.SceneOrdinal)??"Scene"))
            .Where(r=>filter.Length==0||r.Label.Contains(filter,StringComparison.OrdinalIgnoreCase)||
                (r.Value.Shape?.Relation is { } shader&&$"Shader {shader.Type}/{shader.Id}".Contains(filter,StringComparison.OrdinalIgnoreCase))).ToArray()??[];
        particlePage=0;ShowParticlePage();
    }
    private void ShowParticlePage()
    {
        ParticleIndexRows.ItemsSource=particleFiltered.Skip(particlePage*ParticlePageSize).Take(ParticlePageSize).ToArray();
        ParticleIndexRange.Text=$"{(particleFiltered.Length==0?0:particlePage*ParticlePageSize+1)}-{Math.Min((particlePage+1)*ParticlePageSize,particleFiltered.Length)} / {particleFiltered.Length}";
        UpdateParticleButtons();
    }
    private async void FindParticleEmitters_Click(object sender,RoutedEventArgs e)=>await ReadGlobalParticleIndexAsync();
    private void CancelParticleSearch_Click(object sender,RoutedEventArgs e){if(particleIndexActive)schemaCancellation?.Cancel();}
    private void ParticleIndexSearch_Changed(object sender,TextChangedEventArgs e)=>FilterParticleRows();
    private void ParticlePrevious_Click(object sender,RoutedEventArgs e){if(ParticlePreviousButton.IsEnabled){particlePage--;ShowParticlePage();}}
    private void ParticleNext_Click(object sender,RoutedEventArgs e){if(ParticleNextButton.IsEnabled){particlePage++;ShowParticlePage();}}

    private void ParticleIndexSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(ParticleIndexDetails is null)return;ParticleIndexDetails.Text="";UpdateParticleButtons();
        if(ParticleIndexRows.SelectedItem is not ParticleBrowseRow row||particleIndex is not {} index||session is not {} current)return;
        try{index.EnsureCurrent(current.Snapshot);}
        catch(Exception error){ReleaseParticleIndex();ParticleIndexStatus.Text=error.Message;return;}
        var emitter=row.Value.Emitter;var shape=row.Value.Shape;
        static string Value(float? f)=>f?.ToString("G9",CultureInfo.InvariantCulture)??"unqualified";
        static string Link(ParticleIndexLink? link)=>link is null?"unqualified":$"{link.Type}/{link.Id} ({link.Status})";
        ParticleIndexDetails.Text=$"Exact source: {row.Label}\n{emitter.Identity.Key}\nPARTICLE v21: {(emitter.Qualified?"qualified":"unqualified")}; source pair {(emitter.UniqueSource?"unique":"ambiguous")}; payload {emitter.Payload.Offset}+{emitter.Payload.Length}; unknown bytes {emitter.UnknownBytes}\n"+
            $"NODE: {Link(emitter.Node)}\nParticle shape: {Link(emitter.Relation)}\nEmitter LifeTime: {Value(emitter.LifeTime)}; WindStrength: {Value(emitter.WindStrength)}\n"+
            (shape is null?"Shape body unavailable.":$"Shape PARTICLE v28, unknown bytes {shape.UnknownBytes}\nShader: {Link(shape.Relation)}\nShape LifeTime: {Value(shape.LifeTime)}; SpawnVel: {Value(shape.SpawnVel)}; MaxParticleSize: {Value(shape.MaxParticleSize)}")+
            "\nExact stored values; units and runtime behavior not inferred.";
    }

    private async void OpenParticleEmitter_Click(object sender,RoutedEventArgs e)=>await OpenSelectedParticleEmitterAsync();
    public async Task OpenSelectedParticleEmitterAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||particleNavigationActive||schemaActive||sectionLoadingActive||renderLoadingActive||scenePipelineActive||exportActive||regionsLoadingActive||
            ParticleIndexRows.SelectedItem is not ParticleBrowseRow row||!row.Value.CanNavigate||
            particleIndex is not {} index||session is not {} current)return;
        particleNavigationActive=true;UpdateParticleButtons();
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        try
        {
            index.EnsureCurrent(current.Snapshot);
            var loaded=section;
            if(loaded?.Result.Value?.SourceContainer.Ordinal!=row.Value.SceneOrdinal)
                loaded=await TrackLoadAsync(new(row.Value.Emitter.Identity.IndexContentId,row.Value.SceneOrdinal),own.Token);
            own.Token.ThrowIfCancellationRequested();
            if(loaded is null||!ReferenceEquals(session,current)||!ReferenceEquals(index,particleIndex)||
                !ReferenceEquals(section,loaded)||!ReferenceEquals(ParticleIndexRows.SelectedItem,row))return;
            index.EnsureCurrent(current.Snapshot);
            if(!SceneParticleIndex.CanOpen(row.Value,loaded,current.Revision))
            {ParticleIndexDetails.Text+="\nExact emitter/NODE association could not be revalidated in the opened scene.";return;}
            var node=loaded.Result.Value!.Hierarchy.Nodes.Single(n=>n.Identity==row.Value.Emitter.Node!.Target);
            SelectNode(node,row.Value.Emitter.Identity);
            ParticleIndexDetails.Text+="\nExact emitter opened in the Components inspector below; no geometry loaded.";
        }
        catch(OperationCanceledException){}
        catch(Exception error){ParticleIndexDetails.Text+="\nCould not open exact emitter: "+error.Message;}
        finally{particleNavigationActive=false;UpdateParticleButtons();}
    }
}