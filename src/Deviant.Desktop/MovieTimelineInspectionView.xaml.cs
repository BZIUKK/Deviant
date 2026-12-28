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
    public sealed record ActionRow(int Index,string ActionClass,string Start,string End,string Duration,string Reference,string ScriptName,string PrimaryAlias,string SecondaryAlias,string PrimaryNestedKey,string SecondaryNestedKey);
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
    private static string Alias(MovieAliasResolution? resolution,ulong? key)
    {
        if(key is null||key==0)return "-";
        return resolution is {Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1}
            ? resolution.Candidates[0].StoredName : $"0x{key:X16} ({resolution?.Status.ToString()??"unavailable"})";
    }
    private static string AliasTarget(MovieAliasResolution? resolution)
    {
        if(resolution is not {Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1})return "-";
        var nested=resolution.Candidates[0].NestedKey;
        if(nested.Status==MovieAliasNestedKeyStatus.Ambiguous)return "Ambiguous";
        if(nested.Status!=MovieAliasNestedKeyStatus.Unique)return "-";
        var context=nested.Context;
        var contextLabel=context.Status switch
        {
            MovieAliasTargetContextStatus.Text when context.StoredText==""=>"empty (0)",
            MovieAliasTargetContextStatus.Text=>$"{context.StoredText} (0x{context.Identifier:X16})",
            MovieAliasTargetContextStatus.Numeric=>$"0x{context.Identifier:X16}",
            MovieAliasTargetContextStatus.Ambiguous=>"ambiguous",
            _=>"unavailable"
        };
        return $"0x{nested.Key:X16} / Context: {contextLabel}";
    }
    private void Render(MovieTimelineInspection result)
    {
        MovieStatus.Text=$"Resource {result.Source.Ordinal}: verified {result.Actions.Count:N0} actions, bytes [{result.RangeStart}, {result.RangeEnd}).";
        ActionRows.ItemsSource=result.Actions.Select(item=> new ActionRow(item.Action.Index,item.Action.NativeClass,
            F(item.Action.StoredStart),F(item.Action.StoredEnd),
            item.Action.StoredDuration is {} duration?F(duration):"— (sentinel/invalid interval)",Link(item),item.Action.StoredScriptName??"",
            Alias(item.PrimaryAlias,item.Action.StoredAliasKeys?.Primary),Alias(item.SecondaryAlias,item.Action.StoredAliasKeys?.Secondary),
            AliasTarget(item.PrimaryAlias),AliasTarget(item.SecondaryAlias))).ToArray();
        if(result.AliasEvidence is {} aliases)MovieStatus.Text+=" "+aliases.Diagnostic;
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
            var label=item.PrimaryAlias is { Status:MovieAliasResolutionStatus.Unique,Candidates.Count:1 } ? item.PrimaryAlias.Candidates[0].StoredName : a.NativeClass;
            return new TimelineRow($"{a.Index}: {label}",left,width,$"{F(a.StoredStart)} – {F(a.StoredEnd)}");
        }).ToArray();
    }
}
