using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Animation;

namespace Deviant.Desktop;

public partial class GameplayAnimationGraphView : UserControl
{
    public sealed record GraphChoice(long Ordinal,uint Id,string Label);
    public sealed record Row(string Name,uint ClipId,uint RowIndex,ushort NodeId,float? DurationSeconds,int? Frames,int? TrackRows,int Uses,string Character,string Status,GameplayAnimationGraphRow Evidence);
    private ArchiveSnapshot? snapshot; private AssetMemoryBudget? budget;
    private AssetMemoryBudget.Reservation? retained;
    private CancellationTokenSource? cancellation;private long generation;
    private readonly HashSet<Task> activeReads=[];
    private GameplayAnimationGraphInspection? inspection; private Row[] rows=[]; private bool updating;
    public GameplayAnimationGraphView()=>InitializeComponent();
    public IReadOnlyList<GraphChoice> GraphChoices=>GraphSelect.ItemsSource as GraphChoice[]??[];
    public IReadOnlyList<Row> VisibleRows=>GraphRows.ItemsSource as Row[]??[];
    public string Filter {get=>FilterBox.Text;set=>FilterBox.Text=value;}
    public bool IsProcessing=>cancellation is not null||activeReads.Any(t=>!t.IsCompleted);
    public async Task WaitForIdleAsync(){foreach(var task in activeReads.ToArray())try{await task;}catch(Exception){}}
    public string ActivityStatus=>GraphStatus.Text;
    public void Bind(ArchiveSnapshot? source,AssetMemoryBudget? memory=null)
    {
        Cancel();snapshot=source;budget=source is null?null:memory??new AssetMemoryBudget();ClearRows();updating=true;
        try
        {
            var choices=source?.Records.Where(r=>r.Type==GameplayAnimationGraphReader.ResourceType&&r.Validity==ResourceValidity.Valid)
                .Take(513).Select(r=>new GraphChoice(r.Ordinal,r.Id,$"Graph {r.Id} (archive {r.Ordinal})")).ToArray()??[];
            if(choices.Length>512)choices=[];
            GraphSelect.ItemsSource=choices;GraphSelect.SelectedIndex=choices.Length>0?0:-1;FilterBox.Text="";LoadGraph.IsEnabled=choices.Length>0;
            GraphStatus.Text=source is null?"Open an archive first.":choices.Length==0?"No supported graph choices.":$"{choices.Length} gameplay graphs. Choose one to read exact stored clip names.";
        }
        finally{updating=false;}
    }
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
                rows=result.Rows.Select(r=>new Row(string.IsNullOrWhiteSpace(r.Label.StoredName)?"(unnamed graph node)":r.Label.StoredName,
                    r.Label.ClipNativeId,r.Label.GraphRowIndex,r.Label.GraphNodeId,r.DurationSeconds,r.FrameCount,r.PrimaryTrackRows,
                    r.ClipIdentity is null?0:usage[r.ClipIdentity],"Unresolved",r.Status,r)).ToArray();
                inspection=result;retained=reservation;ShowRows();
            }
            catch{reservation.Dispose();throw;}
        }
        catch(OperationCanceledException){if(current==generation)GraphStatus.Text="Cancelled.";}
        catch(Exception error){if(current==generation)GraphStatus.Text=error.Message;}
        finally{activeReads.Remove(work);if(current==generation){cancellation=null;LoadGraph.IsEnabled=GraphSelect.SelectedItem is GraphChoice;}own.Dispose();}
    }
    private void ShowRows()
    {
        var term=FilterBox.Text.Trim();GraphRows.ItemsSource=rows.Where(row=>term.Length==0||row.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||
            row.ClipId.ToString(CultureInfo.InvariantCulture).Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(inspection is {} result)GraphStatus.Text=$"{VisibleRows.Count:N0} / {rows.Length:N0} graph uses; {rows.Count(r=>r.Evidence.ClipIdentity is not null):N0} verified references to {rows.Where(r=>r.Evidence.ClipIdentity is not null).Select(r=>r.Evidence.ClipIdentity).Distinct().Count():N0} unique clips in container {result.Container.Ordinal}. Character usage is unresolved.";
    }
    private void ClearRows(){rows=[];inspection=null;GraphRows.ItemsSource=null;Provenance.Text="";retained?.Dispose();retained=null;}
    public void Cancel(){++generation;if(cancellation is not null){cancellation.Cancel();GraphStatus.Text="Cancelled.";}cancellation=null;LoadGraph.IsEnabled=GraphSelect.SelectedItem is GraphChoice;}
    private async void Load_Click(object sender,RoutedEventArgs e){if(GraphSelect.SelectedItem is GraphChoice choice)await LoadGraphAsync(choice.Ordinal);}
    private void Cancel_Click(object sender,RoutedEventArgs e)=>Cancel();
    private void GraphChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updating||GraphRows is null)return;Cancel();ClearRows();GraphStatus.Text="Load the selected gameplay graph.";
    }
    private void FilterChanged(object sender,TextChangedEventArgs e){if(!updating&&GraphRows is not null)ShowRows();}
    private void RowChanged(object sender,SelectionChangedEventArgs e)
    {
        if(Provenance is null)return;if(GraphRows.SelectedItem is not Row row||inspection is not {} graph){Provenance.Text="";return;}
        var label=row.Evidence.Label;Provenance.Text=$"Graph archive {graph.Source.Ordinal}, node {label.GraphNodeId}, kind 2 row {label.GraphRowIndex}\nStored label byte offset {label.NameOffset}, typed 2033:{label.ClipNativeId} reference offset {label.ReferenceOffset}\nGraph SHA-256 {graph.GraphSha256}\n"+
            (row.Evidence.ClipIdentity is {} clip?$"Compatible clip locator: container {clip.Ordinal}, native ID {label.ClipNativeId}\nMember {clip.MemberPath}":row.Status)+"\nGraph usage is proven; original filename, owning character and active playback are not proven.";
    }
}
