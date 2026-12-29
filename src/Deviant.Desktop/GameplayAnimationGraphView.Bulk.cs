using System.Windows;
using System.Windows.Data;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;

namespace Deviant.Desktop;

public partial class GameplayAnimationGraphView
{
    private GameplayAnimationBulkIndex? bulkIndex;
    private bool bulkMode;
    public bool IsBulkMode=>bulkMode;
    public GameplayAnimationBulkIndex? CurrentBulkIndex=>bulkIndex;
    private GameplayAnimationGraphInspection? GetRowGraph(Row row)=>bulkMode&&bulkIndex is {} bulk
        ? bulk.Graphs.GetValueOrDefault(row.GraphOrdinal) : inspection;
    private async void LoadAllGraphs_Click(object sender,RoutedEventArgs e)=>await LoadAllGraphsAsync();
    private async void OpenSelectedGraph_Click(object sender,RoutedEventArgs e)=>await OpenSelectedBulkGraphAsync();
    public async Task LoadAllGraphsAsync(CancellationToken token=default)
    {
        Cancel();ClearRows();var source=snapshot;var memory=budget;
        if(source is null||memory is null)return;
        if(token.IsCancellationRequested){GraphStatus.Text="Bulk graph indexing cancelled.";return;}
        if(!assignmentsLoaded){GraphStatus.Text="Finding character and model assignments…";await LoadVerifiedAssignmentsAsync(token);if(token.IsCancellationRequested||!ReferenceEquals(source,snapshot))return;if(!assignmentsLoaded){GraphStatus.Text="Could not find character and model assignments. "+AssignmentStatus.Text;return;}}
        if(bulkIndex is not null)
        {
            try{bulkIndex.EnsureCurrent(source);ShowBulkRows();return;}
            catch(Exception error){bulkIndex.Dispose();bulkIndex=null;GraphStatus.Text=error.Message;return;}
        }
        var own=cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);var current=generation;
        LoadGraph.IsEnabled=LoadAssignments.IsEnabled=LoadAllGraphs.IsEnabled=false;
        GraphStatus.Text="Finding named gameplay animations…";
        var progress=new Progress<GameplayGraphIndexProgress>(p=>{
            if(current==generation&&!own.IsCancellationRequested)GraphStatus.Text=$"Finding gameplay animations… {p.Visited}/{p.Total} animation sets, {p.NamedRows:N0} names found.";
        });
        var work=Task.Run(()=>GameplayAnimationBulkIndex.ReadAsync(source,memory,progress,own.Token),own.Token);activeReads.Add(work);
        GameplayAnimationBulkIndex? candidate=null;
        try
        {
            candidate=await work;own.Token.ThrowIfCancellationRequested();if(current!=generation||!ReferenceEquals(source,snapshot))return;
            bulkIndex=candidate;candidate=null;ShowBulkRows();LoadAllGraphs.Content="Refresh animations";
        }
        catch(OperationCanceledException){if(current==generation)GraphStatus.Text="Bulk graph indexing cancelled.";}
        catch(Exception error){if(current==generation)GraphStatus.Text=error.Message;}
        finally
        {
            candidate?.Dispose();activeReads.Remove(work);
            if(current==generation){cancellation=null;LoadGraph.IsEnabled=GraphSelect.SelectedItem is GraphChoice;LoadAssignments.IsEnabled=snapshot is not null;LoadAllGraphs.IsEnabled=allChoices.Length>0;}
            own.Dispose();
        }
    }
    private void ShowBulkRows()
    {
        if(bulkIndex is not {} bulk||snapshot is not {} source||budget is not {} memory)return;
        try
        {
            bulk.EnsureCurrent(source);ClearRows();var allowed=GraphChoices.Select(g=>g.Ordinal).ToHashSet();
            var graphs=bulk.Graphs.Values.Where(g=>allowed.Contains(g.Source.Ordinal)).OrderBy(g=>g.Source.Ordinal).ToArray();
            var count=graphs.Sum(g=>g.Rows.Count);
            var reservation=memory.Reserve(checked(4096L+count*512L),"bulk gameplay graph UI rows");
            try
            {
                var result=new List<Row>(count);
                foreach(var graph in graphs)
                {
                    var usage=graph.Rows.Where(r=>r.ClipIdentity is not null).GroupBy(r=>r.ClipIdentity).ToDictionary(g=>g.Key!,g=>g.Count());
                    var assigned=AssignedLabel(graph.Source.Ordinal,graph.GraphSha256);
                    foreach(var r in graph.Rows)
                        result.Add(new(string.IsNullOrWhiteSpace(r.Label.StoredName)?"(unnamed graph node)":r.Label.StoredName,r.Label.ClipNativeId,
                            r.Label.GraphRowIndex,r.Label.GraphNodeId,null,null,null,r.ClipIdentity is null?0:usage[r.ClipIdentity],assigned,r.Status,r,graph.Source.Ordinal));
                }
                rows=result.ToArray();bulkMode=true;retained=reservation;rowView=CollectionViewSource.GetDefaultView(rows);GraphRows.ItemsSource=rowView;
                BulkDiagnosticsExpander.Visibility=bulk.Failures.Count==0?Visibility.Collapsed:Visibility.Visible;BulkDiagnosticsExpander.Header=$"Unavailable graphs ({bulk.Failures.Count})";BulkDiagnostics.Text=string.Join("\n",bulk.Failures.Select(f=>$"Graph {f.Id} (archive {f.Ordinal}): {f.Diagnostic}"));ShowRows();
            }
            catch{reservation.Dispose();throw;}
        }
        catch(Exception error){ClearRows();GraphStatus.Text=error.Message;}
    }
    public async Task OpenSelectedBulkGraphAsync(CancellationToken token=default)
    {
        if(!bulkMode||GraphRows.SelectedItem is not Row row||row.GraphOrdinal<0)return;
        var ordinal=row.GraphOrdinal;var label=row.Evidence.Label;var clip=row.Evidence.ClipIdentity;
        await LoadGraphAsync(ordinal,token);
        if(inspection is not {} graph||graph.Source.Ordinal!=ordinal)return;
        // An indexed row is not a numeric-ID-only selector. Preserve exact row and exact member.
        GraphRows.SelectedItem=rows.SingleOrDefault(r=>r.Evidence.Label==label&&r.Evidence.ClipIdentity==clip);
    }
}
