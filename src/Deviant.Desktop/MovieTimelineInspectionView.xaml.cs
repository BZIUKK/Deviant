using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;

public partial class MovieTimelineInspectionView : UserControl
{
    public sealed record ActionRow(int Index,string ActionClass,string Start,string End,string Duration,string Reference);
    public sealed record TimelineRow(string Label,double Left,double Width,string Range);
    private ArchiveSnapshot? snapshot;
    private CancellationTokenSource? cancellation;
    private long generation;
    public MovieTimelineInspectionView()=>InitializeComponent();
    public void Bind(ArchiveSnapshot? source)
    {
        if(ReferenceEquals(snapshot,source))return;
        Cancel();snapshot=source;Clear();
        OrdinalBox.Text=StartBox.Text=EndBox.Text="";
        InspectButton.IsEnabled=source is not null;
        MovieStatus.Text=source is null?"Open an archive first.":"Explicit range only. No automatic archive scanning.";
    }
    private void Clear(){ActionRows.ItemsSource=TimelineRows.ItemsSource=null;TimelineStatus.Text="";}
    public void Cancel()
    {
        ++generation;
        if(cancellation is not null){cancellation.Cancel();MovieStatus.Text="Cancelled.";}
        cancellation=null;InspectButton.IsEnabled=snapshot is not null;
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>Cancel();
    private async void Inspect_Click(object sender,RoutedEventArgs e)
    {
        Cancel();Clear();var source=snapshot;if(source is null)return;
        if(!Try(OrdinalBox.Text,out var ordinal)||!Try(StartBox.Text,out var from)||!Try(EndBox.Text,out var to)||to<=from)
        {MovieStatus.Text="Enter nonnegative decimal ordinal and start/end offsets; end must follow start.";return;}
        var own=cancellation=new CancellationTokenSource();var current=generation;
        InspectButton.IsEnabled=false;MovieStatus.Text="Reading explicit movie range.";
        try
        {
            var result=await Task.Run(()=>new MovieTimelineInspector().ReadAsync(source,
                new ResourceIdentity(source.IndexContentId,ordinal),from,to,own.Token),own.Token);
            if(current!=generation||own.IsCancellationRequested||!ReferenceEquals(snapshot,source))return;
            Render(result);
        }
        catch(OperationCanceledException){if(current==generation)MovieStatus.Text="Cancelled.";}
        catch(Exception error){if(current==generation)MovieStatus.Text=error.Message;}
        finally
        {
            if(current==generation){cancellation=null;InspectButton.IsEnabled=snapshot is not null;}
            own.Dispose();
        }
    }
    private static bool Try(string text,out long value)=>long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out value);
    private static string F(float value)=>value.ToString("G9",CultureInfo.InvariantCulture);
    private static string Link(MovieTimelineLinkedAction linked)
    {
        if(linked.Action.AnimationReference is not {} reference)return "—";
        var prefix=$"{reference.Type}:{reference.Id}";
        return linked.AnimationResolution is {Status:ReferenceStatus.Unique,Candidates.Count:1} resolution ?
            $"{prefix} → archive ordinal {resolution.Candidates[0].Ordinal}" :
            $"{prefix} → {linked.AnimationResolution?.Status.ToString()??"Unresolved"}";
    }
    private void Render(MovieTimelineInspection result)
    {
        MovieStatus.Text=$"Resource {result.Source.Ordinal}: verified {result.Actions.Count:N0} actions, bytes [{result.RangeStart}, {result.RangeEnd}).";
        ActionRows.ItemsSource=result.Actions.Select(item=> new ActionRow(item.Action.Index,item.Action.NativeClass,
            F(item.Action.StoredStart),F(item.Action.StoredEnd),
            item.Action.StoredDuration is {} duration?F(duration):"— (sentinel/invalid interval)",Link(item))).ToArray();
        var finite=result.Actions.Where(a=>a.Action.StoredDuration.HasValue).ToArray();
        if(finite.Length==0){TimelineStatus.Text="No qualified finite intervals to plot.";return;}
        var min=finite.Min(a=>a.Action.StoredStart);
        var max=finite.Max(a=>a.Action.StoredEnd);
        var span=(double)max-min;
        TimelineStatus.Text=$"Raw-unit timeline {F(min)} – {F(max)}; {result.Actions.Count-finite.Length:N0} non-interval actions omitted.";
        TimelineRows.ItemsSource=finite.Select(item=>
        {
            var a=item.Action;
            var left=span>0?320*((double)a.StoredStart-min)/span:0;
            var width=span>0?320*(double)a.StoredDuration!.Value/span:0;
            width=Math.Clamp(width,1,320);
            left=Math.Clamp(left,0,320-width);
            return new TimelineRow($"{a.Index}: {a.NativeClass}",left,width,$"{F(a.StoredStart)} – {F(a.StoredEnd)}");
        }).ToArray();
    }
}
