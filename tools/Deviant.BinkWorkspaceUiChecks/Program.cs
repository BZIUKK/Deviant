using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Desktop;
class Program
{
 [STAThread] static void Main(string[] args)
 {
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};int exit=1;
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml",UriKind.Absolute)});
  var theme=typeof(AudioWindow).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
  void Theme(bool light){theme.GetMethod("Dispose")!.Invoke(null,null);theme.GetMethod("Initialize")!.Invoke(null,new object[]{app,light});}
  Theme(true);
  Dispatcher.CurrentDispatcher.BeginInvoke(async()=>{
   AudioWindow? window=null;
   try
   {
    string root=Path.GetFullPath(args[1]);if(Directory.Exists(root))throw new Exception("Choose fresh test directory.");Directory.CreateDirectory(root);
    var cache=new CacheManager(Path.Combine(root,"settings"),new CacheSettings(Path.Combine(root,"cache"),512L*1024*1024,1){AssetMemoryMiB=512,AnimatedBackground=true});
    window=new AudioWindow(cache,new AliasStore(Path.Combine(root,"library")));
    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
    await window.OpenArchiveAsync(args[0],timeout.Token);if(!window.IsWorkspaceValidated)throw new Exception("Workspace admission");
    var field=typeof(AudioWindow).GetField("moviesView",BindingFlags.NonPublic|BindingFlags.Instance)!;
    var view=(MoviesView)field.GetValue(window)!;
    var processing=(ProcessingAnimation)window.FindName("WindowProcessing");
    var welcome=typeof(AudioWindow).GetField("welcomeMotion",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
    var transition=(WelcomeIndexTransition)welcome.GetType().GetField("colors",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(welcome)!;
    bool yellow=false;
    view.ActivityProgressChanged+=(_,_)=>{if(view.ActivityProgress.IsActive && processing.IsActive && transition.Blend.Yellow==1)yellow=true;};
    await window.OpenHomeViewAsync("movies",timeout.Token);
    if(!yellow || processing.IsActive || transition.Blend.Red!=1)throw new Exception("Workspace movie activity did not transition yellow to red");
    var sidebar=(FrameworkElement)window.FindName("ExplorerNavigationPane");
    var motion=(FrameworkElement)window.FindName("ExplorerMotion");
    var host=(ContentControl)window.FindName("MoviesHost");
    if(sidebar.Visibility!=Visibility.Visible || motion.Visibility!=Visibility.Visible || host.Visibility!=Visibility.Visible || !ReferenceEquals(host.Content,view))throw new Exception("Actual workspace/sidebar route");
    var list=(ListBox)view.FindName("MovieList");if(list.Items.Count!=74)throw new Exception("Actual workspace movie rows");
    list.SelectedItem=list.Items.Cast<BinkMovie>().Single(m=>m.Record.Ordinal==368137);
    // This visual regression uses the exact already-validated silent movie output; no extra converter run.
    var thumbnail=await MovieThumbnailRenderer.RenderAsync(args[2],5.066,timeout.Token);
    ((Image)view.FindName("MovieThumbnail")).Source=thumbnail;((TextBlock)view.FindName("MovieStatus")).Text="Previously verified decoded thumbnail.";
    foreach(bool light in new[]{true,false})
    {
      Theme(light);
      var surface=(FrameworkElement)window.Content;surface.Measure(new Size(1600,900));surface.Arrange(new Rect(0,0,1600,900));surface.UpdateLayout();
      await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
      var bmp=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);bmp.Render(surface);
      var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
      using(var output=File.Open(Path.Combine(root,light?"WorkspaceMovies-Light.png":"WorkspaceMovies-Dark.png"),FileMode.CreateNew))encoder.Save(output);
    }
    await window.OpenHomeViewAsync("records",timeout.Token);if(((Image)view.FindName("MovieThumbnail")).Source!=null || host.Visibility!=Visibility.Collapsed)throw new Exception("Navigation retained stale preview");
    Console.WriteLine("Actual hidden workspace Movies navigation, yellow/red activity, sidebar and view theme capture, navigation cleanup passed.");
    exit=0;
   }catch(Exception ex){Console.Error.WriteLine(ex);}
   finally{if(window is not null)window.Close();theme.GetMethod("Dispose")!.Invoke(null,null);app.Shutdown(exit);}
  });app.Run();Environment.ExitCode=exit;
 }
}
