using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Deviant.Desktop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    private const string Origin = "https://deviant-flowchart.invalid";
    private const string Session = "synthetic-chapter";
    private const string First = "event-a";
    private const string Second = "event-b";
    private static readonly HashSet<string> Ids = [First, Second];
    private static readonly Dictionary<string, string> Resources = new()
    {
        ["/"] = "text/html; charset=utf-8", ["/index.html"] = "text/html; charset=utf-8",
        ["/flowchart.js"] = "text/javascript; charset=utf-8", ["/flowchart.css"] = "text/css; charset=utf-8"
    };

    [STAThread]
    private static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--labels")return ProductionProjectionChecks.RunLabelPolicyChecks();
        if(args.Length==2&&args[0]=="--actual-projection")return ProductionProjectionChecks.RunAsync(args[1]).GetAwaiter().GetResult();
        if (args.Length != 1 || !Path.IsPathFullyQualified(args[0])) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int result;
            try { await RunAsync(Path.GetFullPath(args[0])); result = 0; }
            catch (Exception error) { Console.Error.WriteLine(error); result = 1; }
            app.Shutdown(result);
        };
        return app.Run();
    }

    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    private static async Task RunAsync(string profile)
    {
        var window = new Window { ShowActivated = false, ShowInTaskbar = false, Left = -16000, Top = -16000,
            WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize, Width = 1000, Height = 640 };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(245) });
        var canvas = new Grid();
        var surface = new WelcomeMotionSurface { ThemeBrush = Brushes.Black };
        var view = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        var inspector = new TextBlock { Margin = new Thickness(12), Text = "Select an event", TextWrapping = TextWrapping.Wrap };
        canvas.Children.Add(surface); canvas.Children.Add(view);
        grid.Children.Add(canvas); Grid.SetColumn(inspector, 1); grid.Children.Add(inspector);
        window.Content = grid;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var selected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hover = new TaskCompletionSource<Rect>(TaskCreationOptions.RunContinuationsAsynchronously);
        int localRequests = 0, deniedRequests = 0, rejectedMessages = 0;
        string? selectedId = null;
        string? hoveredId = null;
        Rect hoverRect = Rect.Empty;
        var clock = new WelcomeMotionClock();
        var dark = WelcomeIndexBlend.For(WelcomeIndexPhase.Ready);
        try
        {
            window.Show();
            await Task.Delay(100);
            surface.Render(clock, canvas.RenderSize, new Point(), Rect.Empty, 0, false, dark, 1);
            var environment = await CoreWebView2Environment.CreateAsync(null, profile,
                new CoreWebView2EnvironmentOptions("--disable-background-networking"));
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            await view.EnsureCoreWebView2Async(environment, options);
            var core = view.CoreWebView2;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != Origin + "/";
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                var uri = new Uri(e.Request.Uri);
                if (uri.GetLeftPart(UriPartial.Authority) != Origin || uri.Query.Length != 0 ||
                    e.Request.Method != "GET" || !Resources.TryGetValue(uri.AbsolutePath, out string? mime))
                {
                    deniedRequests++;
                    e.Response = environment.CreateWebResourceResponse(Stream.Null, 403, "Denied", "Content-Type: text/plain");
                    return;
                }
                string key = uri.AbsolutePath == "/" ? "index.html" : uri.AbsolutePath[1..];
                var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("Flowchart." + key);
                if (input is null) throw new InvalidOperationException("Missing embedded " + key);
                localRequests++;
                e.Response = environment.CreateWebResourceResponse(input, 200, "OK",
                    "Content-Type: " + mime + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
            };
            core.WebMessageReceived += (_, e) =>
            {
                if (e.Source != Origin + "/") { rejectedMessages++; return; }
                try
                {
                    if (e.WebMessageAsJson.Length > 8192) { rejectedMessages++; return; }
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    var j = doc.RootElement;
                    if (j.ValueKind != JsonValueKind.Object || !j.TryGetProperty("version", out var v) || v.GetInt32() != 1)
                    { rejectedMessages++; return; }
                    string? type = j.GetProperty("type").GetString();
                    if (type == "ready") { ready.TrySetResult(); return; }
                    if (j.GetProperty("session").GetString() != Session) { rejectedMessages++; return; }
                    string? id = j.GetProperty("id").GetString();
                    if (id is not null && !Ids.Contains(id)) { rejectedMessages++; return; }
                    if (type == "selection")
                    {
                        selectedId = id;
                        inspector.Text = id switch { First => "Opening event\n\nCondition: Has arrived\nVariable: Arrived = true\nLink: Next event",
                            Second => "Next event\n\nTranslation unavailable\nImage unavailable", _ => "Select an event" };
                        if (id is not null) selected.TrySetResult(id);
                    }
                    else if (type is "hover" or "selectedBounds")
                    {
                        var r = j.GetProperty("rect");
                        Rect bounds = Rect.Empty;
                        if (id is not null)
                        {
                            double x = r.GetProperty("x").GetDouble(), y = r.GetProperty("y").GetDouble(),
                                w = r.GetProperty("width").GetDouble(), h = r.GetProperty("height").GetDouble();
                            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h) || w < 0 || h < 0 || w > 10000 || h > 10000)
                            { rejectedMessages++; return; }
                            bounds = new Rect(x, y, w, h); // CSS px == WPF DIP at default browser zoom; production checks DPI.
                            bounds.Intersect(new Rect(canvas.RenderSize));
                        }
                        if (type == "hover") { hoveredId = id; hoverRect = bounds; }
                        if (type == "hover" && !bounds.IsEmpty) hover.TrySetResult(bounds);
                        surface.Render(clock, canvas.RenderSize, new Point(), hoverRect, .05, false, dark, 1);
                    }
                    else { rejectedMessages++; Console.WriteLine("Rejected message type " + type); }
                }
                catch (Exception error) { rejectedMessages++; Console.WriteLine("Rejected message " + error.Message); }
            };
            core.Navigate(Origin + "/");
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Check(localRequests >= 3, "embedded-only page, script and stylesheet loaded");
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new { version = 1, type = "graph", session = Session,
                nodes = new object[] {
                    new { id = First, x = 20, y = 40, label = "Opening event", localized = true, kind = "Event", imageExpected = false },
                    new { id = Second, x = 290, y = 240, label = "Unresolved title", localized = false, kind = "Outcome", variant = "checkpoint", imageExpected = true }
                }, edges = new[] { new { id = "link-a", source = First, target = Second, sourceSide = "right", targetSide = "left" } } }));
            core.PostWebMessageAsJson("{\"version\":1,\"type\":\"appearance\",\"theme\":\"dark\",\"reducedMotion\":false,\"palette\":{}}");
            await Task.Delay(1000);
            var count = await core.ExecuteScriptAsync("document.querySelectorAll('.story-card').length");
            Check(count == "2", "React Flow rendered two synthetic nodes");
            Check(await core.ExecuteScriptAsync("document.querySelectorAll('.react-flow__edge').length") == "1", "authored link rendered");
            Check(await core.ExecuteScriptAsync("document.querySelector('.unresolved')?.textContent") == "\"Translation unavailable\"", "unresolved localization is explicit");
            Check(await core.ExecuteScriptAsync("document.querySelector('.missing')?.getAttribute('aria-label')") == "\"Image unavailable\"", "unresolved image is explicit");
            Check(await core.ExecuteScriptAsync("getComputedStyle(document.body).backgroundColor") == "\"rgba(0, 0, 0, 0)\"", "transparent browser CSS");
            // Test-only synthetic DOM input; no foreground or global keyboard/mouse.
            await core.ExecuteScriptAsync("document.querySelector('[data-story-id=event-a]').click()");
            await Task.Delay(150); Console.WriteLine("SELECT diagnostic: "+selectedId+" rejected="+rejectedMessages+" selectedDOM="+await core.ExecuteScriptAsync("document.querySelectorAll(\".story-card.selected\").length"));
            Check(await selected.Task.WaitAsync(TimeSpan.FromSeconds(5)) == First && inspector.Text.Contains("Condition: Has arrived"), "selection changes native friendly inspector");
            await core.ExecuteScriptAsync("document.querySelector('.react-flow__node').dispatchEvent(new MouseEvent('mouseover',{bubbles:true}))");
            var bounds = await hover.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(hoveredId == First && bounds.Width > 0 && selectedId == First, "hover maps to native motion surface coordinates");
            await core.ExecuteScriptAsync("document.querySelector('[data-story-id=event-b]').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))");
            await Task.Delay(150);
            Check(selectedId == Second && inspector.Text.Contains("Image unavailable"), "keyboard selection reaches native inspector");
            await core.ExecuteScriptAsync("document.querySelector('[data-story-id=event-a]').click()");
            await Task.Delay(100);
            core.PostWebMessageAsJson("{\"version\":1,\"type\":\"appearance\",\"theme\":\"light\",\"reducedMotion\":true,\"palette\":{}}");
            await Task.Delay(300);
            Check(await core.ExecuteScriptAsync("document.querySelector('.flowchart.light')?.dataset.reduced") == "\"true\"", "light and reduced motion propagation");
            Check(await core.ExecuteScriptAsync("getComputedStyle(document.querySelector('.story-card')).transitionDuration") == "\"0s\"", "reduced motion disables node transition");
            await core.ExecuteScriptAsync("chrome.webview.postMessage({version:1,type:'write',id:'event-a',session:'synthetic-chapter'});chrome.webview.postMessage({version:1,type:'selection',id:'foreign',session:'synthetic-chapter'});chrome.webview.postMessage({version:1,type:'selection',id:'event-a',session:'stale'});");
            await Task.Delay(150);
            Check(rejectedMessages >= 3 && selectedId == First, "write, foreign and stale messages ignored");
            await core.ExecuteScriptAsync("window.__networkBlocked=null;fetch('https://external.invalid/never').then(()=>window.__networkBlocked=false,()=>window.__networkBlocked=true)");
            await Task.Delay(250);
            var blocked=await core.ExecuteScriptAsync("window.__networkBlocked");
            Check(blocked == "true", "external fetch blocked by policy");
            // Transparent CSS is not enough: require actual WPF composite to reveal the unchanged
            // background in a sufficiently large empty area. Offscreen capture can be unsupported.
            await Task.Delay(200);
            try
            {
                var dpi = VisualTreeHelper.GetDpi(canvas);
                int width = (int)Math.Ceiling(canvas.ActualWidth * dpi.DpiScaleX), height = (int)Math.Ceiling(canvas.ActualHeight * dpi.DpiScaleY);
                var back = new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                var composite = new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                back.Render(surface); composite.Render(canvas);
                byte[] a=new byte[width*height*4], b=new byte[a.Length];
                back.CopyPixels(a,width*4,0); composite.CopyPixels(b,width*4,0);
                int same=0, different=0;
                for(int y=20;y<height-20;y+=5)for(int x=20;x<width-20;x+=5)
                {
                    int i=(y*width+x)*4;
                    if(a[i]==b[i] && a[i+1]==b[i+1] && a[i+2]==b[i+2] && a[i+3]==b[i+3])same++;else different++;
                }
                Console.WriteLine($"PIXEL same={same} different={different} (offscreen WPF render)");
                if (same>100 && different>100) Console.WriteLine("PASS composite contains both native backdrop and web pixels");
                else Console.WriteLine("UNQUALIFIED transparent composition pixels: offscreen surface did not prove both layers.");
            }
            catch (Exception e) { Console.WriteLine("UNQUALIFIED pixel capture: "+e.Message); }
            Console.WriteLine($"Local resources {localRequests}; denied requests {deniedRequests}; rejected messages {rejectedMessages}");
        }
        finally { try { view.Dispose(); } catch (Exception e) { Console.Error.WriteLine("Dispose: "+e.Message); } window.Close(); }
    }
}
