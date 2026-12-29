using Deviant.Assets;
using System.Globalization;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Animation;

namespace Deviant.Desktop;

public partial class GameplayAnimationGraphView : UserControl
{
    public sealed record GraphChoice(long Ordinal,uint Id,string Label);
    public sealed record AssignmentModelChoice(ResourceIdentity Identity,ResourceIdentity Catalog,string Label);
    public sealed record Row(string Name,uint ClipId,uint RowIndex,ushort NodeId,float? DurationSeconds,int? Frames,int? TrackRows,int Uses,string Character,string Status,GameplayAnimationGraphRow Evidence,long GraphOrdinal=-1)
    {
        public string AssignedModelSummary => SummarizeAssignedModels(Character);
    }
    private ArchiveSnapshot? snapshot; private AssetMemoryBudget? budget;
    private AssetMemoryBudget.Reservation? retained;
    private CancellationTokenSource? cancellation;private long generation;
    private readonly HashSet<Task> activeReads=[];
    private GameplayAnimationGraphInspection? inspection; private Row[] rows=[]; private bool updating;
    private ICollectionView? rowView;
    private GraphChoice[] allChoices=[]; private GameplayAssignedModel[] assignments=[];private bool assignmentsLoaded;
    public GameplayAnimationGraphView()=>InitializeComponent();
    public IReadOnlyList<AssignmentModelChoice> AssignedModels=>AssignmentModels.ItemsSource as AssignmentModelChoice[]??[];
    public IReadOnlyList<GameplayAssignedModel> VerifiedAssignments=>assignments;
    private IEnumerable<GameplayAssignedModel> FilteredAssignments => AssignmentEvidenceFilter?.SelectedIndex switch
    {
        1=>assignments.Where(a=>a.ObservedActive),
        2=>assignments.Where(a=>a.ArchetypeDeclared),
        _=>assignments
    };
    public void SelectAssignmentEvidence(int category)
    {
        if(category is <0 or >2)throw new ArgumentOutOfRangeException(nameof(category));
        AssignmentEvidenceFilter.SelectedIndex=category;
    }
    private void RebuildAssignmentModels()
    {
        AssignmentModels.ItemsSource=FilteredAssignments.GroupBy(a=>(a.Catalog,a.SourceRig))
            .Select(g=>g.First() with {ObservedActive=g.Any(a=>a.ObservedActive),ArchetypeDeclared=g.Any(a=>a.ArchetypeDeclared)})
            .OrderBy(a=>a.StoredHeadContext is null).ThenBy(a=>a.StoredHeadContext?.DisplayName,StringComparer.OrdinalIgnoreCase)
            .ThenBy(a=>a.SkeletonId).ThenBy(a=>a.CatalogId).Select(a=>new AssignmentModelChoice(a.SourceRig,a.Catalog,a.StoredHeadContext?.DisplayName??$"Unnamed model · {a.CatalogId}")).Where(a=>string.IsNullOrWhiteSpace(ModelFilter?.Text)||a.Label.Contains(ModelFilter.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    private void ModelFilter_Changed(object sender,TextChangedEventArgs e)
    {
        if(updating||AssignmentModels is null)return;
        var prior=AssignmentModels.SelectedItems.Cast<AssignmentModelChoice>().Select(m=>m.Identity).ToArray();
        updating=true;try{RebuildAssignmentModels();}finally{updating=false;}
        SelectAssignedModels(prior);
    }
    private void TechnicalColumns_Changed(object sender,RoutedEventArgs e)
    {
        if(GraphColumn is null)return;var visible=TechnicalColumns.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        foreach(var column in new[]{GraphColumn,ClipIdColumn,DurationColumn,FramesColumn,TrackColumn,UsesColumn,AssignedColumn,EvidenceColumn})column.Visibility=visible;
    }
    private void AssignmentEvidenceChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updating||GraphRows is null||AssignmentModels is null)return;
        updating=true;try{RebuildAssignmentModels();}finally{updating=false;}
        ApplyAssignmentSelection();
    }
    public IReadOnlyList<GraphChoice> GraphChoices=>GraphSelect.ItemsSource as GraphChoice[]??[];
    public IReadOnlyList<Row> VisibleRows=>rowView?.Cast<Row>().ToArray()??[];
    public string Filter {get=>FilterBox.Text;set=>FilterBox.Text=value;}
    public bool IsProcessing=>cancellation is not null||activeReads.Any(t=>!t.IsCompleted);
    public async Task WaitForIdleAsync(){foreach(var task in activeReads.ToArray())try{await task;}catch(Exception){}}
    public string ActivityStatus=>GraphStatus.Text;
    public void Bind(ArchiveSnapshot? source,AssetMemoryBudget? memory=null)
    {
        Cancel();bulkIndex?.Dispose();bulkIndex=null;bulkMode=false;snapshot=source;budget=source is null?null:memory??new AssetMemoryBudget();ClearRows();updating=true;
        try
        {
            var choices=source?.Records.Where(r=>r.Type==GameplayAnimationGraphReader.ResourceType&&r.Validity==ResourceValidity.Valid)
                .Take(GameplayAnimationBulkIndex.MaximumGraphs).Select(r=>new GraphChoice(r.Ordinal,r.Id,$"Graph {r.Id} (archive {r.Ordinal})")).ToArray()??[];

            allChoices=choices;assignments=[];assignmentsLoaded=false;AssignmentEvidenceFilter.SelectedIndex=0;AssignmentModels.ItemsSource=Array.Empty<AssignmentModelChoice>();LoadAssignments.IsEnabled=source is not null;AssignmentStatus.Text="Select one or more source models to filter available graphs. Unverified associations remain unknown.";
            GraphSelect.ItemsSource=choices;GraphSelect.SelectedIndex=choices.Length>0?0:-1;FilterBox.Text="";ModelFilter.Text="";LoadAllGraphs.Content="Find animations";if(TechnicalColumns is not null)TechnicalColumns.IsChecked=false;LoadGraph.IsEnabled=choices.Length>0;LoadAllGraphs.IsEnabled=choices.Length>0;
            GraphStatus.Text=source is null?"Open an archive first.":choices.Length==0?"No supported graph choices.":"Find animations once to load character assignments and named gameplay animations.";
        }
        finally{updating=false;}
    }
    public async Task LoadVerifiedAssignmentsAsync(CancellationToken token=default)
    {
        Cancel();var source=snapshot;var memory=budget;if(source is null||memory is null)return;
        ClearRows();assignments=[];assignmentsLoaded=false;updating=true;try{AssignmentModels.ItemsSource=Array.Empty<AssignmentModelChoice>();ResetGraphChoices();}finally{updating=false;}
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);var current=generation;
        LoadAssignments.IsEnabled=false;LoadGraph.IsEnabled=false;AssignmentStatus.Text="Validating observed state and declared archetype assignments against this archive.";
        var work=Task.Run(()=>GameplayAssignmentEvidence.ReadAsync(source,memory,own.Token),own.Token);activeReads.Add(work);
        try
        {
            var data=await work;own.Token.ThrowIfCancellationRequested();if(current!=generation||!ReferenceEquals(source,snapshot))return;
            assignments=data.Assignments.ToArray();assignmentsLoaded=true;updating=true;try
            {
                RebuildAssignmentModels();
                ResetGraphChoices();
            }finally{updating=false;}
            AssignmentStatus.Text=$"{GameplayAssignmentEvidence.DistinctSourceModels(assignments).Count} verified source catalog models; {assignments.Length} graph assignments ({assignments.Count(a=>a.ObservedActive)} observed active, including {assignments.Count(a=>a.ObservedActive&&a.ArchetypeDeclared)} also declared; {assignments.Count(a=>a.ArchetypeDeclared&&!a.ObservedActive)} declared-only). Stored head-context names shown where verified; otherwise model IDs. Partial coverage, not evidence of clip playback."+
                (data.Warnings.Count>0?" "+string.Join(" ",data.Warnings):"");
        }
        catch(OperationCanceledException){if(current==generation)AssignmentStatus.Text="Assignment validation cancelled.";}
        catch(Exception error){if(current==generation)AssignmentStatus.Text=error.Message;}
        finally{activeReads.Remove(work);if(current==generation){cancellation=null;LoadAssignments.IsEnabled=true;LoadGraph.IsEnabled=GraphSelect.SelectedItem is GraphChoice;}own.Dispose();}
    }
    public void SelectAssignedModels(IEnumerable<ResourceIdentity> identities)
    {
        var wanted=identities.ToHashSet();updating=true;try{AssignmentModels.SelectedItems.Clear();foreach(var model in AssignedModels)if(wanted.Contains(model.Identity))AssignmentModels.SelectedItems.Add(model);}finally{updating=false;}
        ApplyAssignmentSelection();
    }
    private void ResetGraphChoices()
    {
        var selected=AssignmentModels.SelectedItems.Cast<AssignmentModelChoice>().Select(a=>(a.Identity,a.Catalog)).ToHashSet();
        var ordinals=FilteredAssignments.Where(a=>selected.Count==0||selected.Contains((a.SourceRig,a.Catalog))).Select(a=>a.Graph.Ordinal).ToHashSet();
        var old=(GraphSelect.SelectedItem as GraphChoice)?.Ordinal;
        var choices=allChoices.Where(c=>(selected.Count==0&&AssignmentEvidenceFilter.SelectedIndex==0)||ordinals.Contains(c.Ordinal)).ToArray();
        GraphSelect.ItemsSource=choices;GraphSelect.SelectedItem=choices.FirstOrDefault(c=>c.Ordinal==old)??choices.FirstOrDefault();LoadGraph.IsEnabled=choices.Length>0;LoadAllGraphs.IsEnabled=choices.Length>0;
    }
    private void ApplyAssignmentSelection(){Cancel();var keepBulk=bulkMode;ClearRows();updating=true;try{ResetGraphChoices();}finally{updating=false;}if(keepBulk&&bulkIndex is not null){ShowBulkRows();return;}GraphStatus.Text="Find animations to see named clips for the selected model.";}
    private void AssignmentSelectionChanged(object sender,SelectionChangedEventArgs e){if(!updating&&GraphRows is not null)ApplyAssignmentSelection();}
    private async void LoadAssignments_Click(object sender,RoutedEventArgs e)=>await LoadVerifiedAssignmentsAsync();
    private void ClearAssignments_Click(object sender,RoutedEventArgs e)=>SelectAssignedModels([]);
    private static string SummarizeAssignedModels(string text){var names=text.Split("; ");return names.Length<=3?text:string.Join("; ",names.Take(3))+$"; +{names.Length-3} more";}
    private string AssignedLabel(long ordinal,string graphSha){var selected=AssignmentModels.SelectedItems.Cast<AssignmentModelChoice>().Select(a=>(a.Identity,a.Catalog)).ToHashSet();var names=FilteredAssignments.Where(a=>a.Graph.Ordinal==ordinal&&string.Equals(a.GraphSha256,graphSha,StringComparison.OrdinalIgnoreCase)).GroupBy(a=>(a.Catalog,a.SourceRig)).Select(g=>g.First() with {ObservedActive=g.Any(a=>a.ObservedActive),ArchetypeDeclared=g.Any(a=>a.ArchetypeDeclared)}).OrderByDescending(a=>selected.Contains((a.SourceRig,a.Catalog))).ThenBy(a=>a.StoredHeadContext is null).ThenBy(a=>a.CatalogId).Select(a=>a.AssignmentLabel).ToArray();return names.Length==0?"Unknown":string.Join("; ",names);}
    public async Task LoadGraphAsync(long ordinal,CancellationToken token=default)
    {
        Cancel();ClearRows();var source=snapshot;var memory=budget;
        if(source is null||memory is null)return;
        var choice=GraphChoices.SingleOrDefault(c=>c.Ordinal==ordinal);
        if(choice is null){GraphStatus.Text="Choose an available gameplay graph.";return;}
        updating=true;try{GraphSelect.SelectedItem=choice;FilterBox.Text="";}finally{updating=false;}
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);var current=generation;
        LoadGraph.IsEnabled=false;GraphStatus.Text="Reading stored gameplay clip names.";
        var work=Task.Run(()=>new GameplayAnimationGraphInspector().ReadAsync(source,ordinal,memory,own.Token),own.Token);
        activeReads.Add(work);
        try
        {
            var result=await work;
            own.Token.ThrowIfCancellationRequested();if(current!=generation||!ReferenceEquals(source,snapshot))return;
            var usage=result.Rows.Where(r=>r.ClipIdentity is not null).GroupBy(r=>r.ClipIdentity).ToDictionary(g=>g.Key!,g=>g.Count());
            var reservation=memory.Reserve(checked(4096+result.Rows.Sum(r=>1024L+2L*r.Label.StoredName.Length+2L*(r.ClipIdentity?.Key.Length??0))),"named gameplay clip rows");
            try
            {
                var assigned=AssignedLabel(ordinal,result.GraphSha256);
                rows=result.Rows.Select(r=>new Row(string.IsNullOrWhiteSpace(r.Label.StoredName)?"(unnamed graph node)":r.Label.StoredName,
                    r.Label.ClipNativeId,r.Label.GraphRowIndex,r.Label.GraphNodeId,r.DurationSeconds,r.FrameCount,r.PrimaryTrackRows,
                    r.ClipIdentity is null?0:usage[r.ClipIdentity],assigned,r.Status,r,ordinal)).ToArray();
                inspection=result;retained=reservation;rowView=CollectionViewSource.GetDefaultView(rows);GraphRows.ItemsSource=rowView;ShowRows();
            }
            catch{reservation.Dispose();throw;}
        }
        catch(OperationCanceledException){if(current==generation)GraphStatus.Text="Cancelled.";}
        catch(Exception error){if(current==generation)GraphStatus.Text=error.Message;}
        finally{activeReads.Remove(work);if(current==generation){cancellation=null;LoadGraph.IsEnabled=GraphSelect.SelectedItem is GraphChoice;LoadAssignments.IsEnabled=snapshot is not null;LoadAllGraphs.IsEnabled=allChoices.Length>0;}own.Dispose();}
    }
    private void ShowRows()
    {
        if(rowView is null)return;
        var term=FilterBox.Text.Trim();var selected=GraphRows.SelectedItem as Row;
        bool Matches(Row row)=>term.Length==0||row.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||
            row.ClipId.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)||row.Character.Contains(term,StringComparison.OrdinalIgnoreCase);
        rowView.Filter=item=>item is Row row&&Matches(row);
        GraphRows.SelectedItem=selected is not null&&Matches(selected)?selected:null;
        if(bulkMode&&bulkIndex is {} bulk)GraphStatus.Text=$"{VisibleRows.Count:N0} matching animation names. Choose a model and an animation. Some stored assignments may not support playback; the animation is checked when selected.";
        else if(inspection is {} result)GraphStatus.Text=$"{VisibleRows.Count:N0} / {rows.Length:N0} graph uses; {rows.Count(r=>r.Evidence.ClipIdentity is not null):N0} verified references to {rows.Where(r=>r.Evidence.ClipIdentity is not null).Select(r=>r.Evidence.ClipIdentity).Distinct().Count():N0} unique clips in container {result.Container.Ordinal}. Assigned catalog-source models: {SummarizeAssignedModels(AssignedLabel(result.Source.Ordinal,result.GraphSha256))}. Graph assignment is not clip playback.";
    }
    private void ClearRows(){bulkMode=false;OpenSelectedGraph.IsEnabled=false;BulkDiagnosticsExpander.Visibility=Visibility.Collapsed;BulkDiagnostics.Text="";rows=[];inspection=null;rowView=null;GraphRows.ItemsSource=null;Provenance.Text="";retained?.Dispose();retained=null;ClearAssignedActionChoices();}
    public void Cancel(){CancelAssignedAction();++generation;if(cancellation is not null){cancellation.Cancel();GraphStatus.Text="Cancelled.";}cancellation=null;LoadGraph.IsEnabled=GraphSelect.SelectedItem is GraphChoice;LoadAssignments.IsEnabled=snapshot is not null;LoadAllGraphs.IsEnabled=allChoices.Length>0;}
    private async void Load_Click(object sender,RoutedEventArgs e){if(GraphSelect.SelectedItem is GraphChoice choice)await LoadGraphAsync(choice.Ordinal);}
    private void Cancel_Click(object sender,RoutedEventArgs e)=>Cancel();
    private void GraphChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updating||GraphRows is null)return;Cancel();ClearRows();GraphStatus.Text="Load the selected gameplay graph.";
    }
    private void FilterChanged(object sender,TextChangedEventArgs e){if(!updating&&GraphRows is not null)ShowRows();}
    private void RowChanged(object sender,SelectionChangedEventArgs e)
    {
        if(Provenance is null)return;OpenSelectedGraph.IsEnabled=bulkMode&&GraphRows.SelectedItem is Row;RefreshAssignedActionChoices();if(GraphRows.SelectedItem is not Row row||GetRowGraph(row) is not {} graph){Provenance.Text="";return;}
        var label=row.Evidence.Label;Provenance.Text=$"Graph archive {graph.Source.Ordinal} (MG_DATA v{graph.FormatVersion}), node {label.GraphNodeId}, kind 2 row {label.GraphRowIndex}\nStored label byte offset {label.NameOffset}, typed 2033:{label.ClipNativeId} reference offset {label.ReferenceOffset}\nGraph SHA-256 {graph.GraphSha256}\n"+
            (row.Evidence.ClipIdentity is {} clip?$"Compatible clip locator: container {clip.Ordinal}, native ID {label.ClipNativeId}\nMember {clip.MemberPath}":row.Status)+"\nStored graph references are proven; original filename and in-game clip playback are not proven.\n"+string.Join("\n",assignments.Where(a=>a.Graph.Ordinal==graph.Source.Ordinal&&string.Equals(a.GraphSha256,graph.GraphSha256,StringComparison.OrdinalIgnoreCase)).Select(a=>$"Assigned source model ({a.EvidenceLabel}): {a.ModelLabel}, catalog archive {a.Catalog.Ordinal}, rig member {a.SourceRig.MemberPath} in archive {a.SourceRig.Ordinal}, database {a.DatabaseId} archive {a.Database.Ordinal}. Dynamic rig identity not verified."+ (a.StoredHeadContext is {} n?$"\nStored head context: {n.Mesh.MemberPath} in archive {n.Mesh.Ordinal}\n{n.LeftLabel} @{n.LeftExtent.Offset}+{n.LeftExtent.Length}\n{n.RightLabel} @{n.RightExtent.Offset}+{n.RightExtent.Length}":"")));
    }
}
