using System.IO;
using System.Security.Cryptography;
using Deviant.Formats.Textures;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Localization.Model;
using Deviant.Formats.Narrative;

namespace Deviant.Desktop;

/// <summary>One task-focused read-only flowchart workspace with a native accessible fallback.</summary>
public partial class FlowchartView : UserControl, IDisposable
{
    private sealed record ChapterChoice(string Name, ResourceRecord Record)
    { public string Label=>"Chapter "+Name["MENU_FLOWCHART_".Length..^4]; }
    private sealed record ChartChoice(FlowchartMenuDocument Document)
    { public string Label=>Document.Character is { } c ? c : $"Chart {Document.ChartIndex + 1}"; }
    private sealed record NodeChoice(FlowchartMenuNode Node, string Label);
    private ArchiveSnapshot? snapshot;
    private Func<LocalizationSession?>? localization;
    private IReadOnlyList<ChapterChoice> chapters=[];
    private FlowchartWebHost? web;
    private CancellationTokenSource? operation;
    private bool initialized, syncing, disposed,reducedAppearance;
    private Dictionary<string,string> labels=new(StringComparer.Ordinal);
    private FlowchartMenuDocument? chart;private byte[]? selectedMenuBytes;private Dictionary<string,string> imageHashes=new(StringComparer.Ordinal);private Dictionary<string,byte[]> imageBytes=new(StringComparer.Ordinal);
    private string? selectedNode;
    private long generation;
    public WorkspaceActivityProgress ActivityProgress { get;private set; }=new(false,"");
    public event EventHandler? ActivityProgressChanged;
    internal WelcomeMotionSurface MotionSurface=>Backdrop;
    internal Rect GlowBounds=>web?.GlowBounds??Rect.Empty;
    internal void ApplyAppearance(bool reduced){reducedAppearance=reduced;web?.SetAppearance(reduced);}

    public FlowchartView()=>InitializeComponent();

    internal void PrepareSource(ArchiveSnapshot source)
    {
        if(ReferenceEquals(snapshot,source))return;
        CancelActivity();snapshot=source;initialized=false;chapters=[];chart=null;selectedMenuBytes=null;imageHashes.Clear();imageBytes.Clear();labels.Clear();selectedNode=null;
        syncing=true;try{ChapterPicker.ItemsSource=null;ChartPicker.ItemsSource=null;FallbackList.ItemsSource=null;}finally{syncing=false;}
        web?.ClearGraph();ShowInspector(null);Status.Text="Select a chapter.";
    }
    internal async Task LoadAsync(ArchiveSnapshot source,Func<LocalizationSession?> lookup,CancellationToken token)
    {
        if(disposed)return;localization=lookup;PrepareSource(source);UpdateLanguages();
        if(ReferenceEquals(snapshot,source)&&initialized){if(IsVisible&&web is null&&chart is not null)await InitializeWebAsync(token);return;}
        CancelActivity();snapshot=source;UpdateLanguages();initialized=false;chapters=[];chart=null;selectedMenuBytes=null;imageHashes.Clear();imageBytes.Clear();labels.Clear();selectedNode=null;
        syncing=true;try{ChapterPicker.ItemsSource=null;ChartPicker.ItemsSource=null;FallbackList.ItemsSource=null;}finally{syncing=false;}
        web?.ClearGraph(); ShowInspector(null);
        await RunAsync("Finding chapter flowcharts",async ct=>
        {
            var candidates=source.Records.Where(r=>r.Type==18002&&r.Validity==ResourceValidity.Valid).ToArray();
            if(candidates.Length>4096)throw new InvalidOperationException("Too many UI menu candidates for the bounded discovery pass.");
            var resolver=new ArchiveResourceResolver(source);var found=new List<ChapterChoice>();
            foreach(var row in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if(row.StoredSize<32||row.StoredSize>8*1024*1024)continue;
                var prefix=await resolver.ReadAsync(new(source.IndexContentId,row.Ordinal),0,(int)Math.Min(row.StoredSize,4096),ct);
                if(FlowchartMenuReader.TryReadMenuName(prefix,row.StoredSize,out var menu)&&menu is not null)
                    found.Add(new(menu,row));
            }
            ct.ThrowIfCancellationRequested();
            chapters=found.OrderBy(c=>c.Name,StringComparer.Ordinal).ToArray();
            syncing=true;try{ChapterPicker.ItemsSource=chapters;ChapterPicker.SelectedItem=null;}finally{syncing=false;}
            initialized=true;Status.Text=chapters.Count==0?"No supported authored flowchart menus found.":$"{chapters.Count} chapter menus found. Select a chapter.";
        },token);
        if(IsVisible&&!disposed&&web is null&&chart is not null)
            await InitializeWebAsync(token);
    }

