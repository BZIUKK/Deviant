using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class AnimationPlaybackView : UserControl, IAsyncDisposable
{
    private AnimationPlaybackController? controller;
    private bool refreshing,ownerMotionOnly;
    private AuthoredCinematicSegment? segment;
    private CinematicTimelinePreview? timeline;
    private bool? explicitInPlace;
    private long generation;
    public AnimationPlaybackView() { InitializeComponent(); IsVisibleChanged += VisibilityChanged; }
    public event EventHandler<Exception>? PlaybackFailed;
    public async Task SetClipAsync(double duration, Func<double, bool, CancellationToken, Task> update,bool ownerOnly=false,AuthoredCinematicSegment? storedSegment=null,CinematicTimelinePreview? storedTimeline=null)
    {
        long request = ++generation;
        await ClearCoreAsync();
        if (request != generation) {storedTimeline?.Dispose();return;}
        ownerMotionOnly=ownerOnly;segment=storedSegment;timeline=storedTimeline;
        // No controller is attached while applying an automatic default.
        InPlaceToggle.IsChecked=explicitInPlace??!ownerMotionOnly;
        RefreshOwnerMotionHint();
        var candidate = new AnimationPlaybackController(Dispatcher, duration, update); controller = candidate;
        candidate.Changed += PlaybackChanged; candidate.Failed += Failed;
        candidate.Loop = LoopToggle.IsChecked == true; candidate.InPlace = InPlaceToggle.IsChecked == true;
        if (SpeedSelect.SelectedItem is ComboBoxItem { Tag: string speed })
            candidate.SetSpeed(double.Parse(speed, CultureInfo.InvariantCulture));
        PositionSlider.Maximum = duration; PositionSlider.IsEnabled = PlayButton.IsEnabled = true; Refresh();
        try { await candidate.SeekAsync(0); }
        catch
        {
            if (ReferenceEquals(controller, candidate)) { ++generation; await ClearCoreAsync(); }
            throw;
        }
    }
    internal double PauseAndGetPosition() { controller?.Pause(); return controller?.Position ?? 0; }
    internal Task RestorePausedPositionAsync(double seconds) => controller is {} current ? current.SeekAsync(Math.Clamp(seconds,0,current.Duration)) : Task.CompletedTask;
    private void PlayClicked(object sender, RoutedEventArgs args)
    { if (controller is null) return; if (controller.IsPlaying) controller.Pause(); else controller.Play(); }
    private void PlaybackChanged(object? sender, EventArgs args) => Refresh();
    private void Failed(object? sender, Exception error) => PlaybackFailed?.Invoke(this, error);
    private void Refresh()
    {
        if (controller is null) return; refreshing = true;
        try
        {
            if(!controller.FramePending)PositionSlider.Value = controller.PublishedPosition; PlayButton.Content = controller.IsPlaying ? "Pause" : "Play";
            TimeText.Text = segment is {} s
                ? $"Cutscene {s.TimelineStart+controller.PublishedPosition:0.###} / {s.TimelineEnd:0.###} s (source {s.SourceSeconds(controller.PublishedPosition):0.###} s)"
                : $"{TimeSpan.FromSeconds(controller.PublishedPosition):m\\:ss} / {TimeSpan.FromSeconds(controller.Duration):m\\:ss}";
            TimelineText.Visibility=segment is null?Visibility.Collapsed:Visibility.Visible;
            CameraValuesPanel.Visibility=timeline is null||segment is null?Visibility.Collapsed:Visibility.Visible;
            if(controller.FramePending&&segment is not null){TimeText.Text="Updating preview...";TimelineText.Text="Seeking stored action; pose not yet published.";CameraValuesText.Text="Seeking; camera values not yet published.";}
            else if(timeline is {} context&&segment is {} aligned)
            {
                var frame=context.Sample(aligned,controller.PublishedPosition);
                CameraValuesText.Text=frame.Camera?.Describe()??"Stored camera values unavailable for this shot/time.";
                TimelineText.Text=$"{context.Name} | {frame.Shot}"+(frame.Markers.Length==0?"":$"\n{frame.Markers}")+"\nNominal stored timing; placement and runtime choices unresolved.";
            }
            else if(segment is not null)TimelineText.Text="Shared timeline unavailable; isolated animation timing only.";
            TimeText.ToolTip=segment is null?null:"Stored forward segment on one isolated model; scene placement/synchronization unverified. Export is the full source clip.";
        }
        finally { refreshing = false; }
    }
    private async void PositionChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (refreshing || controller is null) return;
        var current = controller; long selected = generation;
        try { await current.SeekAsync(args.NewValue); if (selected == generation) Refresh(); }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (selected == generation) PlaybackFailed?.Invoke(this, error); }
    }
    private void RefreshOwnerMotionHint()
    {
        if(OwnerMotionHint is null)return;
        OwnerMotionHint.Visibility=ownerMotionOnly?Visibility.Visible:Visibility.Collapsed;
        OwnerMotionHint.Text=!ownerMotionOnly?"":InPlaceToggle.IsChecked==true
            ?"Only this clip's stored root transform moves. In place hides that movement."
            :"Only this clip's stored root transform moves. In place is off to show that movement.";
    }
    private async void OptionsChanged(object sender, RoutedEventArgs args)
    {
        if (controller is not {} current) return;
        if(ReferenceEquals(sender,InPlaceToggle))explicitInPlace=InPlaceToggle.IsChecked==true;
        current.Loop = LoopToggle.IsChecked == true; current.InPlace = InPlaceToggle.IsChecked == true;
        RefreshOwnerMotionHint();
        long selected=generation;
        try { await current.SeekAsync(current.Position); } catch (OperationCanceledException) { }
        catch (Exception error) { if(selected==generation&&ReferenceEquals(controller,current))PlaybackFailed?.Invoke(this,error); }
    }
    private void SpeedChanged(object sender, SelectionChangedEventArgs args)
    { if (controller is not null && SpeedSelect.SelectedItem is ComboBoxItem { Tag: string value }) controller.SetSpeed(double.Parse(value, CultureInfo.InvariantCulture)); }
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    { if (!IsVisible) controller?.Pause(); }
    public async Task ClearAsync()
    {
        ++generation; await ClearCoreAsync();
    }
    private async Task ClearCoreAsync()
    {
        var previous = controller; controller = null;
        if (previous is not null) { previous.Changed -= PlaybackChanged; previous.Failed -= Failed; await previous.DisposeAsync(); }
        if (controller is not null) return;
        ownerMotionOnly=false;segment=null;timeline?.Dispose();timeline=null;TimelineText.Visibility=Visibility.Collapsed;CameraValuesPanel.Visibility=Visibility.Collapsed;CameraValuesPanel.IsExpanded=false;CameraValuesText.Text="";TimeText.ToolTip=null;RefreshOwnerMotionHint();
        refreshing = true;
        try { PositionSlider.IsEnabled = PlayButton.IsEnabled = false; PositionSlider.Value = 0; PlayButton.Content = "Play"; TimeText.Text = "0:00 / 0:00"; }
        finally { refreshing = false; }
    }
    public async ValueTask DisposeAsync() { IsVisibleChanged -= VisibilityChanged; await ClearAsync(); }
}
