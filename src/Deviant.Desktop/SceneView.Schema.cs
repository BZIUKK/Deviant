using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;
namespace Deviant.Desktop;
public partial class SceneView
{
    private SceneNativeSchemaIndex? schemaIndex;
    private CancellationTokenSource? schemaCancellation;
    private Task schemaTask=Task.CompletedTask;
    private bool schemaActive;
    private SceneSchemaCensusProgress? schemaProgress;
    private SchemaRow[] schemaFiltered=[];
    private int schemaPage;
    private const int SchemaPageSize=50;
    public SceneNativeSchemaIndex? CurrentSchemaIndex=>schemaIndex;
    private sealed record SchemaRow(SceneSchemaCensusRow Value)
    {
        public string Label=>$"{Value.Profile.Key.NativeType} · {Value.Profile.Key.Chain} · {Value.Instances:N0} frames / {Value.Scenes} scenes · {Value.Profile.Capability}";
    }
    public async Task ReadGlobalSceneSchemaAsync(CancellationToken token=default)
    {
        if(token.IsCancellationRequested||session is not {} current)return;
        if(!schemaTask.IsCompleted){await schemaTask;return;}
        if(schemaIndex is not null){try{schemaIndex.EnsureCurrent(current.Snapshot);return;}catch{ReleaseSchemaIndex();}}
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);schemaCancellation=own;
        schemaTask=ReadSchemaCoreAsync(current,own);try{await schemaTask;}finally{if(ReferenceEquals(schemaCancellation,own))schemaCancellation=null;schemaTask=Task.CompletedTask;}
    }
    private async Task ReadSchemaCoreAsync(ISceneCatalogSession current,CancellationTokenSource own)
    {
        SceneNativeSchemaIndex? candidate=null;schemaActive=true;schemaProgress=null;activityTerminalStage=null;UpdateSchemaButtons();UpdateLoadingProgress();SceneSchemaStatus.Text="Reading exact scene-root metadata…";
        try
        {
            using var foreground=ForegroundWorkProvider?.Invoke();if(BackgroundDrainProvider is {} drain)await drain(own.Token);
            var budget=LinkedScriptBudgetProvider?.Invoke()??new AssetMemoryBudget();
            var progress=new Progress<SceneSchemaCensusProgress>(p=>{if(schemaActive&&ReferenceEquals(schemaCancellation,own)&&!own.IsCancellationRequested){schemaProgress=p;SceneSchemaStatus.Text=$"Reading scene schema {p.Visited}/{p.Total}";UpdateLoadingProgress();}});
            candidate=await Task.Run(()=>SceneNativeSchemaIndex.ReadAsync(current.Snapshot,budget,own.Token,progress),own.Token);
            own.Token.ThrowIfCancellationRequested();if(!ReferenceEquals(current,session))return;
            schemaIndex=candidate;candidate=null;SceneSchemaStatus.Text=$"{schemaIndex.QualifiedSections}/{schemaIndex.Candidates} exact DEP-root candidates qualified; {schemaIndex.Frames:N0} frames, {schemaIndex.Rows.Count} observed class chains, {schemaIndex.PhysicalBytesRead/1048576d:N1} MiB metadata input accounted. {schemaIndex.Diagnostics.Count} unavailable. Typed reader availability is not payload qualification. Unknown deeper layers stay raw.";
            if(schemaIndex.Diagnostics.Count>0)SceneSchemaStatus.Text+="\n"+string.Join("\n",schemaIndex.Diagnostics.Take(3));FilterSchemaRows();
        }
        catch(OperationCanceledException){SceneSchemaStatus.Text="Schema census cancelled; no partial index retained.";}
        catch(Exception error){SceneSchemaStatus.Text=$"Schema census unavailable: {error.Message}";}
        finally{candidate?.Dispose();schemaActive=false;schemaProgress=null;UpdateSchemaButtons();UpdateLoadingProgress();}
    }
    private async Task CancelSchemaAsync(bool release=false){schemaCancellation?.Cancel();try{await schemaTask;}catch(OperationCanceledException){}if(release){ReleaseSchemaIndex();ReleaseCameraBanks();ReleaseParticleIndex();}}
    private void ReleaseSchemaIndex()
    {
        schemaIndex?.Dispose();schemaIndex=null;schemaFiltered=[];schemaPage=0;if(SceneSchemaRows is null)return;SceneSchemaRows.ItemsSource=null;SceneSchemaDetails.Text="";SceneSchemaStatus.Text="Index the archive's exact scene-root class profiles on demand.";UpdateSchemaButtons();
    }
    private void FilterSchemaRows()
    {
        if(SceneSchemaSearch is null||SceneSchemaRows is null||SceneSchemaRange is null)return;var term=SceneSchemaSearch.Text.Trim();
        schemaFiltered=schemaIndex?.Rows.Select(r=>new SchemaRow(r)).Where(r=>term.Length==0||r.Label.Contains(term,StringComparison.OrdinalIgnoreCase)||r.Value.Profile.Decoder.Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray()??[];schemaPage=0;ShowSchemaPage();
    }
    private void ShowSchemaPage(){SceneSchemaRows.ItemsSource=schemaFiltered.Skip(schemaPage*SchemaPageSize).Take(SchemaPageSize).ToArray();SceneSchemaRange.Text=$"{(schemaFiltered.Length==0?0:schemaPage*SchemaPageSize+1)}–{Math.Min((schemaPage+1)*SchemaPageSize,schemaFiltered.Length)} / {schemaFiltered.Length}";UpdateSchemaButtons();}
    private void UpdateSchemaButtons(){if(IndexSceneSchemaButton is null||SceneSchemaNext is null)return;IndexSceneSchemaButton.IsEnabled=session is not null&&!schemaActive&&schemaIndex is null;CancelSceneSchemaButton.IsEnabled=schemaActive&&!cameraBankActive&&!particleIndexActive;SceneSchemaPrevious.IsEnabled=schemaPage>0;SceneSchemaNext.IsEnabled=(schemaPage+1)*SchemaPageSize<schemaFiltered.Length;UpdateCameraBankButtons();UpdateParticleButtons();}
    private async void IndexSceneSchema_Click(object sender,RoutedEventArgs e)=>await ReadGlobalSceneSchemaAsync();
    private void CancelSceneSchema_Click(object sender,RoutedEventArgs e){if(schemaActive&&!cameraBankActive&&!particleIndexActive)schemaCancellation?.Cancel();}
    private void SceneSchemaSearch_Changed(object sender,TextChangedEventArgs e)=>FilterSchemaRows();
    private void SceneSchemaPrevious_Click(object sender,RoutedEventArgs e){if(schemaPage>0){schemaPage--;ShowSchemaPage();}}
    private void SceneSchemaNext_Click(object sender,RoutedEventArgs e){if((schemaPage+1)*SchemaPageSize<schemaFiltered.Length){schemaPage++;ShowSchemaPage();}}
    private void SceneSchemaSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(SceneSchemaDetails is null)return;SceneSchemaDetails.Text="";
        if(SceneSchemaRows.SelectedItem is not SchemaRow row||schemaIndex is null||session is not {} current)return;
        try{schemaIndex.EnsureCurrent(current.Snapshot);}catch(Exception error){ReleaseSchemaIndex();SceneSchemaStatus.Text=error.Message;return;}
        var value=row.Value;var key=value.Profile.Key;
        SceneSchemaDetails.Text=$"Native type {key.NativeType}\nExact stored class chain: {key.Chain}\nDeclared layers {key.DeclaredClasses}; observed {key.ObservedClasses}; unknown deeper: {key.HasUnknownDeeperClasses}\n{value.Profile.Capability}: {value.Profile.Decoder}\n{value.Profile.Qualification}\nInstances: {value.Instances:N0} across {value.Scenes} exact roots. Representative source identities:\n"+string.Join("\n",value.Examples.Select(x=>$"Scene {x.Scene.Ordinal}, native ID {x.NativeId}, frame {x.FrameIndex}, payload {x.Payload.Offset}+{x.Payload.Length}"));
    }
}
