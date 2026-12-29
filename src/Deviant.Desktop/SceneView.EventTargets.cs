using System.Numerics;
using System.Windows;
using Deviant.Assets;
using Deviant.Browser;
using Deviant.Formats.Scenes;

namespace Deviant.Desktop;

public partial class SceneView
{
    private void EventTargetOrigins_Changed(object sender,RoutedEventArgs e) => RefreshEventTargetOrigins();

    private void ClearEventTargetOrigins(string? status=null)
    {
        if (SceneViewport is not null) SceneViewport.ClearEventTargetOrigins();
        if (EventTargetOriginStatus is not null)
            EventTargetOriginStatus.Text=status??"Stored target origins off.";
    }

    private void RefreshEventTargetOrigins()
    {
        ClearEventTargetOrigins();
        if (ShowEventTargetOrigins?.IsChecked!=true || EventTargetOriginStatus is null) return;
        if (sceneEventsActive || renderLoadingActive || sectionLoadingActive ||
            eventDocument is not {} doc || eventInspection is not {} inspection || section is not {} current ||
            !ReferenceEquals(current.Result.Value,doc) || session?.Revision!=doc.Revision ||
            SceneEventRows.SelectedItem is not EventRow row)
        { EventTargetOriginStatus.Text="Select an event in the current scene."; return; }
        if (renderSnapshot is not {} rendered || lastSuccessfulSceneRenderRequest is not {} request ||
            !ReferenceEquals(request.Section,current) || !ReferenceEquals(request.Section.Result.Value,doc) ||
            request.Scope!=SceneRenderScope.Scene || rendered.Revision!=doc.Revision ||
            rendered.IncompletePreviewReason is not null || rendered.HasSkippedGeometry || rendered.Occurrences.Count==0)
        { EventTargetOriginStatus.Text="Load a complete whole-scene preview to show stored target origins."; return; }
        var selected=(SceneEventTargets.SelectedItem as EventTargetRow)?.Value;
        var markers=BuildEventTargetOrigins(doc,inspection,row.Value,selected,rendered.Region);
        if (!SceneViewport.SetEventTargetOrigins(rendered,markers))
        { EventTargetOriginStatus.Text="Current viewport source unavailable."; return; }
        EventTargetOriginStatus.Text=markers.Count==0
            ? "No qualified root target origins in the loaded scene bounds."
            : $"{markers.Count} stored target origin(s), at most {SceneEventTargetOverlay.MaximumMarkers}; in-frame only. No mesh, live visibility or activation inferred.";
    }

    internal static IReadOnlyList<StoredEventTargetOrigin> BuildEventTargetOrigins(SceneSectionDocument doc,
        SceneEventInspection inspection,SceneEventInspectionRow row,SceneEventTarget? selected,GeometryBounds bounds)
    {
        if (inspection.Revision!=doc.Revision || inspection.Container!=doc.SourceContainer ||
            doc.Hierarchy.Revision!=doc.Revision || doc.Hierarchy.Container!=doc.SourceContainer ||
            row.Frame.Revision!=doc.Revision || !Local(row.Frame.Identity) ||
            !inspection.Frames.Any(f=>ReferenceEquals(f,row.Frame)) || !inspection.Events.Any(e=>ReferenceEquals(e,row)) ||
            !Finite(bounds.Minimum)||!Finite(bounds.Maximum)||
            bounds.Minimum.X>bounds.Maximum.X||bounds.Minimum.Y>bounds.Maximum.Y||bounds.Minimum.Z>bounds.Maximum.Z) return [];
        var nodes=doc.Hierarchy.Nodes.GroupBy(n=>n.Identity).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var roots=doc.Hierarchy.Roots.GroupBy(root=>root).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
        var seen=new HashSet<(ResourceIdentity,ResourceIdentity)>();
        var output=new List<StoredEventTargetOrigin>();
        var ordered=selected is not null && row.Targets.Any(t=>ReferenceEquals(t,selected))
            ? new[]{selected}.Concat(row.Targets.Where(t=>!ReferenceEquals(t,selected))) : row.Targets;
        foreach (var t in ordered)
        {
            if (output.Count>=SceneEventTargetOverlay.MaximumMarkers) break;
            if (t.Entity is not {} entity || t.Node is not {} id ||
                t.Resolution is not { Status:ReferenceStatus.Unique,Candidates.Count:1 } || t.Resolution.Candidates[0]!=entity ||
                t.NodeResolution is not { Status:ReferenceStatus.Unique,Candidates.Count:1 } || t.NodeResolution.Candidates[0]!=id ||
                !Local(entity) || !Local(id) || !nodes.TryGetValue(id,out var node) ||
                node.ParentIdentity is not null || node.Record.Revision!=doc.Revision ||
                !roots.Contains(id) || node.TransformStatus!=SceneTransformStatus.Available ||
                node.WorldTransform is null || !SceneTransformMath.TryRead(node.WorldTransform,out var matrix) ||
                matrix.M14!=0 || matrix.M24!=0 || matrix.M34!=0 || matrix.M44!=1 ||
                !Finite(matrix.Translation)) continue;
            var p=matrix.Translation;
            if (p.X<bounds.Minimum.X||p.X>bounds.Maximum.X||p.Y<bounds.Minimum.Y||p.Y>bounds.Maximum.Y||
                p.Z<bounds.Minimum.Z||p.Z>bounds.Maximum.Z||!seen.Add((entity,id))) continue;
            var name=row.Event.Name.Length>55 ? row.Event.Name[..55]+"..." : row.Event.Name;
            output.Add(new(id,entity,p,$"Stored target {t.Reference.Type}/{t.Reference.Id} | {name}",ReferenceEquals(t,selected)));
        }
        return output.AsReadOnly();
        bool Local(ResourceIdentity id)=>id.IndexContentId==doc.SourceContainer.IndexContentId &&
            id.Ordinal==doc.SourceContainer.Ordinal && id.MemberPath is not null;
        static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    }
}