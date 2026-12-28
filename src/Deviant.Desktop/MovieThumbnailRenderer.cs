using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Deviant.Desktop;

public static class MovieThumbnailRenderer
{
    // Native MediaPlayer is muted; this uses Windows' existing media decoder, not the audio-only bundled FFmpeg.
    public static async Task<BitmapSource> RenderAsync(string mp4Path,double duration,CancellationToken token)
    {
        var player=new MediaPlayer{IsMuted=true,Volume=0};
        try
        {
            var opened=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened+=(_,_)=>opened.TrySetResult(true);
            player.MediaFailed+=(_,e)=>opened.TrySetException(e.ErrorException);
            player.Open(new Uri(mp4Path));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(15),token);
            player.Play();
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(duration/2,.1,2)),token);
            player.Pause();
            token.ThrowIfCancellationRequested();
            var width=320;
            var height=Math.Clamp((int)Math.Round(width*player.NaturalVideoHeight/(double)Math.Max(1,player.NaturalVideoWidth)),1,480);
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())dc.DrawVideo(player,new Rect(0,0,width,height));
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);bitmap.Freeze();return bitmap;
        }
        finally{player.Close();}
    }
}
