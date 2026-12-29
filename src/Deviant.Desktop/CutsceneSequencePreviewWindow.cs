using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

/// <summary>Two separately framed, isolated actor tiles. Never composes scene placement.</summary>
public sealed class CutsceneSequencePreviewWindow : Window,IAsyncDisposable
{
    private readonly CinematicSequenceSession sequence;
    private readonly AssetViewport[] viewports=[new(),new()];
    private readonly Func<int,RenderAssetSnapshot,CancellationToken,Task> load;
    private readonly Func<int,ViewportPoseFrame,CancellationToken,Task<bool>> upload;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationTokenRegistration closeRegistration;
    private readonly AnimationPlaybackController controller;
    private readonly Slider slider;
    private readonly Button play;
    private readonly Border shield;
    private readonly TextBlock status,shieldText,camera;
    private bool refreshing,initializing,disposed;
    private ulong serial;
    private Task? initialization;
    public bool PublicationPending=>shield.Visibility==Visibility.Visible;
    public double? PublishedTimelineSeconds {get;private set;}
    public IReadOnlyList<float> PublishedSourceSeconds {get;private set;}=[];
    public string? PublishedShot {get;private set;}
    public string? LastFailure {get;private set;}
    public ulong PublishedSequence {get;private set;}
    public CutsceneSequencePreviewWindow(CinematicSequenceSession sequence,AssetViewportService? service,CancellationToken token=default,
        Func<int,RenderAssetSnapshot,CancellationToken,Task>? loadOverride=null,Func<int,ViewportPoseFrame,CancellationToken,Task<bool>>? uploadOverride=null)
    {
        this.sequence=sequence??throw new ArgumentNullException(nameof(sequence));if(sequence.Actors.Count!=2)throw new ArgumentException("Two qualified actor sessions required.",nameof(sequence));
        if(service is null&&(loadOverride is null||uploadOverride is null))throw new ArgumentNullException(nameof(service));
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        load=loadOverride??((i,s,ct)=>viewports[i].LoadSnapshotAsync(s,ct));upload=uploadOverride??((i,p,ct)=>viewports[i].UpdatePoseAsync(p,ct));
        Title=$"Cutscene preview - {sequence.Name}";Width=1150;Height=740;MinWidth=760;MinHeight=520;WindowStartupLocation=WindowStartupLocation.CenterOwner;ThemePalette.ApplyWindow(this);
        var root=new DockPanel{Margin=new Thickness(12)};root.SetResourceReference(Panel.BackgroundProperty,"WindowBackground");Content=root;
        var head=new StackPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        head.Children.Add(new TextBlock{Text=sequence.Name,FontSize=21,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text=$"Two qualified character roles in one common interval ({sequence.Start:0.###}–{sequence.End:0.###} s). Separately framed source models, not scene placement or full cutscene playback.",TextWrapping=TextWrapping.Wrap});
        var footer=new StackPanel{Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        play=new Button{Content="Play",IsEnabled=false,HorizontalAlignment=HorizontalAlignment.Left};footer.Children.Add(play);
        slider=new Slider{Maximum=sequence.Duration,Minimum=0,IsEnabled=false};footer.Children.Add(slider);
        status=new TextBlock{Text="Preparing two exact actor poses…",TextWrapping=TextWrapping.Wrap};footer.Children.Add(status);
        camera=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(new Expander{Header="Stored camera values",IsExpanded=false,Content=camera});
        var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(grid);
        for(int i=0;i<2;i++)
        {
            if(service is not null)viewports[i].SetService(service);
            var tile=new DockPanel{Margin=new Thickness(i==0?0:5,0,i==0?5:0,0)};Grid.SetColumn(tile,i);grid.Children.Add(tile);
            var label=new TextBlock{Text=sequence.Actors[i].Label+" (isolated)",FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,5)};DockPanel.SetDock(label,Dock.Top);tile.Children.Add(label);tile.Children.Add(viewports[i]);
        }
        shieldText=new TextBlock{Text="Preparing both actor frames…",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        shield=new Border{Child=shieldText,Visibility=Visibility.Visible};shield.SetResourceReference(Border.BackgroundProperty,"WindowBackground");Grid.SetColumnSpan(shield,2);grid.Children.Add(shield);
        controller=new AnimationPlaybackController(Dispatcher,sequence.Duration,UpdateFrameAsync){Loop=false};
        controller.Changed+=(_,_)=>{if(disposed)return;refreshing=true;try{if(!controller.FramePending)slider.Value=controller.PublishedPosition;play.Content=controller.IsPlaying?"Pause":"Play";}finally{refreshing=false;}};
        controller.Failed+=(_,error)=>ShowFailure(error);
        slider.ValueChanged+=async(_,e)=>{if(refreshing||!slider.IsEnabled)return;try{await SeekAsync(e.NewValue);}catch(OperationCanceledException){}catch(Exception error){ShowFailure(error);}};
        play.Click+=(_,_)=>{if(controller.IsPlaying)controller.Pause();else controller.Play();};
        Loaded+=async(_,_)=>{try{await InitializeAsync();}catch(OperationCanceledException){}catch(Exception error){ShowFailure(error);}};
        Closing+=(_,_)=>{if(!disposed)lifetime.Cancel();};
        closeRegistration=token.Register(()=>Dispatcher.BeginInvoke(()=>{if(!disposed&&IsVisible)Close();}));
    }
    public Task InitializeAsync()=>initialization??=InitializeCoreAsync();
    private async Task InitializeCoreAsync()
    {
        initializing=true;
        try{for(int i=0;i<2;i++)await load(i,sequence.Actors[i].Model,lifetime.Token);await controller.SeekAsync(0);lifetime.Token.ThrowIfCancellationRequested();slider.IsEnabled=play.IsEnabled=true;}
        finally{initializing=false;}
    }
    public Task SeekAsync(double elapsed)=>controller.SeekAsync(elapsed);
    private async Task UpdateFrameAsync(double elapsed,bool _,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);token=linked.Token;
        shield.Visibility=Visibility.Visible;shieldText.Text="Preparing both actor frames…";status.Text="Updating synchronized preview…";camera.Text="Camera values pending.";
        PublishedTimelineSeconds=null;PublishedSourceSeconds=[];PublishedShot=null;
        using var frame=await Task.Run(()=>sequence.Sample(elapsed,token),token);
        token.ThrowIfCancellationRequested();ulong current=++serial;
        // Keep the visual barrier present until both independently owned tiles report a frame.
        var first=UploadAsync(0);
        var second=UploadAsync(1);
        var accepted=await Task.WhenAll(first,second);token.ThrowIfCancellationRequested();
        if(accepted.Any(a=>!a)||current!=serial)throw new InvalidOperationException("Both actor tiles did not accept the shared frame.");
        PublishedTimelineSeconds=frame.TimelineSeconds;PublishedSourceSeconds=frame.SourceSeconds.ToArray();PublishedShot=frame.Timeline?.Shot;PublishedSequence=current;
        status.Text=$"Cutscene {frame.TimelineSeconds:0.###} / {sequence.End:0.###} s | {sequence.Actors[0].Label}: {frame.SourceSeconds[0]:0.###} s | {sequence.Actors[1].Label}: {frame.SourceSeconds[1]:0.###} s"+
            (frame.Timeline is {} t?$"\n{t.Shot}"+(t.Markers.Length==0?"":$" | {t.Markers}"):"\nShared shot timing unavailable.");
        camera.Text=frame.Timeline?.Camera?.Describe()??"Stored camera values unavailable for this shot/time.";
        LastFailure=null;shield.Visibility=Visibility.Collapsed;
        async Task<bool> UploadAsync(int index)=>await upload(index,new(frame.Poses[index].Revision,current,frame.Poses[index].Primitives),token);
    }
    private void ShowFailure(Exception e){if(disposed)return;LastFailure=e.Message;controller.Pause();shield.Visibility=Visibility.Visible;shieldText.Text="Preview unavailable";status.Text=e.Message;camera.Text="Camera values unavailable.";PublishedTimelineSeconds=null;PublishedSourceSeconds=[];PublishedShot=null;}
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();
        try{try{if(initializing&&initialization is {} init)await init;}catch(OperationCanceledException){}catch(Exception error){System.Diagnostics.Debug.WriteLine(error.Message);}finally{await controller.DisposeAsync();}}
        finally{try{foreach(var viewport in viewports)await viewport.DisposeAsync();}finally{closeRegistration.Dispose();lifetime.Dispose();}}
    }
}