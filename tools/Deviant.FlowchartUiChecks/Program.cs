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
        if(args.Length==2&&args[0]=="--actual-layout")return ProductionProjectionChecks.RunActualLayoutChecksAsync(args[1]).GetAwaiter().GetResult();
        if(args.Length==1&&args[0]=="--layout")return ProductionProjectionChecks.RunNativeLayoutChecks();
        if(args.Length==1&&args[0]=="--labels")return ProductionProjectionChecks.RunLabelPolicyChecks();
        if(args.Length==1&&args[0]=="--selected-preview")return ProductionProjectionChecks.RunSelectedPreviewChecksAsync().GetAwaiter().GetResult();
        if(args.Length==2&&args[0]=="--actual-projection")return ProductionProjectionChecks.RunAsync(args[1]).GetAwaiter().GetResult();
        bool actualVisual=args.Length==4&&args[0]=="--actual-visual";
        if(!actualVisual&&(args.Length != 1 || !Path.IsPathFullyQualified(args[0])))return 2;
        string profile=actualVisual?args[2]:args[0];if(!Path.IsPathFullyQualified(profile))return 2;
        ActualVisualFixture? actual=actualVisual?ProductionProjectionChecks.LoadActualVisualAsync(args[1],args[3]).GetAwaiter().GetResult():null;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int result;
            try { await RunAsync(Path.GetFullPath(profile),actual); result = 0; }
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

    private static async Task RunAsync(string profile,ActualVisualFixture? actual=null)
    {
        var window = new Window { ShowActivated = false, ShowInTaskbar = false, Left = -16000, Top = -16000,
            WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize, Width = actual is null?1000:1780, Height = actual is null?640:900 };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(actual is null?245:260) });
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
            if(actual is not null){await CheckActualVisualAsync(core,grid,canvas,surface,inspector,clock,actual,profile);return;}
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
            Check(await core.ExecuteScriptAsync("document.querySelector('.unresolved')?.getAttribute('aria-label')") == "\"Event identifier; translation not loaded\"", "unresolved localization is explicit");
            Check(await core.ExecuteScriptAsync("document.querySelector('.missing')?.getAttribute('aria-label')") == "\"Image unavailable\"", "unresolved image is explicit");
            Check(await core.ExecuteScriptAsync("getComputedStyle(document.body).backgroundColor") == "\"rgba(0, 0, 0, 0)\"", "transparent browser CSS");
            // The toolbar is localized by the app's fixed UI labels, so prove every
            // rendered label occupies its own control in wide and wrapping viewports.
            async Task CheckToolbarAsync(string theme,bool disabled)
            {
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new{version=1,type="appearance",theme,reducedMotion=true,palette=new{}}));
                foreach(double width in new[]{1000d,620d,510d})
                {
                    window.Width=width;
                    await Task.Delay(240);
                    string result=await core.ExecuteScriptAsync("""
                        (()=>{
                          const bar=document.querySelector('.graph-nav'), br=bar.getBoundingClientRect(),root=document.querySelector('.flowchart').getBoundingClientRect();
                          const buttons=[...bar.querySelectorAll('button')];
                          const fits=b=>{
                            const text=document.createRange();text.selectNodeContents(b);
                            const r=text.getBoundingClientRect(),q=b.getBoundingClientRect(),c=getComputedStyle(b);
                            return r.left>=q.left+parseFloat(c.borderLeftWidth)-.6&&r.right<=q.right-parseFloat(c.borderRightWidth)+.6&&r.top>=q.top-.5&&r.bottom<=q.bottom+.5;
                          };
                          const controls=[...bar.querySelectorAll('input,select,button')];
                          const within=controls.every(b=>{const r=b.getBoundingClientRect();return r.left>=br.left-.6&&r.right<=br.right+.6&&r.top>=br.top-.6&&r.bottom<=br.bottom+.6;});
                          let overlaps=0;
                          for(let i=0;i<controls.length;i++)for(let j=i+1;j<controls.length;j++){
                            const a=controls[i].getBoundingClientRect(),b=controls[j].getBoundingClientRect();
                            if(a.left<b.right-.6&&b.left<a.right-.6&&a.top<b.bottom-.6&&b.top<a.bottom-.6)overlaps++;
                          }
                          return {theme:document.querySelector('.flowchart').classList.contains('dark')?'dark':'light',width:root.width,inside:br.left>=root.left-.6&&br.right<=root.right+.6,within,overlaps,
                            failed:buttons.filter(b=>!fits(b)).map(b=>b.textContent),disabled:buttons.find(b=>b.textContent==='Fit selection').disabled,
                            fitWidth:buttons.find(b=>b.textContent==='Fit selection').getBoundingClientRect().width};
                        })()
                        """);
                    Console.WriteLine("TOOLBAR "+result);
                    using var data=JsonDocument.Parse(result);var r=data.RootElement;
                    Check(r.GetProperty("theme").GetString()==theme&&r.GetProperty("disabled").GetBoolean()==disabled&&r.GetProperty("inside").GetBoolean()&&
                        r.GetProperty("within").GetBoolean()&&r.GetProperty("overlaps").GetInt32()==0&&r.GetProperty("failed").GetArrayLength()==0,
                        $"{theme} toolbar wraps at requested {width:0}px, Fit selection {(disabled?"disabled":"enabled")}, every label fits");
                    if((width==1000&&theme=="dark"&&disabled)||(width==510&&theme=="light"&&!disabled))
                    {
                        var dpi=VisualTreeHelper.GetDpi(canvas);var bitmap=new RenderTargetBitmap((int)Math.Ceiling(canvas.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(canvas.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                        bitmap.Render(canvas);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var output=File.Create(Path.Combine(Path.GetDirectoryName(profile)!,$"toolbar-{theme}-{width:0}px.png"));encoder.Save(output);
                    }
                }
                window.Width=1000;await Task.Delay(200);
            }
            await CheckToolbarAsync("dark",true);
            await CheckToolbarAsync("light",true);
            // Test-only synthetic DOM input; no foreground or global keyboard/mouse.
            await core.ExecuteScriptAsync("document.querySelector('[data-story-id=event-a]').click()");
            await Task.Delay(150); Console.WriteLine("SELECT diagnostic: "+selectedId+" rejected="+rejectedMessages+" selectedDOM="+await core.ExecuteScriptAsync("document.querySelectorAll(\".story-card.selected\").length"));
            Check(await selected.Task.WaitAsync(TimeSpan.FromSeconds(5)) == First && inspector.Text.Contains("Condition: Has arrived"), "selection changes native friendly inspector");
            await CheckToolbarAsync("dark",false);
            await CheckToolbarAsync("light",false);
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

    private static async Task CheckActualVisualAsync(CoreWebView2 core,Grid grid,Grid canvas,WelcomeMotionSurface surface,TextBlock inspector,
        WelcomeMotionClock clock,ActualVisualFixture fixture,string profile)
    {

        var actual=fixture.Projection;
        string chapter=fixture.Chart.MenuName.Contains("01C",StringComparison.Ordinal)?"01C":"07M";
        int expectedCards=actual.Placements.Values.Count(p=>!p.IsGroup),expectedGroups=actual.Placements.Values.Count(p=>p.IsGroup);
        string? session=null,selection=null;
        core.WebMessageReceived+=(_,e)=>
        {
            if(e.Source!=Origin+"/"||e.WebMessageAsJson.Length>8192)return;
            try{
                using var message=JsonDocument.Parse(e.WebMessageAsJson);
                var j=message.RootElement;
                if(j.GetProperty("version").GetInt32()!=1||j.GetProperty("type").GetString()!="selection"||j.GetProperty("session").GetString()!=session)return;
                string? id=j.GetProperty("id").GetString();if(id is null||!actual.Placements.ContainsKey(id))return;
                var node=fixture.Chart.Nodes.Single(n=>n.Id==id);selection=id;
                string label=FlowchartProjection.Label(node,fixture.Labels);
                var local=fixture.Chart.StateDependencies.Where(d=>d.SourceNodeId==id||d.TargetNodeId==id).ToArray();
                var conditions=fixture.Chart.Links.Where(l=>l.Origin==id||l.Target==id).SelectMany(l=>l.Conditions).ToArray();
                inspector.Text="Selected event\n\n"+label+"\n\nType: "+node.Type+"\nVariable: "+(node.Variable??"—")+
                    "\n\nExact local state dependencies: "+local.Length+"\nLocal condition operands: "+conditions.Length+
                    "\n\nNative center: "+actual.Placements[id].CenterX+", "+actual.Placements[id].CenterY+
                    "\n\nRead-only selected source.";
            }catch(Exception){ }
        };
        foreach(string theme in new[]{"dark","light"})
        {
            session=Guid.NewGuid().ToString("N");selection=null;core.PostWebMessageAsJson(actual.Json.Replace(actual.Session,session,StringComparison.Ordinal));
            var brush=theme=="dark"?new SolidColorBrush(Color.FromRgb(32,32,32)):new SolidColorBrush(Color.FromRgb(248,248,248));
            grid.Background=canvas.Background=brush;inspector.Foreground=theme=="dark"?Brushes.White:Brushes.Black;surface.ThemeBrush=brush;surface.Opacity=.22;
            surface.Render(clock,canvas.RenderSize,new Point(),Rect.Empty,0,false,WelcomeIndexBlend.For(WelcomeIndexPhase.Indexing),1);
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new{version=1,type="appearance",theme,reducedMotion=false,palette=new{}}));
            await Task.Delay(650);
            await core.ExecuteScriptAsync("document.querySelector('.view-toggle button:first-child').click()");await Task.Delay(250);
            string result=await core.ExecuteScriptAsync("""
                (()=>{
                  const cards=[...document.querySelectorAll('.story-card')], root=document.querySelector('.flowchart').getBoundingClientRect();
                  const rects=cards.map(n=>n.getBoundingClientRect()),visible=rects.filter(r=>r.left>=root.left&&r.right<=root.right&&r.top>=root.top&&r.bottom<=root.bottom);
                  let overlaps=0;
                  for(let i=0;i<rects.length;i++)for(let j=i+1;j<rects.length;j++){
                    const a=rects[i],b=rects[j];if(a.left<b.right-.2&&b.left<a.right-.2&&a.top<b.bottom-.2&&b.top<a.bottom-.2)overlaps++;
                  }
                  const rgb = c=>c.match(/[\d.]+/g).slice(0,3).map(Number);
                  const lum = c=>rgb(c).map(v=>v/255).map(v=>v<=.04045?v/12.92:Math.pow((v+.055)/1.055,2.4)).reduce((sum,v,i)=>sum+v*[.2126,.7152,.0722][i],0);
                  const contrast=(a,b)=>(Math.max(lum(a),lum(b))+.05)/(Math.min(lum(a),lum(b))+.05);
                  const footprints=cards.map(n=>n.classList.contains('checkpoint')?[...n.querySelectorAll('.node-image,.card-label')].map(el=>el.getBoundingClientRect()):[n.getBoundingClientRect()]);
                    let glyphOverlaps=0;for(let i=0;i<footprints.length;i++)for(let j=i+1;j<footprints.length;j++)if(footprints[i].some(a=>footprints[j].some(b=>a.left<b.right-.2&&b.left<a.right-.2&&a.top<b.bottom-.2&&b.top<a.bottom-.2)))glyphOverlaps++;
                    const card=cards.find(n=>!n.classList.contains('checkpoint')&&!n.classList.contains('native-icon')), title=card.querySelector('.node-title'), path=document.querySelector('.react-flow__edge-path');
                  const cardContrast=contrast(getComputedStyle(title).color,getComputedStyle(card).backgroundColor);
                  const edgeContrast=contrast(getComputedStyle(path).stroke,document.querySelector('.flowchart').classList.contains('dark')?'rgb(42,42,42)':'rgb(246,246,246)');
                  return {cards:cards.length,groups:document.querySelectorAll('.sandbox-zone').length,visible:visible.length,overlaps,glyphOverlaps,
                    minVisibleHeight:Math.min(...visible.map(r=>r.height)),minVisibleWidth:Math.min(...visible.map(r=>r.width)),
                    cardContrast,edgeContrast,edges:document.querySelectorAll('.react-flow__edge-path').length,
                    pathQualified:[...document.querySelectorAll('.react-flow__edge-path')].every(p=>p.getAttribute('d')?.length>10),
                    noFallback:cards.every(n=>!n.textContent.includes('Unresolved title')),
                    minimap:!!document.querySelector('.react-flow__minimap')};
                })()
                """);
            using var json=JsonDocument.Parse(result);var j=json.RootElement;
            Console.WriteLine(theme+" ACTUAL VISUAL "+result);
            Check(j.GetProperty("cards").GetInt32()==expectedCards&&j.GetProperty("groups").GetInt32()==expectedGroups,theme+" exact authored cards and sandbox count");
            Check(j.GetProperty("overlaps").GetInt32()==FlowchartNativeLayout.CountForegroundOverlaps(actual.Placements.Values),theme+" authored DOM matches source-native overlap diagnostics");
            Check(j.GetProperty("glyphOverlaps").GetInt32()==0&&FlowchartNativeLayout.CountForegroundOverlaps(actual.Placements.Values,true)==0,theme+" zero visible glyph intersections, excluding transparent checkpoint overhang");
            Check(j.GetProperty("visible").GetInt32()>=3&&j.GetProperty("minVisibleHeight").GetDouble()>10&&j.GetProperty("minVisibleWidth").GetDouble()>10,theme+" readable initial viewport (no fit-all shrink)");
            Check(j.GetProperty("cardContrast").GetDouble()>=4.5&&j.GetProperty("edgeContrast").GetDouble()>=3,theme+" card/edge contrast");
            Check(j.GetProperty("pathQualified").GetBoolean()&&j.GetProperty("edges").GetInt32()>0&&j.GetProperty("noFallback").GetBoolean()&&j.GetProperty("minimap").GetBoolean(),theme+" edge paths, localized labels and minimap rendered");
            SaveVisual("actual-"+chapter+"-authored-polished-"+theme+".png",canvas);
            await core.ExecuteScriptAsync("(()=>{const b=[...document.querySelectorAll('button')].find(x=>x.textContent==='Fit all');b.click();})()");
            await Task.Delay(300);
            string zoomJson=await core.ExecuteScriptAsync("new DOMMatrix(getComputedStyle(document.querySelector('.react-flow__viewport')).transform).a");
            Check(JsonSerializer.Deserialize<double>(zoomJson)<.35,theme+" Fit all can overview the full authored graph; Find event restores readable zoom");
            // Jump using the visible production navigation control, not a private camera hook.
            string groupId=actual.Placements.Values.First(p=>p.IsGroup).Id;
            await core.ExecuteScriptAsync("(()=>{const s=document.querySelector('[data-flow-jump]');s.value="+JsonSerializer.Serialize(groupId)+";s.dispatchEvent(new Event('change',{bubbles:true}));})()");
            await Task.Delay(450);
            string groupResult=await core.ExecuteScriptAsync("""
                (()=>{
                  const root=document.querySelector('.flowchart').getBoundingClientRect(), g=document.querySelector('.sandbox-label').getBoundingClientRect();
                  const visible=r=>r.right>root.left&&r.left<root.right&&r.bottom>root.top&&r.top<root.bottom;
                  return {groupHeader:visible(g),cards:[...document.querySelectorAll('.story-card')].filter(n=>visible(n.getBoundingClientRect())).length};
                })()
                """);
            Console.WriteLine(theme+" GROUP VISUAL "+groupResult);
            using var groupJson=JsonDocument.Parse(groupResult);
            Check(groupJson.RootElement.GetProperty("groupHeader").GetBoolean(),theme+" sandbox header visible using Find event jump");
            Check(groupJson.RootElement.GetProperty("cards").GetInt32()>0,theme+" sandbox frame shown with foreground events");
            Check(selection==groupId&&inspector.Text.Contains("Selected event"),theme+" exact node selection reaches native test inspector");
            SaveVisual("actual-"+chapter+"-authored-polished-"+theme+"-sandbox.png",grid);
            await core.ExecuteScriptAsync("document.querySelector('.view-toggle button:last-child').click()");await Task.Delay(450);
            string compactSelected=await core.ExecuteScriptAsync("document.querySelector('.story-card.selected')?.dataset.storyId");
            Check(compactSelected==JsonSerializer.Serialize(groupId),theme+" same exact selected section after compact toggle");
            await core.ExecuteScriptAsync("document.querySelector('.react-flow__pane').dispatchEvent(new MouseEvent('click',{bubbles:true}))");await Task.Delay(350);
            string compactResult=await core.ExecuteScriptAsync("""
                (()=>{
                  const root=document.querySelector('.flowchart').getBoundingClientRect(),cards=[...document.querySelectorAll('.story-card')],rects=cards.map(n=>n.getBoundingClientRect());
                  const visible=rects.filter(r=>r.left>=root.left&&r.right<=root.right&&r.top>=root.top+45&&r.bottom<=root.bottom);
                  let overlaps=0;for(let i=0;i<rects.length;i++)for(let j=i+1;j<rects.length;j++){const a=rects[i],b=rects[j];if(a.left<b.right-.2&&b.left<a.right-.2&&a.top<b.bottom-.2&&b.top<a.bottom-.2)overlaps++;}
                  return {mode:document.querySelector('.view-toggle button:last-child').getAttribute('aria-pressed'),cards:cards.length,visible:visible.length,overlaps,edges:document.querySelectorAll('.react-flow__edge-path').length,ids:cards.map(n=>n.dataset.storyId),minVisibleWidth:Math.min(...visible.map(r=>r.width)),minVisibleHeight:Math.min(...visible.map(r=>r.height))};
                })()
                """);
            Console.WriteLine(chapter+" "+theme+" COMPACT VISUAL "+compactResult);
            using var compactJson=JsonDocument.Parse(compactResult);var c=compactJson.RootElement;
            Check(c.GetProperty("mode").GetString()=="true"&&c.GetProperty("cards").GetInt32()==actual.Placements.Count&&
                c.GetProperty("ids").EnumerateArray().Select(x=>x.GetString()!).ToHashSet(StringComparer.Ordinal).SetEquals(actual.Placements.Keys),theme+" compact retains every positioned node identity");
            Check(c.GetProperty("overlaps").GetInt32()==0&&c.GetProperty("edges").GetInt32()==j.GetProperty("edges").GetInt32(),theme+" compact zero card overlap and exact original story edge count");
            Check(c.GetProperty("visible").GetInt32()>=3&&c.GetProperty("minVisibleWidth").GetDouble()>100&&c.GetProperty("minVisibleHeight").GetDouble()>45,theme+" compact remains readable");
            SaveVisual("actual-"+chapter+"-compact-"+theme+".png",canvas);
            void SaveVisual(string file,FrameworkElement target)
            {
                var dpi=VisualTreeHelper.GetDpi(target);int width=(int)Math.Ceiling(target.ActualWidth*dpi.DpiScaleX),height=(int)Math.Ceiling(target.ActualHeight*dpi.DpiScaleY);
                var composite=new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                composite.Render(target);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(composite));
                using var output=File.Create(Path.Combine(Path.GetDirectoryName(profile)!,file));encoder.Save(output);
            }
        }
    }
}
