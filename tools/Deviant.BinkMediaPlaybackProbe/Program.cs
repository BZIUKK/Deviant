using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
class Program
{
 [STAThread] static void Main(string[] args)
 {
  var app=new Application();int exit=1;
  Dispatcher.CurrentDispatcher.BeginInvoke(async()=>{
    var el=new MediaElement{LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Manual,Volume=0,IsMuted=true};
    var media=new MediaPlayer{Volume=0,IsMuted=true};
    try
    {
      var opened=new TaskCompletionSource<bool>(); el.MediaOpened+=(s,e)=>opened.TrySetResult(true);
      el.MediaFailed+=(s,e)=>opened.TrySetException(e.ErrorException);
      el.Measure(new Size(320,180));el.Arrange(new Rect(0,0,320,180));
      el.Source=new Uri(args[0]);el.Play();
      await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
      await Task.Delay(500);
      var pos=el.Position;await Task.Delay(500);if(el.Position<=pos)throw new Exception("Playback position did not advance");
      el.Pause();Console.WriteLine($"MediaElement opened {el.NaturalVideoWidth}x{el.NaturalVideoHeight} and advanced {pos.TotalSeconds:0.00} -> {el.Position.TotalSeconds:0.00}");
      var bitmap=await Deviant.Desktop.MovieThumbnailRenderer.RenderAsync(args[0],5.066,default);
      byte[] pixels=new byte[320*180*4];bitmap.CopyPixels(pixels,320*4,0);
      int nonBlack=Enumerable.Range(0,320*180).Count(i=>pixels[i*4]>0 || pixels[i*4+1]>0 || pixels[i*4+2]>0);
      Console.WriteLine($"MediaPlayer DrawVideo pixels nonblack {nonBlack}");
      if(nonBlack==0)throw new Exception("MediaPlayer thumbnail blank");
      var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Open(args[1],FileMode.CreateNew);encoder.Save(output);
      if(args.Length>3)
      {
        var snapshot=await new Deviant.Archives.ArchiveReader().OpenAsync(args[2]);
        var theme=typeof(Deviant.Desktop.AudioWindow).Assembly.GetType("Deviant.Desktop.ThemePalette")!;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Deviant;component/ControlStyles.xaml",UriKind.Absolute)});
        foreach(bool light in new[]{true,false})
        {
          theme.GetMethod("Initialize")!.Invoke(null,new object[]{app,light});
          var view=new Deviant.Desktop.MoviesView();await view.LoadAsync(snapshot,default);
          var list=(ListBox)view.FindName("MovieList");list.SelectedItem=list.Items.Cast<Deviant.Browser.BinkMovie>().Single(m=>m.Record.Ordinal==368137);
          ((Image)view.FindName("MovieThumbnail")).Source=bitmap; // Existing actual decoded frame, no additional conversion.
          ((TextBlock)view.FindName("MovieStatus")).Text="Previously verified decoded thumbnail.";
          view.Measure(new Size(1400,800));view.Arrange(new Rect(0,0,1400,800));view.UpdateLayout();
          await Dispatcher.CurrentDispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);
          var capture=new RenderTargetBitmap(1400,800,96,96,PixelFormats.Pbgra32);capture.Render(view);
          var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(capture));
          using(var f=File.Open(Path.Combine(args[3],light?"Movies-Overview-Light.png":"Movies-Overview-Dark.png"),FileMode.CreateNew))enc.Save(f);
          await view.ClearAsync();theme.GetMethod("Dispose")!.Invoke(null,null);
        }
      }
      exit=0;
    }
    catch(Exception ex){Console.Error.WriteLine(ex);}
    finally{el.Close();media.Close();app.Shutdown(exit);}
  });app.Run();Environment.ExitCode=exit;
 }
}
