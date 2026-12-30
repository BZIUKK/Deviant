using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Deviant.Desktop;

/// <summary>Local read-only renderer. Archive records never enter the WebView as executable content.</summary>
internal sealed class FlowchartWebHost : IDisposable
{
    internal const string Origin = "https://deviant-flowchart.invalid";
    private static readonly IReadOnlyDictionary<string,string> Routes = new Dictionary<string,string>(StringComparer.Ordinal)
    {
        ["/"] = "text/html; charset=utf-8", ["/flowchart.js"] = "text/javascript; charset=utf-8",
        ["/flowchart.css"] = "text/css; charset=utf-8"
    };
    private readonly WebView2CompositionControl view = new() { DefaultBackgroundColor = System.Drawing.Color.Transparent };
    private readonly HashSet<string> nodeIds = new(StringComparer.Ordinal);private IReadOnlyDictionary<string,byte[]> thumbnails=new Dictionary<string,byte[]>(StringComparer.Ordinal);
    private bool disposed, ready;private readonly TaskCompletionSource readySignal=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? session, graphJson, appearanceJson;
    private Rect hover = Rect.Empty, selected = Rect.Empty;
    public FrameworkElement Element => view;
    public Rect GlowBounds => hover.IsEmpty ? selected : hover;
    public event Action<string?>? SelectionChanged;
    public event Action<string,string>? ChartSignal;
    public event Action<string>? Failed;
    public event Action? BoundsChanged;
    public async Task InitializeAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deviant", "FlowchartWeb");
        var env = await CoreWebView2Environment.CreateAsync(null, profile, new CoreWebView2EnvironmentOptions("--disable-background-networking"));
        token.ThrowIfCancellationRequested();
        if(disposed)return;
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = true;
        await view.EnsureCoreWebView2Async(env, options);
        token.ThrowIfCancellationRequested();
        if(disposed)return;
        var core=view.CoreWebView2;
        var settings=core.Settings;
        settings.AreHostObjectsAllowed=false; settings.AreDevToolsEnabled=false;
        settings.AreDefaultContextMenusEnabled=false; settings.AreBrowserAcceleratorKeysEnabled=false;
        settings.IsZoomControlEnabled=false; settings.IsStatusBarEnabled=false;
        settings.IsPasswordAutosaveEnabled=false; settings.IsGeneralAutofillEnabled=false;
        core.NavigationStarting += (_,e)=>e.Cancel=e.Uri!=Origin+"/";
        core.FrameNavigationStarting += (_,e)=>e.Cancel=true;
        core.NewWindowRequested += (_,e)=>e.Handled=true;
        core.DownloadStarting += (_,e)=>e.Cancel=true;
        core.PermissionRequested += (_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_,_)=>Failed?.Invoke("The graph renderer stopped. The event list remains available.");
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_,e)=>
        {
            if(!Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var uri) || uri.GetLeftPart(UriPartial.Authority)!=Origin ||
                uri.Query.Length!=0 || e.Request.Method!="GET")
            { e.Response=env.CreateWebResourceResponse(Stream.Null,403,"Denied","Content-Type: text/plain");return; }
            if(uri.AbsolutePath.StartsWith("/thumb/",StringComparison.Ordinal)&&thumbnails.TryGetValue(uri.AbsolutePath[7..],out var png))
            { e.Response=env.CreateWebResourceResponse(new MemoryStream(png,writable:false),200,"OK","Content-Type: image/png\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff"); return; }
            if(!Routes.TryGetValue(uri.AbsolutePath,out var mime))
            {e.Response=env.CreateWebResourceResponse(Stream.Null,403,"Denied","Content-Type: text/plain");return;}
            string key=uri.AbsolutePath=="/"?"index.html":uri.AbsolutePath[1..];
            var resource=typeof(FlowchartWebHost).Assembly.GetManifestResourceStream("Flowchart."+key);
            if(resource is null)
            { e.Response=env.CreateWebResourceResponse(Stream.Null,404,"Not found","Content-Type: text/plain");return; }
            e.Response=env.CreateWebResourceResponse(resource,200,"OK","Content-Type: "+mime+"\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
        };
        core.WebMessageReceived+=Receive;
        core.Navigate(Origin+"/");
        // Readiness is asynchronous. A broken bundle must not strand the native view.
        await readySignal.Task.WaitAsync(TimeSpan.FromSeconds(10),token);

    }
    private void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if(disposed||e.Source!=Origin+"/"||e.WebMessageAsJson.Length>8192)return;
        try
        {
            using var doc=JsonDocument.Parse(e.WebMessageAsJson);var j=doc.RootElement;
            if(j.ValueKind!=JsonValueKind.Object||j.GetProperty("version").GetInt32()!=1)return;
            var type=j.GetProperty("type").GetString();
            if(type=="ready")
            {
                if(ready)return;ready=true;Send(graphJson);Send(appearanceJson);readySignal.TrySetResult();return;
            }
            if(!ready||session is null||j.GetProperty("session").GetString()!=session)return;
            var id=j.GetProperty("id").GetString();
            if(type is "chartReady" or "panStart" or "panEnd" or "panCancel")
            {
                if(id is null && nodeIds.Count>0 && j.EnumerateObject().Count()==4)
                    ChartSignal?.Invoke(session,type);
                return;
            }
            if(id is not null&&!nodeIds.Contains(id))return;
            if(type=="selection"){SelectionChanged?.Invoke(id);return;}
            if(type is not ("hover" or "selectedBounds"))return;
            Rect value=Rect.Empty;
            if(id is not null)
            {
                var r=j.GetProperty("rect");
                double x=r.GetProperty("x").GetDouble(),y=r.GetProperty("y").GetDouble(),
                    w=r.GetProperty("width").GetDouble(),h=r.GetProperty("height").GetDouble();
                if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(w)||!double.IsFinite(h)||
                    Math.Abs(x)>1e7||Math.Abs(y)>1e7||w<0||h<0||w>1e5||h>1e5)return;
                value=new Rect(x,y,w,h);
                value.Intersect(new Rect(view.RenderSize));
            }
            if(type=="hover")hover=value;else selected=value;
            BoundsChanged?.Invoke();
        }
        catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        { /* Unknown or invalid bridge messages are ignored, never executed. */ }
    }

    public void SetGraph(string id, IEnumerable<string> ids, string json,IReadOnlyDictionary<string,byte[]>? images=null)
    {
        session=id;nodeIds.Clear();foreach(var node in ids)nodeIds.Add(node);thumbnails=images??new Dictionary<string,byte[]>(StringComparer.Ordinal);
        graphJson=json;hover=selected=Rect.Empty;Send(json);BoundsChanged?.Invoke();
    }
    public void ClearGraph()
    {
        string id=Guid.NewGuid().ToString("N");SetGraph(id,[],JsonSerializer.Serialize(new{version=1,type="graph",session=id,nodes=Array.Empty<object>(),edges=Array.Empty<object>()}));
    }
    public void SetAppearance(bool reduced)
    {
        string Brush(string key)
        {
            if(Application.Current.TryFindResource(key) is SolidColorBrush b)
                return $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}";
            return "";
        }
        var b=Application.Current.TryFindResource("WindowBackground") as SolidColorBrush;
        string theme=SystemParameters.HighContrast?"contrast":b is not null && b.Color.R*.2126+b.Color.G*.7152+b.Color.B*.0722<128?"dark":"light";
        var json=JsonSerializer.Serialize(new {version=1,type="appearance",theme,reducedMotion=reduced,palette=new
        {foreground=Brush("WindowForeground"),surface=Brush("SurfaceBackground"),border=Brush("ControlBorder"),accent=Brush("AccentBrush"),
            muted=Brush("ControlDisabledForeground"),focus=Brush("FocusBorder"),selection=Brush("SelectionBackground"),selectionForeground=Brush("SelectionForeground")}});
        if(json==appearanceJson)return;appearanceJson=json;Send(json);
    }
    private void Send(string? json)
    { if(ready&&!disposed&&json is not null&&view.CoreWebView2 is { } core)core.PostWebMessageAsJson(json); }
    public void Dispose()
    { if(disposed)return;disposed=true;ready=false;nodeIds.Clear();thumbnails=new Dictionary<string,byte[]>(StringComparer.Ordinal);if(view.CoreWebView2 is { } core)core.WebMessageReceived-=Receive;view.Dispose(); }
}
