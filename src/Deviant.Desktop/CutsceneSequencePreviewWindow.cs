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
    private readonly Border[] tileShields=new Border[2];
    private readonly TextBlock[] tileReasons=new TextBlock[2];
    private readonly TextBlock status,shieldText,camera;
    private bool refreshing,initializing,disposed,pending=true;
    private ulong serial;
    private Task? initialization;
    public bool PublicationPending=>pending;
    public bool ActorTilesBlank=>TileIsBlank(0)&&TileIsBlank(1);
    public bool TileIsBlank(int index)=>shield.Visibility==Visibility.Visible||tileShields[index].Visibility==Visibility.Visible;
    public double? PublishedTimelineSeconds {get;private set;}
    public IReadOnlyList<float> PublishedSourceSeconds {get;private set;}=[];
    public IReadOnlyList<float?> PublishedActorSlots {get;private set;}=[null,null];
    public IReadOnlyList<string?> PublishedUnavailableReasons {get;private set;}=[null,null];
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
        slider=new Slider{Maximum=sequence.KnownDuration,Minimum=0,IsEnabled=false};footer.Children.Add(slider);
        var coverage=new Grid{Height=7,Margin=new Thickness(0,0,0,4)};coverage.SetResourceReference(Panel.BackgroundProperty,"ControlBackground");
        double cursor=sequence.KnownStart;
        foreach(var interval in sequence.RoleCoverage)
        {
            AddCoverageColumn(interval.Start-cursor,0);AddCoverageColumn(interval.End-interval.Start,(interval.FirstAction is null?0:1)+(interval.SecondAction is null?0:1));cursor=interval.End;
        }
        AddCoverageColumn(sequence.KnownEnd-cursor,0);footer.Children.Add(coverage);
        void AddCoverageColumn(double width,int verified){if(width<=0)return;int col=coverage.ColumnDefinitions.Count;coverage.ColumnDefinitions.Add(new(){Width=new GridLength(width,GridUnitType.Star)});if(verified>0){var shade=new Border{Opacity=verified==2?1:.45};shade.SetResourceReference(Border.BackgroundProperty,"AccentBrush");Grid.SetColumn(shade,col);coverage.Children.Add(shade);}}
        footer.Children.Add(new TextBlock{Text=(sequence.HasStoredClock?$"Known stored clock {sequence.KnownStart:0.###}-{sequence.KnownEnd:0.###} s"+(sequence.UnspecifiedEnds>0?$"; {sequence.UnspecifiedEnds} stored action end(s) unspecified.":"."):"Stored clock extent unavailable; showing verified overlap only.")+" Solid: both roles. Light: one role. Unshaded: unresolved. No inferred animation blends.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
        status=new TextBlock{Text="Preparing two exact actor poses…",TextWrapping=TextWrapping.Wrap};footer.Children.Add(status);
        camera=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(new Expander{Header="Stored camera values",IsExpanded=false,Content=camera});
        var grid=new Grid();grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(grid);
        for(int i=0;i<2;i++)
        {
            if(service is not null)viewports[i].SetService(service);
            var tile=new DockPanel{Margin=new Thickness(i==0?0:5,0,i==0?5:0,0)};Grid.SetColumn(tile,i);grid.Children.Add(tile);
            var label=new TextBlock{Text=sequence.Actors[i].Label+" (isolated)",FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,5)};DockPanel.SetDock(label,Dock.Top);tile.Children.Add(label);var tileGrid=new Grid();tileGrid.Children.Add(viewports[i]);
            tileReasons[i]=new TextBlock{TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(24)};
            tileShields[i]=new Border{Child=tileReasons[i],Visibility=Visibility.Visible};tileShields[i].SetResourceReference(Border.BackgroundProperty,"WindowBackground");tileGrid.Children.Add(tileShields[i]);tile.Children.Add(tileGrid);
        }
        shieldText=new TextBlock{Text="Preparing both actor frames…",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        shield=new Border{Child=shieldText,Visibility=Visibility.Visible};shield.SetResourceReference(Border.BackgroundProperty,"WindowBackground");Grid.SetColumnSpan(shield,2);grid.Children.Add(shield);
        controller=new AnimationPlaybackController(Dispatcher,sequence.KnownDuration,UpdateFrameAsync){Loop=false};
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
        try{for(int i=0;i<2;i++)await load(i,sequence.Actors[i].Model,lifetime.Token);await controller.SeekAsync(sequence.Start-sequence.KnownStart);lifetime.Token.ThrowIfCancellationRequested();slider.IsEnabled=play.IsEnabled=true;}
        finally{initializing=false;}
    }
    public Task SeekAsync(double elapsed)=>controller.SeekAsync(elapsed);
    private async Task UpdateFrameAsync(double elapsed,bool _,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);token=linked.Token;
        pending=true;shield.Visibility=Visibility.Visible;shieldText.Text="Preparing both actor frames…";status.Text="Updating synchronized preview…";camera.Text="Camera values pending.";
        PublishedTimelineSeconds=null;PublishedSourceSeconds=[];PublishedActorSlots=[null,null];PublishedUnavailableReasons=[null,null];PublishedShot=null;
        using var frame=await Task.Run(()=>sequence.SampleStoredClock(elapsed,token),token);
        token.ThrowIfCancellationRequested();ulong current=++serial;
        // Qualify only available slots; blank covers and both upload receipts are published as one state.
        var uploads=Enumerable.Range(0,2).Where(i=>frame.Slots[i] is not null).Select(UploadAsync).ToArray();
        var accepted=await Task.WhenAll(uploads);token.ThrowIfCancellationRequested();
        if(accepted.Any(a=>!a)||current!=serial)throw new InvalidOperationException("Both actor tiles did not accept the shared frame.");
        for(int i=0;i<2;i++)
        {
            tileReasons[i].Text=frame.UnavailableReasons[i]??"Actor pose unavailable.";
            tileShields[i].Visibility=frame.Slots[i] is null?Visibility.Visible:Visibility.Collapsed;
        }
        PublishedTimelineSeconds=frame.TimelineSeconds;PublishedSourceSeconds=frame.SourceSeconds.ToArray();PublishedActorSlots=frame.Slots.Select(s=>(float?)s?.SourceSeconds).ToArray();PublishedUnavailableReasons=frame.UnavailableReasons.ToArray();PublishedShot=frame.Stored?.Shot;PublishedSequence=current;
        status.Text=$"Stored cutscene {frame.TimelineSeconds:0.###} / {sequence.KnownEnd:0.###} s | "+string.Join(" | ",Enumerable.Range(0,2).Select(i=>$"{sequence.Actors[i].Label}: "+(frame.Slots[i] is {} slot?$"{slot.SourceSeconds:0.###} s":frame.UnavailableReasons[i]??"Unavailable")))+StoredStatus(frame.Stored);
        camera.Text=frame.Stored?.Camera?.Describe()??"Stored camera values unavailable for this shot/time.";
        LastFailure=null;pending=false;shield.Visibility=Visibility.Collapsed;
        async Task<bool> UploadAsync(int index){var slot=frame.Slots[index]!;return await upload(index,new(slot.Pose.Revision,current,slot.Pose.Primitives),token);}
    }
    private static string StoredStatus(CinematicTimelinePreview.StoredFrame? stored)=>stored is {} t?$"\n{t.Shot}"+(t.Markers.Length==0?"":$" | {t.Markers}"):"\nShared shot timing unavailable.";
    private void ShowFailure(Exception e){if(disposed)return;LastFailure=e.Message;controller.Pause();pending=true;shield.Visibility=Visibility.Visible;shieldText.Text="Preview unavailable";status.Text=e.Message;camera.Text="Camera values unavailable.";PublishedTimelineSeconds=null;PublishedSourceSeconds=[];PublishedActorSlots=[null,null];PublishedUnavailableReasons=[null,null];PublishedShot=null;}
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();
        try{try{if(initializing&&initialization is {} init)await init;}catch(OperationCanceledException){}catch(Exception error){System.Diagnostics.Debug.WriteLine(error.Message);}finally{await controller.DisposeAsync();}}
        finally{try{foreach(var viewport in viewports)await viewport.DisposeAsync();}finally{closeRegistration.Dispose();lifetime.Dispose();}}
    }
}