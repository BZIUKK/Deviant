using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.ComponentModel;
using System.Reflection;
using System.IO;
using Deviant.Archives;
using Deviant.Desktop;
using Deviant.Browser;
class Program
{
 [STAThread] static void Main(string[] args)
 {
  var app=new Application();var dispatcher=Dispatcher.CurrentDispatcher;int exit=1;
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml",UriKind.Absolute)});
  var theme=typeof(AnimationRecordView).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
  void ApplyTheme(bool light){theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null);theme.GetMethod("Initialize",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object?[]{app,light});}
  dispatcher.BeginInvoke(async()=>{
   try {
    var snapshot=await new ArchiveReader().OpenAsync(args[0]);var budget=new AssetMemoryBudget();
    var view=new AnimationRecordView();await view.LoadAsync(snapshot,default,budget);
    var graph=view.GameplayGraph;
    await view.SelectResourceAsync(new(snapshot.IndexContentId,9161));
    if(view.CurrentDocument?.Value is null||((TabControl)view.FindName("InspectorTabs")).SelectedItem!=view.FindName("RawRecordsTab"))throw new Exception("Raw archive selection did not retain original record view.");
    ((TabControl)view.FindName("InspectorTabs")).SelectedItem=view.FindName("NamedGameplayTab");
    if(graph.GraphChoices.Count<40)throw new Exception("Graph chooser did not enumerate actual type15000 records.");
    await graph.LoadGraphAsync(4299);
    if(graph.VisibleRows.Count!=21||graph.VisibleRows.First(x=>x.RowIndex==0).Name!="STD_CYC"||graph.VisibleRows.First(x=>x.RowIndex==0).ClipId!=11510)throw new Exception("Actual Animations graph tab failed native name projection.");
    graph.Filter="IDLE03";
    if(graph.VisibleRows.Count!=2||graph.VisibleRows.Any(x=>x.Name!="IDLE03"))throw new Exception("Graph-name filter did not preserve multiple exact uses.");
    graph.Filter="12032";
    if(graph.VisibleRows.Count!=2||graph.VisibleRows.Any(x=>x.ClipId!=12032))throw new Exception("Clip ID filter did not retain both labels.");
    graph.Filter="";
    if(!graph.VisibleRows.Any(x=>x.DurationSeconds is >0&&x.Frames is >0&&x.TrackRows is >0))throw new Exception("No qualified duration/track detail showed.");
    var cancelled=graph.LoadGraphAsync(9176);graph.Cancel();await cancelled;await graph.WaitForIdleAsync();
    if(graph.VisibleRows.Count!=0||graph.IsProcessing)throw new Exception("Cancelled graph read published stale rows or failed to drain.");
    await graph.LoadGraphAsync(9171);
    if(graph.VisibleRows.Count!=421||graph.VisibleRows.First(x=>x.RowIndex==0).Name!="STD_COFFEECYC")throw new Exception("Graph replacement or name projection failed.");
    await graph.LoadGraphAsync(29095);
    graph.Filter="TOWALK135R";
    var known=graph.VisibleRows.Where(r=>r.ClipId==3718).ToArray();
    if(known.Length!=2||known.Any(r=>r.Evidence.Selector is not {ContainerOrdinal:29096,NativeId:3718,ExactMemberPath:"dc-object/75/2033/3718"}))throw new Exception("Named clip locator was not exact.");
    var grid=(DataGrid)graph.FindName("GraphRows");
    var sorted=CollectionViewSource.GetDefaultView(grid.ItemsSource);sorted.SortDescriptions.Add(new SortDescription(nameof(GameplayAnimationGraphView.Row.Name),ListSortDirection.Ascending));
    var first=sorted.Cast<GameplayAnimationGraphView.Row>().First();
    if(first.Name!=graph.VisibleRows.Select(r=>r.Name).OrderBy(n=>n,StringComparer.CurrentCulture).First())throw new Exception("Name sort failed.");
    if(args.Length>1){
      Directory.CreateDirectory(args[1]);
      foreach(bool light in new[]{true,false}){
        ApplyTheme(light);
        // New detached control after theme application, not a stale cached visual.
        var capture=new AnimationRecordView();await capture.LoadAsync(snapshot,default,budget);
        await capture.GameplayGraph.LoadGraphAsync(29095);capture.GameplayGraph.Filter="TOWALK135R";
        var captureGrid=(DataGrid)capture.GameplayGraph.FindName("GraphRows");
        CollectionViewSource.GetDefaultView(captureGrid.ItemsSource).SortDescriptions.Add(new SortDescription(nameof(GameplayAnimationGraphView.Row.Name),ListSortDirection.Ascending));
        capture.SetResourceReference(Control.BackgroundProperty,"WindowBackground");
        capture.Measure(new Size(1600,900));capture.Arrange(new Rect(0,0,1600,900));capture.UpdateLayout();
        await dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
        var bmp=new RenderTargetBitmap(1600,900,96,96,PixelFormats.Pbgra32);bmp.Render(capture);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var file=File.Create(Path.Combine(args[1],light?"NamedGameplayClips-Light.png":"NamedGameplayClips-Dark.png")))enc.Save(file);
        await capture.DisposeAsync();
      }
    }
    await view.ClearAsync();if(graph.VisibleRows.Count!=0||graph.GraphChoices.Count!=0)throw new Exception("Workspace clear retained graph data.");
    await view.DisposeAsync();if(budget.UsedBytes!=0)throw new Exception("Graph budget did not release.");
    Console.WriteLine("12 actual WPF Animations view checks passed (hidden; no window shown).");exit=0;
   }catch(Exception error){Console.Error.WriteLine(error);}finally{theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null);app.Shutdown(exit);}
  });app.Run();Environment.ExitCode=exit;
 }
}
