using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

/// <summary>Separately framed, isolated actor tiles. Never composes scene placement.</summary>
public sealed class CutsceneSequencePreviewWindow : Window,IAsyncDisposable
{
    private readonly CinematicSequenceSession sequence;
    private readonly AssetViewport[] viewports;
    private readonly Func<int,RenderAssetSnapshot,CancellationToken,Task> load;
    private readonly Func<int,ViewportPoseFrame,CancellationToken,Task<bool>> upload;
    private readonly CancellationTokenSource lifetime;
    private readonly CancellationTokenRegistration closeRegistration;
    private readonly AnimationPlaybackController controller;
    private readonly Slider slider;
    private readonly Button play;
    private readonly Border shield;
    private readonly Grid coverage;
    private int shownAlternateCount;
    private readonly Border[] tileShields;
    private readonly TextBlock[] tileReasons;
    private readonly TextBlock status,shieldText,camera;
    private bool refreshing,initializing,disposed,pending=true;
    private ulong serial;
    private Task? initialization;
    public bool PublicationPending=>pending;
    public bool ActorTilesBlank=>Enumerable.Range(0,viewports.Length).All(TileIsBlank);
    public bool TileIsBlank(int index)=>shield.Visibility==Visibility.Visible||tileShields[index].Visibility==Visibility.Visible;
    public double? PublishedTimelineSeconds {get;private set;}
    public IReadOnlyList<float> PublishedSourceSeconds {get;private set;}=[];
    public IReadOnlyList<float?> PublishedActorSlots {get;private set;}=[];
    public IReadOnlyList<ResourceIdentity?> PublishedActorClips {get;private set;}=[];
    public IReadOnlyList<int?> PublishedActorActions {get;private set;}=[];
    public IReadOnlyList<string?> PublishedUnavailableReasons {get;private set;}=[];
    public string? PublishedShot {get;private set;}
    public string? LastFailure {get;private set;}
    public ulong PublishedSequence {get;private set;}
    public CutsceneSequencePreviewWindow(CinematicSequenceSession sequence,AssetViewportService? service,CancellationToken token=default,
        Func<int,RenderAssetSnapshot,CancellationToken,Task>? loadOverride=null,Func<int,ViewportPoseFrame,CancellationToken,Task<bool>>? uploadOverride=null)
    {
        this.sequence=sequence??throw new ArgumentNullException(nameof(sequence));if(sequence.Actors.Count is <2 or >3)throw new ArgumentException("Two or three qualified actor sessions required.",nameof(sequence));
        viewports=Enumerable.Range(0,sequence.Actors.Count).Select(_=>new AssetViewport()).ToArray();tileShields=new Border[viewports.Length];tileReasons=new TextBlock[viewports.Length];
        if(service is null&&(loadOverride is null||uploadOverride is null))throw new ArgumentNullException(nameof(service));
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        load=loadOverride??((i,s,ct)=>viewports[i].LoadSnapshotAsync(s,ct));upload=uploadOverride??((i,p,ct)=>viewports[i].UpdatePoseAsync(p,ct));
        Title=$"Cutscene preview - {sequence.Name}";Width=sequence.Actors.Count==3?1420:1150;Height=740;MinWidth=760;MinHeight=520;WindowStartupLocation=WindowStartupLocation.CenterOwner;ThemePalette.ApplyWindow(this);
        var root=new DockPanel{Margin=new Thickness(12)};root.SetResourceReference(Panel.BackgroundProperty,"WindowBackground");Content=root;
        var head=new StackPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        head.Children.Add(new TextBlock{Text=sequence.Name,FontSize=21,FontWeight=FontWeights.SemiBold});
        head.Children.Add(new TextBlock{Text=$"{sequence.Actors.Count} qualified character roles in one common interval ({sequence.Start:0.###}–{sequence.End:0.###} s). Separately framed source models, not scene placement or full cutscene playback.",TextWrapping=TextWrapping.Wrap});
        var footer=new StackPanel{Margin=new Thickness(0,8,0,0)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        play=new Button{Content="Play",IsEnabled=false,HorizontalAlignment=HorizontalAlignment.Left};footer.Children.Add(play);
        slider=new Slider{Maximum=sequence.KnownDuration,Minimum=0,IsEnabled=false};footer.Children.Add(slider);
        coverage=new Grid{Height=7,Margin=new Thickness(0,0,0,4)};coverage.SetResourceReference(Panel.BackgroundProperty,"ControlBackground");
        RefreshCoverage();footer.Children.Add(coverage);
        footer.Children.Add(new TextBlock{Text=(sequence.HasStoredClock?$"Known stored clock {sequence.KnownStart:0.###}-{sequence.KnownEnd:0.###} s"+(sequence.UnspecifiedEnds>0?$"; {sequence.UnspecifiedEnds} stored action end(s) unspecified.":"."):"Stored clock extent unavailable; showing verified overlap only.")+" Solid: all displayed roles. Light: partial roles. Unshaded: not yet qualified or unresolved. Exact clips load on demand; no inferred blends.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
        status=new TextBlock{Text="Preparing exact actor poses…",TextWrapping=TextWrapping.Wrap};footer.Children.Add(status);
        camera=new TextBlock{TextWrapping=TextWrapping.Wrap};footer.Children.Add(new Expander{Header="Stored camera values",IsExpanded=false,Content=camera});
        var grid=new Grid();for(int i=0;i<viewports.Length;i++)grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});root.Children.Add(grid);
        for(int i=0;i<viewports.Length;i++)
        {
            if(service is not null)viewports[i].SetService(service);
            var tile=new DockPanel{Margin=new Thickness(i==0?0:5,0,i==viewports.Length-1?0:5,0)};Grid.SetColumn(tile,i);grid.Children.Add(tile);
            var label=new TextBlock{Text=sequence.Actors[i].Label+" (isolated)",FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,5)};DockPanel.SetDock(label,Dock.Top);tile.Children.Add(label);var tileGrid=new Grid();tileGrid.Children.Add(viewports[i]);
            tileReasons[i]=new TextBlock{TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(24)};
            tileShields[i]=new Border{Child=tileReasons[i],Visibility=Visibility.Visible};tileShields[i].SetResourceReference(Border.BackgroundProperty,"WindowBackground");tileGrid.Children.Add(tileShields[i]);tile.Children.Add(tileGrid);
        }
        shieldText=new TextBlock{Text="Preparing actor frames…",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        shield=new Border{Child=shieldText,Visibility=Visibility.Visible};shield.SetResourceReference(Border.BackgroundProperty,"WindowBackground");Grid.SetColumnSpan(shield,viewports.Length);grid.Children.Add(shield);
        controller=new AnimationPlaybackController(Dispatcher,sequence.KnownDuration,UpdateFrameAsync){Loop=false};
        controller.Changed+=(_,_)=>{if(disposed)return;refreshing=true;try{if(!controller.FramePending)slider.Value=controller.PublishedPosition;play.Content=controller.IsPlaying?"Pause":"Play";}finally{refreshing=false;}};
        controller.Failed+=(_,error)=>ShowFailure(error);
        slider.ValueChanged+=async(_,e)=>{if(refreshing||!slider.IsEnabled)return;try{await SeekAsync(e.NewValue);}catch(OperationCanceledException){}catch(Exception error){ShowFailure(error);}};
        play.Click+=(_,_)=>{if(controller.IsPlaying)controller.Pause();else controller.Play();};
        Loaded+=async(_,_)=>{try{await InitializeAsync();}catch(OperationCanceledException){}catch(Exception error){ShowFailure(error);}};
        Closing+=(_,_)=>{if(!disposed)lifetime.Cancel();};
        closeRegistration=token.Register(()=>Dispatcher.BeginInvoke(()=>{if(!disposed&&IsVisible)Close();}));
    }
    private void RefreshCoverage()
    {
        coverage.Children.Clear();coverage.ColumnDefinitions.Clear();
        var primary=sequence.RoleCoverage;var alternate=sequence.VerifiedAlternateCoverage;
        var points=primary.SelectMany(s=>new[]{s.Start,s.End}).Concat(alternate.SelectMany(s=>new[]{s.Start,s.End})).Append(sequence.KnownStart).Append(sequence.KnownEnd).Distinct().Order().ToArray();
        for(int n=0;n+1<points.Length;n++)
        {
            double at=points[n],width=points[n+1]-at;if(width<=0)continue;
            var initial=primary.FirstOrDefault(s=>s.Start<=at&&at<s.End);var active=new bool[viewports.Length];
            if(initial is not null){active[0]=initial.FirstAction is not null;active[1]=initial.SecondAction is not null;if(active.Length==3)active[2]=initial.ThirdAction is not null;}
            foreach(var s in alternate.Where(s=>s.Start<=at&&at<s.End))active[s.ActorIndex]=true;
            int verified=active.Count(a=>a),col=coverage.ColumnDefinitions.Count;coverage.ColumnDefinitions.Add(new(){Width=new GridLength(width,GridUnitType.Star)});
            if(verified>0){var shade=new Border{Opacity=verified==viewports.Length?1:.25+.5*verified/viewports.Length};shade.SetResourceReference(Border.BackgroundProperty,"AccentBrush");Grid.SetColumn(shade,col);coverage.Children.Add(shade);}
        }
        shownAlternateCount=sequence.VerifiedAlternateActionCount;
    }
    public Task InitializeAsync()=>initialization??=InitializeCoreAsync();
    private async Task InitializeCoreAsync()
    {
        initializing=true;
        try{for(int i=0;i<viewports.Length;i++)await load(i,sequence.Actors[i].Model,lifetime.Token);await controller.SeekAsync(sequence.Start-sequence.KnownStart);lifetime.Token.ThrowIfCancellationRequested();slider.IsEnabled=play.IsEnabled=true;}
        finally{initializing=false;}
    }
    public Task SeekAsync(double elapsed)=>controller.SeekAsync(elapsed);
    private async Task UpdateFrameAsync(double elapsed,bool _,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);token=linked.Token;
        pending=true;shield.Visibility=Visibility.Visible;shieldText.Text="Preparing actor frames…";status.Text="Updating synchronized preview…";camera.Text="Camera values pending.";
        PublishedTimelineSeconds=null;PublishedSourceSeconds=[];PublishedActorSlots=new float?[viewports.Length];PublishedActorClips=new ResourceIdentity?[viewports.Length];PublishedActorActions=new int?[viewports.Length];PublishedUnavailableReasons=new string?[viewports.Length];PublishedShot=null;
        using var frame=await Task.Run(()=>sequence.SampleStoredClockAsync(elapsed,token),token);
        token.ThrowIfCancellationRequested();ulong current=++serial;
        // Qualify only available slots; blank covers and all upload receipts are published as one state.
        var uploads=Enumerable.Range(0,viewports.Length).Where(i=>frame.Slots[i] is not null).Select(UploadAsync).ToArray();
        var accepted=await Task.WhenAll(uploads);token.ThrowIfCancellationRequested();
        if(accepted.Any(a=>!a)||current!=serial)throw new InvalidOperationException("Not all actor tiles accepted the shared frame.");
        for(int i=0;i<viewports.Length;i++)
        {
            tileReasons[i].Text=frame.UnavailableReasons[i]??"Actor pose unavailable.";
            tileShields[i].Visibility=frame.Slots[i] is null?Visibility.Visible:Visibility.Collapsed;
        }
        PublishedTimelineSeconds=frame.TimelineSeconds;PublishedSourceSeconds=frame.SourceSeconds.ToArray();PublishedActorSlots=frame.Slots.Select(s=>(float?)s?.SourceSeconds).ToArray();PublishedActorClips=frame.Slots.Select(s=>s?.Clip).ToArray();PublishedActorActions=frame.Slots.Select(s=>(int?)s?.ActionIndex).ToArray();PublishedUnavailableReasons=frame.UnavailableReasons.ToArray();PublishedShot=frame.Stored?.Shot;PublishedSequence=current;
        status.Text=$"Stored cutscene {frame.TimelineSeconds:0.###} / {sequence.KnownEnd:0.###} s | "+string.Join(" | ",Enumerable.Range(0,viewports.Length).Select(i=>$"{sequence.Actors[i].Label}: "+(frame.Slots[i] is {} slot?$"{slot.SourceSeconds:0.###} s":frame.UnavailableReasons[i]??"Unavailable")))+StoredStatus(frame.Stored);
        camera.Text=frame.Stored?.Camera?.Describe()??"Stored camera values unavailable for this shot/time.";
        if(shownAlternateCount!=sequence.VerifiedAlternateActionCount)RefreshCoverage();
        LastFailure=null;pending=false;shield.Visibility=Visibility.Collapsed;
        async Task<bool> UploadAsync(int index){var slot=frame.Slots[index]!;return await upload(index,new(slot.Pose.Revision,current,slot.Pose.Primitives),token);}
    }
    private static string StoredStatus(CinematicTimelinePreview.StoredFrame? stored)=>stored is {} t?$"\n{t.Shot}"+(t.Markers.Length==0?"":$" | {t.Markers}"):"\nShared shot timing unavailable.";
    private void ShowFailure(Exception e){if(disposed)return;LastFailure=e.Message;controller.Pause();pending=true;shield.Visibility=Visibility.Visible;shieldText.Text="Preview unavailable";status.Text=e.Message;camera.Text="Camera values unavailable.";PublishedTimelineSeconds=null;PublishedSourceSeconds=[];PublishedActorSlots=new float?[viewports.Length];PublishedActorClips=new ResourceIdentity?[viewports.Length];PublishedActorActions=new int?[viewports.Length];PublishedUnavailableReasons=new string?[viewports.Length];PublishedShot=null;}
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;lifetime.Cancel();
        try{try{if(initializing&&initialization is {} init)await init;}catch(OperationCanceledException){}catch(Exception error){System.Diagnostics.Debug.WriteLine(error.Message);}finally{await controller.DisposeAsync();}}
        finally{try{foreach(var viewport in viewports)await viewport.DisposeAsync();}finally{closeRegistration.Dispose();lifetime.Dispose();}}
    }
}