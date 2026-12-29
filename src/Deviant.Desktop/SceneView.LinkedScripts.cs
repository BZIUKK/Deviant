using System.IO;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public partial class SceneView
{
    private const int LinkedPageSize=50;
    private SceneGameObjectRegistryIndex? linkedIndex;
    private SceneScriptLinkCensus? linkedCensus;
    private CancellationTokenSource? linkedCancel;
    private Task linkedTask=Task.CompletedTask;
    private bool linkedScriptsActive;
    private SceneGameObjectRegistryProgress? linkedProgress;
    private IReadOnlyList<SceneScriptGameObjectLink> linkedRows=[];
    private LinkedScriptRow[] linkedFiltered=[];
    private int linkedPage;
    public Func<AssetMemoryBudget?>? LinkedScriptBudgetProvider {get;set;}
    public Func<SceneScriptGameObjectLink,CancellationToken,Task>? OpenLinkedScriptProvider {get;set;}
    public IReadOnlyList<SceneScriptGameObjectLink> LinkedScriptRows=>linkedRows;
    public bool HasLinkedScriptIndex=>linkedIndex is not null;
    private sealed record LinkedScriptRow(SceneScriptGameObjectLink Link)
    {
        public string Label=>$"{Link.Alias.StoredName} · script {Link.Script.Ordinal} · {(Link.IsChildPath?"child path":"scene root")}";
    }
    public async Task IndexSceneLinkedScriptsAsync(CancellationToken token=default)
    {
        if(session is not {} current||section?.Result.Value is not {} document||token.IsCancellationRequested)return;
        if(!linkedTask.IsCompleted){await linkedTask;return;}
        if(linkedIndex is not null){RefreshLinkedScriptsScene();return;}
        using var own=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        linkedCancel=own;
        linkedTask=IndexLinkedScriptsCoreAsync(current,document,own);
        try{await linkedTask;}finally{if(ReferenceEquals(linkedCancel,own))linkedCancel=null;linkedTask=Task.CompletedTask;}
    }
    private async Task IndexLinkedScriptsCoreAsync(ISceneCatalogSession current,Deviant.Assets.SceneSectionDocument document,CancellationTokenSource cancellation)
    {
        SceneGameObjectRegistryIndex? candidate=null;
        linkedScriptsActive=true;linkedProgress=new("Indexing GameObjects",0,0);activityTerminalStage=null;
        UpdateLinkedButtons();UpdateLoadingProgress();
        try
        {
            using var foreground=ForegroundWorkProvider?.Invoke();
            if(BackgroundDrainProvider is {} drain)await drain(cancellation.Token);
            var budget=LinkedScriptBudgetProvider?.Invoke()??new AssetMemoryBudget();
            var progress=new Progress<SceneGameObjectRegistryProgress>(p=>{
                if(!linkedScriptsActive||!ReferenceEquals(linkedCancel,cancellation)||cancellation.IsCancellationRequested)return;
                linkedProgress=p;LinkedScriptStatus.Text=p.Total>0?$"{p.Stage}: {p.Completed:N0}/{p.Total:N0}":p.Stage;
                UpdateLoadingProgress();
            });
            var result=await Task.Run(async()=>{
                var built=await SceneGameObjectRegistryIndex.ReadAsync(current.Snapshot,budget,cancellation.Token,progress);
                try{return (Index:built,Census:await built.ReadAllLinkedScriptsAsync(cancellation.Token,progress));}
                catch{built.Dispose();throw;}
            },cancellation.Token);
            candidate=result.Index;cancellation.Token.ThrowIfCancellationRequested();
            if(!ReferenceEquals(current,session)||!ReferenceEquals(document,section?.Result.Value))throw new OperationCanceledException();
            linkedIndex=candidate;candidate=null;linkedCensus=result.Census;RefreshLinkedScriptsScene();
        }
        catch(OperationCanceledException){LinkedScriptStatus.Text="Index cancelled; no partial results retained.";}
        catch(Exception error){LinkedScriptStatus.Text=$"Linked script index unavailable: {error.Message}";}
        finally{candidate?.Dispose();linkedScriptsActive=false;linkedProgress=null;UpdateLinkedButtons();UpdateLoadingProgress();}
    }
    private async Task CancelLinkedScriptsAsync(bool releaseIndex=false)
    {
        linkedCancel?.Cancel();try{await linkedTask;}catch(OperationCanceledException){}
        if(releaseIndex){linkedIndex?.Dispose();linkedIndex=null;linkedCensus=null;ClearLinkedScriptsScene();}
    }
    private void ClearLinkedScriptsScene()
    {
        if(LinkedScriptRowsList is null)return;
        linkedRows=[];linkedFiltered=[];linkedPage=0;LinkedScriptRowsList.ItemsSource=null;LinkedScriptDetails.Text="";
        LinkedScriptStatus.Text="Load a scene to inspect its stored script aliases.";UpdateLinkedButtons();
    }
    private void RefreshLinkedScriptsScene()
    {
        ClearLinkedScriptsScene();if(section?.Result.Value is not {} document)return;
        if(linkedIndex is null){LinkedScriptStatus.Text="Index stored script aliases on demand. Links are scene-level, not runtime activation.";UpdateLinkedButtons();return;}
        try
        {
            linkedRows=linkedIndex.LinksForDecodedScene(document);
            LinkedScriptStatus.Text=$"{linkedRows.Count:N0} exact scene-level alias links. {linkedCensus?.QualifiedScripts:N0}/{linkedCensus?.ScriptCount:N0} scripts qualified, {linkedIndex.UnqualifiedGroups.Count} group(s) unqualified. Uniqueness is limited to the proven full-width GUID profile; NODE identity remains unknown.";
            FilterLinkedScripts();
        }
        catch(Exception error){linkedIndex.Dispose();linkedIndex=null;linkedCensus=null;LinkedScriptStatus.Text=$"Stored link index invalidated: {error.Message}";}
        UpdateLinkedButtons();
    }
    private void FilterLinkedScripts()
    {
        if(LinkedScriptSearch is null||LinkedScriptRowsList is null||LinkedScriptRange is null)return;var term=LinkedScriptSearch.Text.Trim();
        linkedFiltered=linkedRows.Select(l=>new LinkedScriptRow(l)).Where(r=>term.Length==0||r.Label.Contains(term,StringComparison.OrdinalIgnoreCase)||
            r.Link.Declaration?.ChildPath?.StoredPath.Contains(term,StringComparison.OrdinalIgnoreCase)==true||r.Link.Alias.Key.ToString("X16").Contains(term,StringComparison.OrdinalIgnoreCase)).OrderBy(r=>r.Link.Script.Ordinal).ThenBy(r=>r.Link.Alias.StoredName).ToArray();
        linkedPage=0;ShowLinkedPage();
    }
    private void ShowLinkedPage(){LinkedScriptRowsList.ItemsSource=linkedFiltered.Skip(linkedPage*LinkedPageSize).Take(LinkedPageSize).ToArray();LinkedScriptRange.Text=$"{(linkedFiltered.Length==0?0:linkedPage*LinkedPageSize+1)}–{Math.Min((linkedPage+1)*LinkedPageSize,linkedFiltered.Length)} / {linkedFiltered.Length}";UpdateLinkedButtons();}
    private void UpdateLinkedButtons()
    {
        if(IndexLinkedScriptsButton is null||OpenLinkedScriptButton is null||LinkedScriptRowsList is null||LinkedScriptNext is null)return;
        IndexLinkedScriptsButton.IsEnabled=section?.Result.Value is not null&&!linkedScriptsActive&&linkedIndex is null;
        CancelLinkedScriptsButton.IsEnabled=linkedScriptsActive;LinkedScriptPrevious.IsEnabled=linkedPage>0;LinkedScriptNext.IsEnabled=(linkedPage+1)*LinkedPageSize<linkedFiltered.Length;
        OpenLinkedScriptButton.IsEnabled=!linkedScriptsActive&&OpenLinkedScriptProvider is not null&&LinkedScriptRowsList.SelectedItem is LinkedScriptRow;
    }
    private async void IndexLinkedScripts_Click(object sender,RoutedEventArgs e)=>await IndexSceneLinkedScriptsAsync();
    private void CancelLinkedScripts_Click(object sender,RoutedEventArgs e)=>linkedCancel?.Cancel();
    private void LinkedScriptSearch_Changed(object sender,TextChangedEventArgs e)=>FilterLinkedScripts();
    private void LinkedScriptPrevious_Click(object sender,RoutedEventArgs e){if(linkedPage>0){linkedPage--;ShowLinkedPage();}}
    private void LinkedScriptNext_Click(object sender,RoutedEventArgs e){if((linkedPage+1)*LinkedPageSize<linkedFiltered.Length){linkedPage++;ShowLinkedPage();}}
    private void LinkedScriptSelection_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(LinkedScriptDetails is null)return;
        if(LinkedScriptRowsList.SelectedItem is not LinkedScriptRow row){LinkedScriptDetails.Text="";UpdateLinkedButtons();return;}
        var l=row.Link;var a=l.Alias;var c=a.NestedKey.Context;
        LinkedScriptDetails.Text=$"Script ordinal {l.Script.Ordinal} · alias {a.StoredName}\nAlias key {a.Key:X16} @ {a.ValueOffset}; ObjectId {a.NestedKey.Key:X16} @ {a.NestedKey.ValueOffset}; Context {c.Status}: {c.Identifier:X16} {c.StoredText} @ {c.ValueOffset}\nRegistry group {l.Group?.Identity.Ordinal}, collection {l.Collection?.Identity.Ordinal}; declaration GUID {l.Declaration?.Guid:X16} @ {l.Declaration?.GuidExtent.Offset}\n{(l.IsChildPath?"Child path: "+l.Declaration?.ChildPath?.StoredPath:"Root GameObject")}; NODE unresolved.\nScene section {l.Root?.Scene.Ordinal}, catalog {l.Root?.Catalog.Ordinal}; root GUID {l.RootDeclaration?.Guid:X16}\nScript SHA-256 {l.ScriptSha256}; trailer offset {l.TrailerStart}; group SHA-256 {l.Group?.Source.PayloadSha256}\n{(l.UsedNegativeMarkerCoverage?"Full-width GUID negative marker coverage used for unqualified group(s).":"Qualified registry declarations and collection.")}";
        UpdateLinkedButtons();
    }
    private async void OpenLinkedScript_Click(object sender,RoutedEventArgs e)
    {
        if(LinkedScriptRowsList.SelectedItem is not LinkedScriptRow row||OpenLinkedScriptProvider is not {} open||section?.Result.Value is not {} doc)return;
        try{if(linkedIndex?.LinksForDecodedScene(doc).Contains(row.Link)!=true)return;await open(row.Link,lifetime.Token);}
        catch(OperationCanceledException){}catch(Exception error){LinkedScriptStatus.Text=error.Message;}
    }
}