    private async Task InitializeWebAsync(CancellationToken token)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))
        {Status.Text+=" Graph rendering needs Windows 10 build 19041 or later; the event list is available.";return;}
        try
        {
            if(string.IsNullOrEmpty(Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()))
                throw new InvalidOperationException("WebView2 Runtime is unavailable.");
            var host=new FlowchartWebHost();web=host;
            host.SelectionChanged+=id=>ShowInspector(id);
            host.Failed+=Fallback;
            GraphCanvas.Children.Add(host.Element);
            host.SetAppearance(reducedAppearance||!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast);
            if(chart is not null)PublishChart();
            await host.InitializeAsync(token);
            if(ReferenceEquals(web,host))FallbackList.Visibility=Visibility.Collapsed;
        }
        catch(OperationCanceledException){Fallback("Graph rendering paused; the event list remains available.");}
        catch(Exception ex){System.Diagnostics.Trace.TraceWarning(ex.Message);Fallback("Graph renderer unavailable. The event list remains available.");}
    }

    private void Fallback(string message)
    {
        if(web is { } host){web=null;GraphCanvas.Children.Remove(host.Element);try{host.Dispose();}catch(Exception ex){System.Diagnostics.Trace.TraceWarning(ex.Message);}}
        FallbackList.Visibility=Visibility.Visible;Status.Text=message;
    }

    private async void ChapterChanged(object sender,SelectionChangedEventArgs e)
    {
        if(syncing||snapshot is not { } source||ChapterPicker.SelectedItem is not ChapterChoice choice)return;
        CancelActivity();labels.Clear();chart=null;selectedMenuBytes=null;imageHashes.Clear();imageBytes.Clear();selectedNode=null;web?.ClearGraph();
        syncing=true;try{ChartPicker.ItemsSource=null;FallbackList.ItemsSource=null;}finally{syncing=false;}
        ShowInspector(null);
        await RunAsync("Reading chapter flowchart",async ct=>
        {
            var bytes=await new ArchiveResourceResolver(source).ReadAsync(new(source.IndexContentId,choice.Record.Ordinal),0,checked((int)choice.Record.StoredSize),ct);
            var documents=await Task.Run(()=>new FlowchartMenuReader().ReadAll(bytes,token:ct),ct);
            ct.ThrowIfCancellationRequested();
            var choices=documents.Select(d=>new ChartChoice(d)).ToArray();
            syncing=true;try{ChartPicker.ItemsSource=choices;ChartPicker.SelectedIndex=0;}finally{syncing=false;}
            selectedMenuBytes=bytes;chart=choices[0].Document;PublishChart();UpdateLanguages();await DecodeCurrentImagesAsync(ct);
            if(LanguagePicker.SelectedItem is string language)await ResolveCurrentLabelsAsync(language,ct);
        });
        if(IsVisible&&!disposed&&web is null&&chart is not null)await RunAsync("Opening flowchart renderer",InitializeWebAsync);
    }
    private async void ChartChanged(object sender,SelectionChangedEventArgs e)
    {
        if(syncing||ChartPicker.SelectedItem is not ChartChoice choice)return;
        CancelActivity();chart=choice.Document;labels.Clear();imageHashes.Clear();imageBytes.Clear();selectedNode=null;PublishChart();await RunAsync("Reading checkpoint images",DecodeCurrentImagesAsync);
    }

    private void PublishChart()
    {
        if(chart is not { } current)return;
        var positioned=current.Nodes.Where(n=>n.HasAuthoredPosition).ToArray();
        var projection=FlowchartProjection.Build(current,labels,imageHashes,selectedNode);
        web?.SetGraph(projection.Session,projection.NodeIds,projection.Json,imageBytes);
        syncing=true;
        try{var items=positioned.Select(n=>new NodeChoice(n,NodeLabel(n))).ToArray();FallbackList.ItemsSource=items;FallbackList.SelectedItem=items.SingleOrDefault(n=>n.Node.Id==selectedNode);}
        finally{syncing=false;}
        Status.Text=$"{positioned.Length:N0} positioned events, {current.Nodes.Count-positioned.Length:N0} nested choices, {current.Links.Count:N0} authored links. Read only.";
        ShowInspector(selectedNode);
    }
    private string NodeLabel(FlowchartMenuNode node)=>FlowchartProjection.Label(node,labels);
    private static string Friendly(string name)=>FlowchartProjection.Friendly(name);
    private async Task DecodeCurrentImagesAsync(CancellationToken token)
    {
        if(chart is not { } current||selectedMenuBytes is not { } bytes)return;
        var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
        var payloads=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        var candidates=current.Nodes.Where(n=>n.ThumbnailStatus==FlowchartThumbnailStatus.Exact&&n.ThumbnailBinding is not null&&n.HasAuthoredPosition).Take(8).ToArray();
        foreach(var node in candidates)
        {
            token.ThrowIfCancellationRequested();
            var binding=node.ThumbnailBinding!;
            try
            {
                var preview=await Task.Run(()=>new FlowchartThumbnailDecoder().Decode(bytes,current.InputSha256,current.GfxOffset,
                    current.GfxLength,current.GfxDescriptorValue,binding.CharacterId,binding.ClassName,token:token),token);
                var png=FlowchartProjection.EncodePng(preview);
                string hash=Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
                hashes[node.Id]=hash;payloads.TryAdd(hash,png);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception error) when(error is InvalidDataException or TextureFormatException or ArgumentException or IOException or NotSupportedException)
            {System.Diagnostics.Trace.TraceWarning("Unsupported checkpoint preview: "+error.Message);}
        }
        token.ThrowIfCancellationRequested();if(!ReferenceEquals(chart,current))return;
        imageHashes=hashes;imageBytes=payloads;PublishChart();
    }
    private void FallbackSelection(object sender,SelectionChangedEventArgs e)
    {if(!syncing)ShowInspector((FallbackList.SelectedItem as NodeChoice)?.Node.Id);}

    private void ShowInspector(string? id)
    {
        selectedNode=id;Inspector.Children.Clear();
        if(chart is not { } current||id is null||current.Nodes.SingleOrDefault(n=>n.Id==id) is not { } node)
        {Inspector.Children.Add(new TextBlock{Text="Select an event to inspect it.",TextWrapping=TextWrapping.Wrap});return;}
        Title(NodeLabel(node));
        Field("Event type",Friendly(node.Type));Field("Game text key",node.LocalizationKey);
        Field("Variable",node.Variable);
        if(node.ThumbnailBinding is { } image)
            Field("Image binding",$"{image.ClassName} • local symbol {image.CharacterId}; "+(imageHashes.ContainsKey(id)?"Preview decoded":"Preview unavailable"));
        else if(node.ThumbnailStatus!=FlowchartThumbnailStatus.NotApplicable)Field("Image","Unavailable: "+node.ThumbnailStatus);
        var children=current.Nodes.Where(n=>n.Parent==id&&!n.HasAuthoredPosition).ToArray();
        if(children.Length>0)
        {
            Title("Choices");
            foreach(var child in children){Field(NodeLabel(child),child.Variable??child.LocalizationKey??Friendly(child.Type));}
        }
        var links=current.Links.Where(l=>l.Origin==id||l.Target==id||children.Any(c=>c.Id==l.Origin||c.Id==l.Target)).ToArray();
        if(links.Length>0)
        {
            Title("Connections");
            foreach(var link in links)
            {
                var isOut=link.Origin==id||children.Any(c=>c.Id==link.Origin);
                var other=current.Nodes.SingleOrDefault(n=>n.Id==(isOut?link.Target:link.Origin));
                Field(isOut?"Leads to":"From",other is null?"Unresolved event":NodeLabel(other));
                foreach(var field in link.Authored.Attributes.Where(p=>p.Key.Contains("condition",StringComparison.OrdinalIgnoreCase)))
                    Field(Friendly(field.Key),field.Value);
            }
        }
        var details=new StackPanel();
        Add(details,"Event ID",node.Id);Add(details,"Position",node.HasAuthoredPosition?$"{node.X}, {node.Y}, {node.Z}":"Nested choice");
        Add(details,"Menu",current.MenuName);Add(details,"Character",current.Character);
        int remaining=200;
        AddTree(details,node.Authored,"",ref remaining);foreach(var link in links)AddTree(details,link.Authored,"Connection / ",ref remaining);
        Inspector.Children.Add(new Expander{Header="Source details",Content=details,Margin=new Thickness(0,12,0,0),IsExpanded=false});
        void Title(string text)=>Inspector.Children.Add(new TextBlock{Text=text,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,4),TextWrapping=TextWrapping.Wrap});
        void Field(string key,string? value)=>Add(Inspector,key,value);
        static void Add(Panel target,string key,string? value)
        {
            if(string.IsNullOrEmpty(value))return;
            target.Children.Add(new TextBlock{Text=key+":",FontWeight=FontWeights.Medium,Margin=new Thickness(0,4,0,0),TextWrapping=TextWrapping.Wrap});
            target.Children.Add(new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
        }
        static void AddTree(Panel target,FlowchartXmlElement item,string prefix,ref int remaining)
        {
            if(remaining<=0)return;
            foreach(var field in item.Attributes){if(remaining--<=0)return;Add(target,prefix+Friendly(field.Key),field.Value);}
            if(!string.IsNullOrWhiteSpace(item.Text)&&remaining-->0)Add(target,prefix+"Text",item.Text);
            foreach(var child in item.Children){if(remaining<=0)return;AddTree(target,child,prefix+Friendly(child.Name)+" / ",ref remaining);}
        }
    }

    private void UpdateLanguages()
    {
        var available=localization?.Invoke();
        var languages=available is not null && ReferenceEquals(available.Snapshot,snapshot)?available.Languages:[];
        string? selected=LanguagePicker.SelectedItem as string;
        LanguagePicker.ItemsSource=languages;
        LanguagePicker.SelectedItem=selected is not null&&languages.Contains(selected)?selected:
            languages.SingleOrDefault(l=>l.Equals("English",StringComparison.OrdinalIgnoreCase));
        if(languages.Count==1)LanguagePicker.SelectedIndex=0;
        ResolveLabelsButton.IsEnabled=true;
    }
    private async void ResolveLabels(object sender,RoutedEventArgs e)
    {
        UpdateLanguages();
        if(LanguagePicker.SelectedItem is not string language){Status.Text="Open the Strings workspace and choose an available language, then resolve game text.";return;}
        await RunAsync("Resolving exact game text",ct=>ResolveCurrentLabelsAsync(language,ct));
    }
    private async Task ResolveCurrentLabelsAsync(string language,CancellationToken token)
    {
        if(chart is not { } current||localization?.Invoke() is not { } lookup||!ReferenceEquals(lookup.Snapshot,snapshot))return;
        var matches=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(string key in current.Nodes.Select(n=>n.LocalizationKey).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var page=await lookup.QueryAsync(new(Language:language,Kind:LocalizationRecordKind.Text,ExactKey:key,Limit:128),token);
            var text=FlowchartProjection.ResolveExactLabel(key,language,page.Total,page.Records.Select(r=>
                (r.Key,r.Language,r.Text,r.Status==LocalizationRecordStatus.Complete)));
            if(text is not null)matches[key]=text;
        }
        token.ThrowIfCancellationRequested();if(!ReferenceEquals(chart,current))return;
        labels=matches;PublishChart();
    }
    private async Task RunAsync(string stage,Func<CancellationToken,Task> action,CancellationToken token=default)
    {
        CancelActivity();var current=++generation;var cts=CancellationTokenSource.CreateLinkedTokenSource(token);operation=cts;
        ActivityProgress=new(true,stage);ActivityProgressChanged?.Invoke(this,EventArgs.Empty);
        Status.Text=stage+"…";
        try{await action(cts.Token);}
        catch(OperationCanceledException){if(current==generation)Status.Text="Cancelled.";}
        catch(Exception error){if(current==generation)Status.Text="Flowchart unavailable: "+error.Message;System.Diagnostics.Trace.TraceWarning(error.Message);}
        finally{if(current==generation){operation=null;ActivityProgress=new(false,"");ActivityProgressChanged?.Invoke(this,EventArgs.Empty);}cts.Dispose();}
    }
    public void CancelActivity(){operation?.Cancel();operation=null;}
    public void Dispose(){if(disposed)return;disposed=true;CancelActivity();selectedMenuBytes=null;imageBytes.Clear();imageHashes.Clear();if(web is { } host){web=null;GraphCanvas.Children.Remove(host.Element);host.Dispose();}}
}
