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
    public SceneNativeSchemaIndex? CurrentComponentIndex=>particleIndex;
    private sealed record ParticleBrowseRow(ParticleEmitterIndexRow? Particle,SceneStoredComponentFrame? Component,string SceneLabel)
    {
        public ResourceIdentity Identity=>Particle?.Emitter.Identity??Component!.Identity;
        public long SceneOrdinal=>Identity.Ordinal;
        public ParticleIndexLink? Node=>Particle?.Emitter.Node??Component?.Node;
        public bool CanNavigate=>Particle?.CanNavigate??Component!.CanNavigate;
        public string Label
        {
            get
            {
                string body=Particle is { } p?$"Emitter {p.Emitter.NativeId} | "+
                    (p.Shape is { } s?$"Shape {s.NativeId}":$"Shape {p.Emitter.Relation?.Status.ToString()??"unqualified"}")+(p.Instances is { } i?$" | {i.ExactEmitterReferences:N0}{(i.Complete?"":"+")} stored instance refs":" | Instance refs unavailable"):
                    $"{Component!.ClassLabel} {Component.NativeId}"+(string.IsNullOrWhiteSpace(Component.StoredName)?"":$" | {DisplayName(Component.StoredName)}");
                return $"{SceneLabel} (#{SceneOrdinal}) | {body}"+(CanNavigate?"":" | No qualified node");
            }
        }
        private static string DisplayName(string name)=>name.Length>128?name[..128]+"...":name;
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
        UpdateSchemaButtons();UpdateLoadingProgress();ParticleIndexStatus.Text="Finding stored particles, cameras and lights in recognized scene roots.";
        try
        {
            using var foreground=ForegroundWorkProvider?.Invoke();if(BackgroundDrainProvider is {} drain)await drain(own.Token);
            var budget=LinkedScriptBudgetProvider?.Invoke()??new AssetMemoryBudget();
            var progress=new Progress<SceneSchemaCensusProgress>(p=>
            {
                if(particleIndexActive&&ReferenceEquals(schemaCancellation,own)&&!own.IsCancellationRequested)
                {schemaProgress=p;ParticleIndexStatus.Text=$"Reading scene component metadata {p.Visited}/{p.Total}";UpdateLoadingProgress();}
            });
            candidate=await Task.Run(()=>SceneNativeSchemaIndex.ReadComponentIndexAsync(current.Snapshot,budget,own.Token,progress),own.Token);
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
            var coverage=particleIndex.ParticleCoverage!;var camera=particleIndex.CameraCoverage!;var light=particleIndex.LightCoverage!;
            ParticleIndexStatus.Text=$"{coverage.QualifiedEmitters}/{coverage.Emitters} particle emitters, {coverage.QualifiedShapes}/{coverage.Shapes} shapes; {camera.Qualified}/{camera.Observed} cameras; {light.Rows.Sum(r=>r.Qualified)}/{light.Rows.Sum(r=>r.Observed)} lights. {particleIndex.QualifiedSections}/{particleIndex.Candidates} scene roots qualified. " +
                $"{particleIndex.ParticleInstancePrefixCount:N0} PEMITINS class prefixes. "+(particleIndex.ParticleInstanceCoverage is { } links?
                $"{links.Sampled:N0}/{links.Prefixes:N0} inspected; {links.ExactEmitterReferences:N0} exact stored emitter links, {links.ExactNodeReferences:N0} also exact local NODE; {links.AbsentEmitter:N0} absent, {links.Other:N0} unresolved, {links.Truncated:N0} unavailable, {links.Skipped:N0} uninspected. ":"Instance links unavailable. ")+
                $"{coverage.Diagnostics.Concat(camera.Diagnostics).Concat(light.Diagnostics).Distinct().Count()} findings reported across profiles. Stored fields only; no simulation, runtime behavior or rendered appearance inferred.";
            FilterParticleRows();
        }
        catch(OperationCanceledException){ParticleIndexStatus.Text="Component search cancelled; no partial index retained.";}
        catch(Exception error){ParticleIndexStatus.Text=$"Component search unavailable: {error.Message}";}
        finally{candidate?.Dispose();particleIndexActive=false;schemaActive=false;schemaProgress=null;UpdateSchemaButtons();UpdateLoadingProgress();}
    }

    private void ReleaseParticleIndex()
    {
        particleIndex?.Dispose();particleIndex=null;particleFiltered=[];particlePage=0;particleSceneLabels=new Dictionary<long,string>();
        if(ParticleIndexRows is null)return;
        ParticleIndexRows.ItemsSource=null;ParticleIndexDetails.Text="";ParticleIndexRange.Text="";
        ParticleIndexStatus.Text="Find stored particles, cameras and lights across recognized scene roots on demand.";UpdateParticleButtons();
    }

    private void UpdateParticleButtons()
    {
        if(FindParticleEmittersButton is null||OpenParticleEmitterButton is null)return;
        FindParticleEmittersButton.IsEnabled=session is not null&&!schemaActive&&!particleNavigationActive&&particleIndex is null;
        CancelParticleSearchButton.IsEnabled=particleIndexActive;
        ParticlePreviousButton.IsEnabled=!particleNavigationActive&&particlePage>0;
        ParticleNextButton.IsEnabled=!particleNavigationActive&&(particlePage+1)*ParticlePageSize<particleFiltered.Length;
        OpenParticleEmitterButton.IsEnabled=!schemaActive&&!particleNavigationActive&&particleIndex is not null&&
            ParticleIndexRows.SelectedItem is ParticleBrowseRow {CanNavigate:true};
    }

    private void FilterParticleRows()
    {
        if(ParticleIndexRows is null||ParticleIndexSearch is null||ParticleIndexRange is null||ComponentClassFilter is null)return;
        var filter=ParticleIndexSearch.Text.Trim();
        var choice=ComponentClassFilter.SelectedIndex;
        IEnumerable<ParticleBrowseRow> rows=[];
        if(particleIndex is { } index)
        {
            if(choice is 0 or 1)rows=index.ParticleRows.Select(r=>new ParticleBrowseRow(r,null,SceneLabel(r.SceneOrdinal)));
            if(choice!=1)
            {
                uint type=choice switch{2=>2007u,3=>2048u,4=>2049u,5=>2050u,6=>2178u,_=>0u};
                rows=rows.Concat(index.LightCameraRows.Where(f=>choice==0||f.NativeType==type)
                    .Select(f=>new ParticleBrowseRow(null,f,SceneLabel(f.SceneOrdinal))));
            }
        }
        particleFiltered=rows.Where(r=>filter.Length==0||r.Label.Contains(filter,StringComparison.OrdinalIgnoreCase)||
            (r.Particle?.Shape?.Relation is { } shader&&$"Shader {shader.Type}/{shader.Id}".Contains(filter,StringComparison.OrdinalIgnoreCase))||
            r.Component?.StoredName?.Contains(filter,StringComparison.OrdinalIgnoreCase)==true).ToArray();
        string SceneLabel(long ordinal)=>particleSceneLabels.GetValueOrDefault(ordinal)??"Scene";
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
    private void ComponentClassFilter_Changed(object sender,SelectionChangedEventArgs e)=>FilterParticleRows();
    private void ParticlePrevious_Click(object sender,RoutedEventArgs e){if(ParticlePreviousButton.IsEnabled){particlePage--;ShowParticlePage();}}
    private void ParticleNext_Click(object sender,RoutedEventArgs e){if(ParticleNextButton.IsEnabled){particlePage++;ShowParticlePage();}}

    private void ParticleIndexSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(ParticleIndexDetails is null)return;ParticleIndexDetails.Text="";UpdateParticleButtons();
        if(ParticleIndexRows.SelectedItem is not ParticleBrowseRow row||particleIndex is not {} index||session is not {} current)return;
        try{index.EnsureCurrent(current.Snapshot);}
        catch(Exception error){ReleaseParticleIndex();ParticleIndexStatus.Text=error.Message;return;}
        static string Value(float? f)=>f?.ToString("G9",CultureInfo.InvariantCulture)??"unqualified";
        static string Link(ParticleIndexLink? link)=>link is null?"unqualified":$"{link.Type}/{link.Id} ({link.Status})";
        if(row.Component is { } component)
        {
            var text=new System.Text.StringBuilder();
            text.AppendLine($"Exact source: {row.Label}").AppendLine(component.Identity.Key);
            text.AppendLine($"{component.ClassLabel} body: {(component.Qualified?"qualified":"unqualified")}; source pair {(component.UniqueSource?"unique":"ambiguous")}; payload {component.Payload.Offset}+{component.Payload.Length}; unknown bytes {component.UnknownBytes}");
            text.AppendLine($"NODE: {Link(component.Node)}");
            if(component.Reference is { } r)text.AppendLine($"Stored associated reference: {r.Type}/{r.Id} ({(r.AbsentOrDisabled?"absent or conditionally disabled":r.Status.ToString())})");
            foreach(var f in component.Fields)text.AppendLine($"{f.Name}: {Value(f.Float)} (raw 0x{f.Raw:X8})");
            text.AppendLine("Stored parameters; units, rendered appearance and camera motion not inferred.");
            ParticleIndexDetails.Text=text.ToString();return;
        }
        var emitter=row.Particle!.Emitter;var shape=row.Particle.Shape;
        ParticleIndexDetails.Text=$"Exact source: {row.Label}\n{emitter.Identity.Key}\nPARTICLE v21: {(emitter.Qualified?"qualified":"unqualified")}; source pair {(emitter.UniqueSource?"unique":"ambiguous")}; payload {emitter.Payload.Offset}+{emitter.Payload.Length}; unknown bytes {emitter.UnknownBytes}\n"+
            $"NODE: {Link(emitter.Node)}\nParticle shape: {Link(emitter.Relation)}\nEmitter LifeTime: {Value(emitter.LifeTime)}; WindStrength: {Value(emitter.WindStrength)}\n"+
            (row.Particle.Instances is { } links?$"Stored instance references in this scene: {links.ExactEmitterReferences:N0}{(links.Complete?"":" or more (partial inspection)")}; {links.ExactNodeReferences:N0} also exact local NODE records. Not active spawned particles.\n":"Stored instance references unavailable.\n")+
            (shape is null?"Shape body unavailable.":$"Shape PARTICLE v28, unknown bytes {shape.UnknownBytes}\nShader: {Link(shape.Relation)}\nShape LifeTime: {Value(shape.LifeTime)}; SpawnVel: {Value(shape.SpawnVel)}; MaxParticleSize: {Value(shape.MaxParticleSize)}")+
            "\nExact stored values; units and runtime behavior not inferred.";
    }

    private async void OpenParticleEmitter_Click(object sender,RoutedEventArgs e)=>await OpenSelectedParticleEmitterAsync();
    public async Task OpenSelectedParticleEmitterAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||particleNavigationActive||schemaActive||sectionLoadingActive||renderLoadingActive||scenePipelineActive||exportActive||regionsLoadingActive||
            ParticleIndexRows.SelectedItem is not ParticleBrowseRow row||!row.CanNavigate||
            particleIndex is not {} index||session is not {} current)return;
        particleNavigationActive=true;UpdateParticleButtons();
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        try
        {
            index.EnsureCurrent(current.Snapshot);
            var loaded=section;
            if(loaded?.Result.Value?.SourceContainer.Ordinal!=row.SceneOrdinal)
                loaded=await TrackLoadAsync(new(row.Identity.IndexContentId,row.SceneOrdinal),own.Token);
            own.Token.ThrowIfCancellationRequested();
            if(loaded is null||!ReferenceEquals(session,current)||!ReferenceEquals(index,particleIndex)||
                !ReferenceEquals(section,loaded)||!ReferenceEquals(ParticleIndexRows.SelectedItem,row))return;
            index.EnsureCurrent(current.Snapshot);
            bool qualified=row.Particle is { } p?SceneParticleIndex.CanOpen(p,loaded,current.Revision):SceneStoredComponentIndex.CanOpen(row.Component!,loaded,current.Revision);
            if(!qualified)
            {ParticleIndexDetails.Text+="\nExact component/NODE association could not be revalidated in the opened scene.";return;}
            var node=loaded.Result.Value!.Hierarchy.Nodes.Single(n=>n.Identity==row.Node!.Target);
            SelectNode(node,row.Identity);
            ParticleIndexDetails.Text+="\nExact component opened in the Components inspector below; no geometry loaded.";
        }
        catch(OperationCanceledException){}
        catch(Exception error){ParticleIndexDetails.Text+="\nCould not open exact component: "+error.Message;}
        finally{particleNavigationActive=false;UpdateParticleButtons();}
    }
}