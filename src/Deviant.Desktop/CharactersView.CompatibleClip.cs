using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class CharactersView
{
    private Func<AssetDescriptor,CharacterModelBindingResult,CharacterMeshLodBinding,CancellationToken,Task>? compatibleClipProvider;
    public Func<AssetDescriptor,CharacterModelBindingResult,CharacterMeshLodBinding,CancellationToken,Task>? CompatibleClipProvider
    {
        get => compatibleClipProvider;
        set { compatibleClipProvider=value;RefreshCompatibleClipAvailability(); }
    }
    private bool CanLoadCompatibleClip => compatibleClipProvider is not null && CanImportPoseSelection;
    private void RefreshCompatibleClipAvailability()
    {
        if(CompatibleClipButton is null)return;
        CompatibleClipButton.Visibility=CanLoadCompatibleClip?Visibility.Visible:Visibility.Collapsed;
        CompatibleClipButton.IsEnabled=CanLoadCompatibleClip && previewCancellation is null && exportCancellation is null;
    }
    public void SetCompatibleClipExportState(bool active)
    {
        if(ExportFbxButton is not null)ExportFbxButton.Content=active?"Export animated FBX":"Export FBX";
    }
    private void CompatibleClipClicked(object sender,RoutedEventArgs e)
    {
        if(!CanLoadCompatibleClip||SelectedDescriptor is not {} selected||modelBinding is not {} binding||
            SelectedModelLod is not {} detail||compatibleClipProvider is not {} provider)return;
        _=PreviewSelectedWithProviderAsync(CancellationToken.None,(descriptor,token)=>
        {
            if(!ReferenceEquals(descriptor,selected)||!ReferenceEquals(binding,modelBinding)||!ReferenceEquals(detail,SelectedModelLod))
                throw new OperationCanceledException(token);
            return provider(selected,binding,detail,token);
        });
    }
}
