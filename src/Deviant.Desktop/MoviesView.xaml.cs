using System.IO;
using System.Windows;
using System.Windows.Controls;

using Deviant.Browser;
using Deviant.Core;
using Microsoft.Win32;

namespace Deviant.Desktop;

public partial class MoviesView : UserControl
{
    private ArchiveSnapshot? snapshot;
    private IReadOnlyList<BinkMovie> movies=[];
    private BinkPreviewLease? preview;
    private CancellationTokenSource? cancellation;
    private Task running=Task.CompletedTask;

    private long generation;
    public WorkspaceActivityProgress ActivityProgress {get;private set;}=new(false,""); public event EventHandler? ActivityProgressChanged;
    public MoviesView()=>InitializeComponent();

    public async Task LoadAsync(ArchiveSnapshot source,CancellationToken token)
    {
        if(ReferenceEquals(snapshot,source) && movies.Count>0)return;
        await ClearAsync();snapshot=source;
        await RunAsync("Finding Bink movies",async ct=>
        {
            movies=await BinkMovieCatalog.DiscoverAsync(source,ct);ct.ThrowIfCancellationRequested();ApplySearch();
            MovieStatus.Text=BinkPreviewLease.InstalledConverter is null
                ?"Install RAD Video Tools from radgametools.com for Bink 2 playback and MP4 export."
                :"Select a movie and prepare its preview. Only the selected movie is converted.";
        },token);
    }
    private void SearchChanged(object sender,TextChangedEventArgs e){if(MovieList is not null)ApplySearch();}
    private void ApplySearch()
    {
        var selected=MovieList.SelectedItem as BinkMovie;
        var query=MovieSearch.Text.Trim();
        var rows=movies.Where(m=>query.Length==0 || m.Label.Contains(query,StringComparison.OrdinalIgnoreCase) || m.Record.Ordinal.ToString().Contains(query,StringComparison.Ordinal)).ToArray();
        MovieList.ItemsSource=rows;if(selected is not null && rows.Contains(selected))MovieList.SelectedItem=selected;
        CountText.Text=$"{rows.Length} of {movies.Count} supported Bink movies";
    }
    private void ClosePreview()
    {
        MoviePlayer.Close();MoviePlayer.Source=null;MoviePlayer.Visibility=Visibility.Collapsed;
        MovieThumbnail.Source=null;MovieThumbnail.Visibility=Visibility.Visible;
        preview?.Dispose();preview=null;
    }
    private void SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        generation++;cancellation?.Cancel();
        // Keep the active output lease alive until its export completes/cancels.
        if(running.IsCompleted)ClosePreview();
        var movie=MovieList.SelectedItem as BinkMovie;
        SelectedTitle.Text=movie?.Label??"Select a movie";
        SelectedInfo.Text=movie is null?"":$"{movie.Details} · {movie.Signature} · {movie.AudioTracks} audio track(s)";
        SelectedAudioPolicy.Text=movie?.AudioTracks switch
        {
            null=>"",
            0=>"MP4 audio: video-only (no source audio tracks).",
            1=>"MP4 audio: the single source track (track 0).",
            _=>"MP4 audio: first source track (track 0); other tracks are not retained."
        };
        SelectedAudioPolicy.Visibility=movie is null?Visibility.Collapsed:Visibility.Visible;
        RefreshControls();
    }
    private async void Prepare_Click(object sender,RoutedEventArgs e)
    {
        if(snapshot is not {} source || MovieList.SelectedItem is not BinkMovie movie || !running.IsCompleted)return;
        ClosePreview();var selectedGeneration=generation;
        await RunAsync("Preparing movie preview",async ct=>
        {
            var lease=await BinkPreviewLease.PrepareAsync(source,movie,ct);
            if(selectedGeneration!=generation || ct.IsCancellationRequested){lease.Dispose();return;}
            preview=lease;
            try{MovieThumbnail.Source=await MovieThumbnailRenderer.RenderAsync(lease.Mp4Path,movie.Duration,ct);}
            catch(OperationCanceledException){ClosePreview();throw;}
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                MovieStatus.Text="Thumbnail unavailable: "+ex.Message+". Play or export is still available.";return;
            }
            MovieStatus.Text="Preview ready. Play or export the MP4.";
        });
    }
    private void Play_Click(object sender,RoutedEventArgs e)
    {
        if(preview is null)return;
        MovieThumbnail.Visibility=Visibility.Collapsed;MoviePlayer.Visibility=Visibility.Visible;
        MoviePlayer.Source??=new Uri(preview.Mp4Path);MoviePlayer.Play();
    }
    private void Pause_Click(object sender,RoutedEventArgs e){MoviePlayer.Pause();MovieStatus.Text="Paused.";}
    private void Stop_Click(object sender,RoutedEventArgs e){MoviePlayer.Stop();MoviePlayer.Visibility=Visibility.Collapsed;MovieThumbnail.Visibility=Visibility.Visible;MovieStatus.Text="Preview ready.";}
    private void MediaOpened(object sender,RoutedEventArgs e){MovieStatus.Text="Playing converted movie.";}
    private void MediaFailed(object sender,ExceptionRoutedEventArgs e){Stop_Click(sender,e);MovieStatus.Text="Windows video playback failed: "+e.ErrorException.Message;}
    private void MediaEnded(object sender,RoutedEventArgs e)=>Stop_Click(sender,e);
    private async void Export_Click(object sender,RoutedEventArgs e)
    {
        if(preview is not {} lease || !running.IsCompleted)return;
        var dialog=new SaveFileDialog{Filter="MP4 video (*.mp4)|*.mp4",DefaultExt=".mp4",AddExtension=true,OverwritePrompt=false};
        if(dialog.ShowDialog()!=true)return;
        await RunAsync("Exporting MP4",async ct=>{await lease.ExportAsync(dialog.FileName,ct);MovieStatus.Text="MP4 exported.";});
    }
    private Task RunAsync(string stage,Func<CancellationToken,Task> action,CancellationToken outer=default)
    {
        if(!running.IsCompleted)return running;
        var version=generation;var cts=CancellationTokenSource.CreateLinkedTokenSource(outer);cancellation=cts;
        ActivityProgress=new(true,stage);MovieStatus.Text=stage;RefreshControls();ActivityProgressChanged?.Invoke(this,EventArgs.Empty);
        return running=RunCoreAsync();
        async Task RunCoreAsync()
        {
            await Task.Yield();
            try{await action(cts.Token);}
            catch(OperationCanceledException){MovieStatus.Text="Cancelled.";}
            catch(Exception ex){MovieStatus.Text=ex.Message;}
            finally
            {
                if(version!=generation)ClosePreview();
                cancellation=null;cts.Dispose();ActivityProgress=new(false,"");RefreshControls();ActivityProgressChanged?.Invoke(this,EventArgs.Empty);
            }
        }
    }
    private void RefreshControls()
    {
        var busy=ActivityProgress.IsActive;
        PrepareButton.IsEnabled=!busy && MovieList.SelectedItem is BinkMovie && BinkPreviewLease.InstalledConverter is not null;
        PlayButton.IsEnabled=PauseButton.IsEnabled=StopButton.IsEnabled=ExportButton.IsEnabled=!busy && preview is not null;
        CancelButton.IsEnabled=busy;
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>CancelActivity();
    public void CancelActivity(){cancellation?.Cancel();}
    public void Suspend(){generation++;CancelActivity();MoviePlayer.Close();MoviePlayer.Source=null;if(running.IsCompleted)ClosePreview();RefreshControls();}
    public async Task ClearAsync()
    {
        Suspend();try{await running;}catch{}ClosePreview();snapshot=null;movies=[];MovieList.ItemsSource=null;RefreshControls();
    }
}
