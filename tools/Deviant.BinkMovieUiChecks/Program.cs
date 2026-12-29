using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Deviant.Archives;
using Deviant.Browser;
using Deviant.Desktop;
class Program
{
 [STAThread] static void Main(string[] args)
 {
  var app=new Application();int exit=1;
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml",UriKind.Absolute)});
  Dispatcher.CurrentDispatcher.BeginInvoke(async()=>{
   try
   {
    var snapshot=await new ArchiveReader().OpenAsync(args[0]);var view=new MoviesView();
    using(var cts=new CancellationTokenSource()){cts.Cancel();await view.LoadAsync(snapshot,cts.Token);if(view.ActivityProgress.IsActive)throw new Exception("Cancelled scan did not settle");}
    await view.LoadAsync(snapshot,default);
    var list=(ListBox)view.FindName("MovieList");var search=(TextBox)view.FindName("MovieSearch");
    var prepare=(Button)view.FindName("PrepareButton");var play=(Button)view.FindName("PlayButton");var export=(Button)view.FindName("ExportButton");
    if(list.Items.Count!=74 || play.IsEnabled || export.IsEnabled)throw new Exception("Inventory/initial action gating");
    var policy=(TextBlock)view.FindName("SelectedAudioPolicy");
    var sourceInfo=(TextBlock)view.FindName("SelectedInfo");
    void CheckPolicy(string expected)
    {
      if(policy.Visibility!=Visibility.Visible || policy.Text!=expected)throw new Exception("Missing persistent MP4 policy: "+policy.Text);
    }
    const string silentPolicy="MP4 audio: video-only (no source audio tracks).";
    const string multiPolicy="MP4 audio: first source track (track 0); other tracks are not retained.";
    if(policy.Visibility!=Visibility.Collapsed)throw new Exception("Unselected movie shows MP4 policy");
    search.Text="270828";list.SelectedIndex=0;
    if(list.SelectedItem is not BinkMovie {AudioTracks:6} || !sourceInfo.Text.Contains("6 audio track(s)"))throw new Exception("Movie #49 source audio metadata");
    CheckPolicy(multiPolicy);
    ((TextBlock)view.FindName("MovieStatus")).Text="Playing converted movie.";
    CheckPolicy(multiPolicy);
    // One real single-track selection is not available in this archive; use
    // immutable movie metadata for the UI-only synthetic branch.
    var single=((BinkMovie)list.SelectedItem) with {AudioTracks=1};
    list.ItemsSource=new[]{single};list.SelectedIndex=0;
    CheckPolicy("MP4 audio: the single source track (track 0).");
    search.Text="OPENINGS_CREDITS";if(list.Items.Count!=1)throw new Exception("Stored name filter");
    search.Text="368137";if(list.Items.Count!=1)throw new Exception("Exact ordinal filter");
    list.SelectedIndex=0;if(!prepare.IsEnabled || play.IsEnabled)throw new Exception("Selected converter gating");
    if(list.SelectedItem is not BinkMovie {AudioTracks:0})throw new Exception("Silent source metadata");CheckPolicy(silentPolicy);
    prepare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    var until=DateTime.UtcNow.AddSeconds(90);while(view.ActivityProgress.IsActive && DateTime.UtcNow<until)await Task.Delay(100);
    if(view.ActivityProgress.IsActive || !play.IsEnabled || !export.IsEnabled)throw new Exception("Actual prepare failed: "+((TextBlock)view.FindName("MovieStatus")).Text);
    var thumbnail=(Image)view.FindName("MovieThumbnail");if(thumbnail.Source is null)throw new Exception("Thumbnail failed");CheckPolicy(silentPolicy);
        var player=(MediaElement)view.FindName("MoviePlayer");
    player.IsMuted=true;player.Volume=0;var opened=new TaskCompletionSource<bool>();
    player.MediaOpened+=(_,_)=>opened.TrySetResult(true);player.MediaFailed+=(_,e)=>opened.TrySetException(e.ErrorException);
    view.Measure(new Size(1400,800));view.Arrange(new Rect(0,0,1400,800));view.UpdateLayout();
    play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));await Task.Delay(500);var pos=player.Position;await Task.Delay(500);
    if(player.NaturalVideoWidth!=1920 || player.NaturalVideoHeight!=1080 || player.Position<=pos)throw new Exception("Actual MediaElement did not advance");CheckPolicy(silentPolicy);
    ((Button)view.FindName("PauseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    ((Button)view.FindName("StopButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if(thumbnail.Visibility!=Visibility.Visible)throw new Exception("Stop did not return to thumbnail");CheckPolicy(silentPolicy);
    if(args.Length>2)
    {
      var theme=typeof(AudioWindow).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
      var initialize=theme.GetMethod("Initialize",BindingFlags.Public|BindingFlags.Static)!;var dispose=theme.GetMethod("Dispose",BindingFlags.Public|BindingFlags.Static)!;
      foreach(bool light in new[]{true,false})
      {
        initialize.Invoke(null,new object[]{app,light});view.SetResourceReference(Control.BackgroundProperty,"WindowBackground");view.SetResourceReference(Control.ForegroundProperty,"WindowForeground");
        view.Measure(new Size(1400,800));view.Arrange(new Rect(0,0,1400,800));view.UpdateLayout();await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
        var bitmap=new RenderTargetBitmap(1400,800,96,96,PixelFormats.Pbgra32);bitmap.Render(view);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var file=File.Open(Path.Combine(args[2],light?"Movies-Light.png":"Movies-Dark.png"),FileMode.CreateNew))encoder.Save(file);
        dispose.Invoke(null,null);
      }
    }
    var lease=(BinkPreviewLease?)typeof(MoviesView).GetField("preview",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(view)??throw new Exception("No validated lease");
    var output=args[1];await lease.ExportAsync(output,default); ((TextBlock)view.FindName("MovieStatus")).Text="MP4 exported.";CheckPolicy(silentPolicy);
    if(!File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(lease.Mp4Path)))throw new Exception("MP4 export differs");
    try{await lease.ExportAsync(output,default);throw new Exception("Overwrite admitted");}catch(IOException){}
    var cancelled=output+".cancelled";using(var cts=new CancellationTokenSource()){cts.Cancel();try{await lease.ExportAsync(cancelled,cts.Token);throw new Exception("Cancelled export admitted");}catch(OperationCanceledException){}}
    if(File.Exists(cancelled)||Directory.GetFiles(Path.GetDirectoryName(output)!,Path.GetFileName(cancelled)+".*.partial").Length>0)throw new Exception("Cancelled output remained");
    var cached=lease.Mp4Path;search.Text="no-such-movie";if(list.Items.Count!=0 || play.IsEnabled || export.IsEnabled || File.Exists(cached))throw new Exception("Stale selected preview retained");
    await view.ClearAsync();if(list.Items.Count!=0 || view.ActivityProgress.IsActive || policy.Visibility!=Visibility.Collapsed || policy.Text.Length!=0)throw new Exception("Clear did not drain");
    Console.WriteLine("Movie view catalog/filter/prepare/thumbnail/export/no-overwrite/cancel/clear passed; "+new FileInfo(output).Length+" byte export.");
    exit=0;
   }catch(Exception ex){Console.Error.WriteLine(ex);}finally{app.Shutdown(exit);}
  });app.Run();Environment.ExitCode=exit;
 }
}
