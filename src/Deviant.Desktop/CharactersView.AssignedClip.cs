using Deviant.Assets;
using Deviant.Browser;

namespace Deviant.Desktop;

public partial class CharactersView
{
    // The named animation route already has an exact model identity. Do not run the asynchronous
    // character-group variant picker, which can select another variant or publish after the handoff.
    internal void SelectExactAssignedSource(ResourceIdentity rig)
    {
        var matches=rows.Where(row=>row.Descriptor.Identity==rig).Take(2).ToArray();
        if(matches.Length!=1)throw new InvalidOperationException("The exact assigned source model entry is missing or ambiguous.");
        variantCancellation?.Cancel();
        SetSearchQuery("",notify:false);
        clearing=true;
        try
        {
            Entries.SelectedItem=matches[0];Entries.ScrollIntoView(matches[0]);
            focusedEntrySelection=matches[0].Descriptor;variantSelection=null;
            CharacterVariants.ItemsSource=null;VariantsPanel.Visibility=System.Windows.Visibility.Collapsed;
        }
        finally {clearing=false;}
        CancelPreview();ClearModelBinding();ShowSelection();
        SelectedResourceChanged?.Invoke(this,EventArgs.Empty);
    }

    internal void SelectExactAssignedModelContext(ResourceIdentity catalog,ResourceIdentity rig)
    {
        if(SelectedIdentity!=rig)throw new InvalidOperationException("The selected source rig changed.");
        var matches=(ModelContexts.ItemsSource as IEnumerable<ModelContextRow>??[])
            .Where(row=>row.Binding.CatalogIdentity==catalog&&row.Binding.SelectedIdentity==rig&&row.Binding.Diagnostic is null).Take(2).ToArray();
        if(matches.Length!=1)throw new InvalidOperationException("The exact assigned model catalog context is missing or ambiguous.");
        ModelContexts.SelectedItem=matches[0];
        if(ModelBinding!=matches[0].Binding||SelectedModelLod is not {Selection:not null,Diagnostic:null,MeshDataResolution.Status:ReferenceStatus.Unique})
            throw new InvalidOperationException("The exact assigned model has an unsupported detail level.");
    }
    internal Task PreviewAssignedClipAsync(Func<AssetDescriptor,CancellationToken,Task> provider,CancellationToken token)=>
        PreviewSelectedWithProviderAsync(token,provider);
    internal string AssignedPreviewStatus=>PreviewStatus.Text;
    internal string AssignedExportStatus=>ExportStatus.Text;
    internal Task ExportAssignedClipAsync(CancellationToken token){LastExportFailure=null;return StartExportAsync(token);}
}
