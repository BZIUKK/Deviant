using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Core;
using Deviant.Formats.Animation;

namespace Deviant.Desktop;

public partial class AnimationEventInspectionView : UserControl
{
    private ArchiveSnapshot? snapshot;
    private ResourceIdentity? identity;
    private CancellationTokenSource? cancellation;
    private AnimationEventDocument? document;
    private long generation;

    public AnimationEventInspectionView() => InitializeComponent();

    public void Bind(ArchiveSnapshot? source, ResourceIdentity? selected)
    {
        if (ReferenceEquals(snapshot,source) && identity == selected) return;
        Cancel();
        snapshot=source; identity=selected; document=null;
        EventRows.ItemsSource=null; NativeOrder.IsEnabled=false; NativeOrder.IsChecked=false;
        LoadEvents.IsEnabled=source is not null && selected is not null;
        EventStatus.Text=LoadEvents.IsEnabled ? "Load the selected animation's explicit archive event reference." : "Select an animation.";
    }

    public void Cancel()
    {
        ++generation;
        if (cancellation is not null) { cancellation.Cancel(); EventStatus.Text = "Cancelled."; }
        cancellation=null;
        LoadEvents.IsEnabled=snapshot is not null && identity is not null;
    }

    private async void LoadEvents_Click(object sender, RoutedEventArgs args)
    {
        Cancel();
        var source=snapshot;var selected=identity;
        if(source is null||selected is null)return;
        var own=cancellation=new CancellationTokenSource();
        var current=generation;
        LoadEvents.IsEnabled=false; NativeOrder.IsEnabled=false; EventRows.ItemsSource=null; document=null;
        EventStatus.Text="Reading related events.";
        try
        {
            var result=await Task.Run(()=>new AnimationEventInspector().ReadAsync(source,selected,own.Token),own.Token);
            if(own.IsCancellationRequested||current!=generation||!ReferenceEquals(source,snapshot)||selected!=identity)return;
            document=result.Document;
            EventStatus.Text=document is null ? result.Message :
                $"Resource {result.Target?.Ordinal}: {document.StoredRecords.Count:N0} records, {document.StringEntries.Count:N0} opaque string entries. {result.Message}";
            NativeOrder.IsEnabled=document is not null;
            UpdateRows();
        }
        catch(OperationCanceledException){if(current==generation)EventStatus.Text="Cancelled.";}
        catch(Exception error){if(current==generation)EventStatus.Text=error.Message;}
        finally
        {
            if(current==generation){LoadEvents.IsEnabled=true;cancellation=null;}
            own.Dispose();
        }
    }
    private void OrderChanged(object sender,RoutedEventArgs args)=>UpdateRows();
    private void UpdateRows()
    {
        if(EventRows is not null)
            EventRows.ItemsSource=NativeOrder?.IsChecked==true?document?.NativeOrderedRecords:document?.StoredRecords;
    }
}
