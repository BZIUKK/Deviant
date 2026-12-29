using System.Windows;
using Deviant.Formats.Scenes;

namespace Deviant.Desktop;

public partial class SceneView
{
    private void ComponentArrows_Changed(object sender,RoutedEventArgs e)=>RefreshComponentDebugArrows();

    private void ClearComponentDebugArrows(string? status=null)
    {
        if(SceneViewport is not null)SceneViewport.ClearReferenceArrows();
        if(ComponentArrowStatus is not null)
            ComponentArrowStatus.Text=status??(ShowComponentArrows?.IsChecked==true
                ? "Select an exact scene object." : "Debug arrows off.");
    }

    private void RefreshComponentDebugArrows()
    {
        ClearComponentDebugArrows();
        if(ShowComponentArrows?.IsChecked!=true||ComponentArrowStatus is null)return;
        if(componentSource is not { } document||componentInspector is not { } inspector||componentNode is not { } node||
            !ReferenceEquals(section?.Result.Value,document)||section.Result.Revision!=session?.Revision)return;
        // Section metadata alone is not a rendered scene. The overlay belongs to the current scene preview only.
        if(renderSnapshot is not { } rendered||rendered.Revision!=document.Revision||
            lastSuccessfulSceneRenderRequest is { } request&&!ReferenceEquals(request.Section,section))
        {ComponentArrowStatus.Text="Load the scene to display verified spatial references.";return;}
        try
        {
            var arrows=SceneComponentSpatialProjection.Build(document,inspector,node,lifetime.Token);
            ComponentArrowStatus.Text=arrows.Edges.Count==0
                ? "No exact spatial references for this object. See the native reference list."
                : $"{arrows.Edges.Count} verified spatial reference(s); only in-frame, non-coincident arrows."+
                    (arrows.OmittedCount>0?$" {arrows.OmittedCount} beyond the overlay limit.":"");
            SceneViewport.SetReferenceArrows(arrows.Edges);
        }
        catch(OperationCanceledException){ClearComponentDebugArrows("Debug arrows cancelled.");}
        catch(ArgumentException){ClearComponentDebugArrows("Reference arrow source unavailable.");}
    }
}