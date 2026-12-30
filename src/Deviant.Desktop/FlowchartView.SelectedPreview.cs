using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Deviant.Formats.Narrative;
using Deviant.Formats.Textures;

namespace Deviant.Desktop;

public partial class FlowchartView
{
    private readonly FlowchartSelectedPreviewSlot selectedPreview=new();
    private bool chapterPreviewLoading;private long chapterPreviewEpoch;
    private void BeginChapterPreviews(){chapterPreviewEpoch++;chapterPreviewLoading=true;}
    private Image? inspectorImage;
    private TextBlock? inspectorImageStatus;

    private void RetireSelectedPreview()
    {
        // Drop the UI's BitmapSource before releasing the budget reservation.
        if(inspectorImage is not null)inspectorImage.Source=null;
        if(inspectorImageStatus is not null)inspectorImageStatus.Text="Preview not loaded.";
        inspectorImage=null;inspectorImageStatus=null;selectedPreview.Retire();
    }

    private void PreviewVisibilityChanged(object sender,DependencyPropertyChangedEventArgs args)
    {
        if(disposed)return;
        if(!IsVisible)RetireSelectedPreview();
        else if(chart is not null&&selectedNode is not null)ShowInspector(selectedNode);
    }

    private void ShowSelectedPreview(FlowchartMenuDocument current,FlowchartMenuNode node)
    {
        if(node.ThumbnailStatus!=FlowchartThumbnailStatus.Exact||node.ThumbnailBinding is null)
        {
            RetireSelectedPreview();
            if(node.ThumbnailStatus!=FlowchartThumbnailStatus.NotApplicable)
                Inspector.Children.Add(new TextBlock{Text=node.ThumbnailStatus==FlowchartThumbnailStatus.Ambiguous?
                    "Preview unavailable: ambiguous image binding.":"Preview unavailable: no verified image binding.",TextWrapping=TextWrapping.Wrap});
            return;
        }

        if(snapshot is not { } source||selectedMenuBytes is not { } bytes||SelectedPreviewKey.Create(source,current,bytes,node) is not { } key)
        {RetireSelectedPreview();Inspector.Children.Add(new TextBlock{Text="Preview not loaded.",TextWrapping=TextWrapping.Wrap});return;}
        var slot=selectedPreview.Get(key);
        if(slot.State==SelectedPreviewState.Empty)RetireSelectedPreview();

        inspectorImage=new Image{MaxWidth=375,MaxHeight=128,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left,
            Margin=new Thickness(0,7,0,3),Visibility=Visibility.Collapsed};
        inspectorImageStatus=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
        Inspector.Children.Add(inspectorImage);Inspector.Children.Add(inspectorImageStatus);

        if(imageFailures.Contains(node.Id))
        {
            inspectorImageStatus.Text="Preview unsupported by the verified decoder.";return;
        }
        if(!IsVisible)
        {inspectorImageStatus.Text="Preview not loaded.";return;}
        if(chapterPreviewLoading)
        {inspectorImageStatus.Text="Chapter thumbnails loading…";return;}

        byte[]? prefetched=imageHashes.TryGetValue(node.Id,out var hash)&&imageBytes.TryGetValue(hash,out var payload)?payload:null;
        var work=selectedPreview.Request(key,localizationBudget,prefetched is not null,ct=>
        {
            ct.ThrowIfCancellationRequested();
            if(prefetched is not null)return FlowchartSelectedPreviewSlot.FromPrefetchedPng(prefetched);
            var image=new FlowchartThumbnailDecoder().Decode(bytes,current.InputSha256,current.GfxOffset,current.GfxLength,
                current.GfxDescriptorValue,key.CharacterId,key.ClassName,token:ct);
            ct.ThrowIfCancellationRequested();
            return FlowchartSelectedPreviewSlot.FromDecoded(image);
        });
        RenderSelectedPreview(key);
        if(work is not null)_=ObserveSelectedPreviewAsync(key,work);
    }

    private async Task ObserveSelectedPreviewAsync(SelectedPreviewKey key,Task work)
    {
        try{await work;}
        catch(Exception error){System.Diagnostics.Trace.TraceWarning("Selected preview operation: "+error.Message);}
        if(!disposed&&IsVisible&&ReferenceEquals(snapshot,key.Source)&&ReferenceEquals(chart,key.Chart)&&
            ReferenceEquals(selectedMenuBytes,key.MenuBytes)&&selectedNode==key.NodeId)
            RenderSelectedPreview(key);
    }

    private void RenderSelectedPreview(SelectedPreviewKey key)
    {
        if(inspectorImage is null||inspectorImageStatus is null)return;
        var selected=selectedPreview.Get(key);
        inspectorImage.Source=selected.Image;inspectorImage.Visibility=selected.Image is null?Visibility.Collapsed:Visibility.Visible;
        inspectorImageStatus.Text=selected.State switch
        {
            SelectedPreviewState.Loading=>"Loading selected checkpoint preview…",
            SelectedPreviewState.Ready=>"Verified local checkpoint preview.",
            SelectedPreviewState.Unsupported=>"Preview unsupported by the verified decoder.",
            SelectedPreviewState.Failed=>"Preview decoding failed.",
            SelectedPreviewState.MemoryUnavailable=>"Preview exceeds the available asset memory budget.",
            _=>"Preview not loaded."
        };
    }
}
