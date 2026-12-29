using System.Text;
using System.Windows;
using System.Windows.Controls;
using Deviant.Assets;
using Deviant.Formats.Scenes;

namespace Deviant.Desktop;

public sealed record SceneComponentCardRow(SceneComponentCard Card)
{
    public string Label => Card.LightProfile is {} light?$"{light.SubclassTag} v{light.SubclassVersion} (LIGHTABC v25) ({Card.NativeType}/{Card.NativeId})":$"{Card.NativeClassTag?.TrimEnd() ?? "Native entity"}" +
        (Card.NativeClassVersion is { } version ? $" v{version}" : "") + $"  ({Card.NativeType}/{Card.NativeId})";
    public override string ToString() => Label;
}

public sealed record SceneComponentEdgeRow(SceneComponentReference Edge, ResourceIdentity? NavigationTarget)
{
    public string Label => $"{Edge.Field} " +
        (Edge.Reference is { } reference
            ? $"{reference.ResourceType}/{reference.Id}: {Edge.Resolution.Status}"
            : "No reference stored") +
        (Edge.Resolution.Status == ReferenceStatus.Ambiguous ? $" ({Edge.Resolution.Candidates.Count} local matches)" : "");
    public override string ToString() => Label;
}

/// <summary>Selected source-only component cards; never use a model-local mesh as a scene object.</summary>
public partial class SceneView
{
    private SceneSectionDocument? componentSource;
    private SceneComponentInspector? componentInspector;
    private ResourceIdentity? componentNode;

    private void SetComponentInspector(ResourceIdentity? node, ResourceIdentity? preferredEntity = null)
    {
        ClearComponentInspector();
        if (section?.Result.Value is not { } document || section.Result.Revision != session?.Revision)
        { ComponentSelectionStatus.Text = "No current verified scene source."; return; }
        if (!ReferenceEquals(document,componentSource))
        { componentSource = null; componentInspector = null; }
        if (node is null || !document.Hierarchy.Nodes.Any(item => item.Identity == node))
        { ComponentSelectionStatus.Text = "Exact scene node unavailable for this selection."; return; }

        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            componentInspector ??= new SceneComponentInspector(document,lifetime.Token);
            componentSource = document;
            var cards = componentInspector.ReadNode(node,lifetime.Token);
            componentNode = node;
            RefreshComponentEventLinks();
            ComponentSelectionStatus.Text = cards.Count == 0
                ? $"No associated native entities for this node.\n{node.Key}"
                : $"{cards.Count:N0} native component(s)\n{node.Key}";
            var rows = cards.Select(card => new SceneComponentCardRow(card)).ToArray();
            ComponentCards.ItemsSource = rows;
            ComponentCards.SelectedItem = rows.FirstOrDefault(row => row.Card.Identity == preferredEntity) ?? rows.FirstOrDefault();
            RefreshComponentDebugArrows();
        }
        catch (OperationCanceledException) { ClearComponentInspector(); }
        catch (ArgumentException error)
        {
            ClearComponentInspector(releaseSource:true);
            ComponentSelectionStatus.Text = $"Components unavailable: {error.Message}";
        }
    }

    private void ClearComponentInspector(bool releaseSource = false)
    {
        componentNode = null;
        ClearComponentEventLinks();
        ClearComponentDebugArrows();
        if (releaseSource) { componentSource = null; componentInspector = null; }
        if (ComponentCards is null) return;
        ComponentCards.ItemsSource = null;
        ComponentSelectionStatus.Text = "Select an exact scene node.";
        ClearSelectedComponent();
    }

    private void ClearSelectedComponent()
    {
        if (ComponentDetails is null) return;
        ComponentDetails.Text = "";
        ComponentResolvedReferences.ItemsSource = null;
        ComponentUnresolvedReferences.ItemsSource = null;
        OpenComponentTarget.IsEnabled = false;
    }

    private void ComponentCards_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        ClearSelectedComponent();
        if (ComponentCards.SelectedItem is not SceneComponentCardRow row ||
            componentSource is null || !ReferenceEquals(section?.Result.Value,componentSource) ||
            componentNode is null) return;
        var card = row.Card;
        var text = new StringBuilder();
        text.AppendLine(row.Label).AppendLine(card.Identity.Key);
        text.AppendLine($"Source revision: {card.Revision.PhysicalSourceStamp}");
        text.AppendLine($"Entity payload: {card.Frame.PayloadExtent.Offset} + {card.Frame.PayloadExtent.Length}");
        if (card.ClassHeaderExtent is { } header) text.AppendLine($"Class header: {header.Offset} + {header.Length}");
        if (card.Entity is { } entity)
            text.AppendLine($"ENTITY v7 word: 0x{entity.StoredWord:X8}; flag: 0x{entity.StoredFlag:X2} (raw)");
        if (card.RawTransformFlag is { } transform)
            text.AppendLine($"Raw transform flag: 0x{transform:X2}");
        text.AppendLine($"Unknown subclass bytes: {card.UnknownExtent.Offset} + {card.UnknownExtent.Length}");
        if (card.UnknownBytes.Length > 0)
        {
            var preview = card.UnknownBytes.Span[..Math.Min(32,card.UnknownBytes.Length)];
            text.AppendLine(Convert.ToHexString(preview) + (preview.Length < card.UnknownBytes.Length ? " …" : ""));
        }
        if(card.CameraProfile is {} camera)
        {
            text.AppendLine().AppendLine("Stored CAMERA v20 optics, focus and exposure parameters; no inferred units or camera motion:");
            text.AppendLine($"Body {camera.BodyExtent.Offset}+{camera.BodyExtent.Length}; unknown bytes {camera.UnknownExtent.Offset}+{camera.UnknownExtent.Length}");
            foreach(var field in camera.Fields)text.AppendLine($"{field.Name}: {(field.Float is {} f?f.ToString("G9",System.Globalization.CultureInfo.InvariantCulture):$"0x{field.Raw:X}")} (raw 0x{field.Raw:X8}) @ {field.Extent.Offset}");
        }
        if(card.LightProfile is {} light)
        {
            text.AppendLine().AppendLine($"Stored light {light.Name} · {light.SubclassTag} v{light.SubclassVersion} ({(light.SubclassQualified?"qualified":"raw subclass")})");
            text.AppendLine($"Base {light.BaseExtent.Offset}+{light.BaseExtent.Length}; subclass {light.SubclassExtent.Offset}+{light.SubclassExtent.Length}; exact name {light.NameExtent.Offset}+{light.NameExtent.Length}");
            text.AppendLine("Stored light fields; units and rendered appearance not inferred:");
            foreach(var field in light.Fields.Take(160))text.AppendLine($"{field.Name}: {(field.Float is {} f?f.ToString("G9",System.Globalization.CultureInfo.InvariantCulture):$"0x{field.Raw:X}")} (raw 0x{field.Raw:X8}) @ {field.Extent.Offset}");
            text.AppendLine($"Stored reference: {light.Reference.Type}/{light.Reference.Id} @ {light.Reference.Extent.Offset}; unknown bytes {light.UnknownExtent.Offset}+{light.UnknownExtent.Length}");
        }
        foreach(var related in card.ParticleProfiles)
        {
            var particle=related.Profile;text.AppendLine().AppendLine($"{related.Relationship}: {particle.NativeType}/{particle.NativeId} PARTICLE v{particle.Version}");
            text.AppendLine(particle.Identity.Key).AppendLine($"Body {particle.BodyExtent.Offset}+{particle.BodyExtent.Length}; unknown bytes {particle.UnknownExtent.Offset}+{particle.UnknownExtent.Length}");
            text.AppendLine("Stored particle values (units/runtime behavior not inferred):");
            foreach(var field in particle.Fields.Take(128))text.AppendLine($"{field.Name}: {(field.Float is {} f?f.ToString("G9",System.Globalization.CultureInfo.InvariantCulture):$"0x{field.Raw:X}")} (raw 0x{field.Raw:X8}) @ {field.Extent.Offset}");
            if(particle.Fields.Count>128)text.AppendLine($"{particle.Fields.Count-128} additional stored values retained.");
            foreach(var reference in particle.References)text.AppendLine($"{reference.Name}: {reference.Type}/{reference.Id} @ {reference.Extent.Offset}");
            foreach(var block in particle.ShaderBlocks)text.AppendLine($"Opaque shader block 0x{block.NativeObjectOffset:X}: {block.Count} members @ {block.Extent.Offset}+{block.Extent.Length} (not executed/compiled)");
        }
        foreach (var diagnostic in card.Diagnostics) text.AppendLine(diagnostic);
        foreach (var edge in card.References)
        {
            text.AppendLine($"{edge.Field} @ {edge.Extent.Offset} + {edge.Extent.Length}");
            foreach (var candidate in edge.Resolution.Candidates.Take(8)) text.AppendLine(candidate.Key);
            if (edge.Resolution.Candidates.Count > 8)
                text.AppendLine($"… {edge.Resolution.Candidates.Count-8} more local candidates");
        }
        ComponentDetails.Text = text.ToString().TrimEnd();
        var rows = card.References.Select(edge =>
        {
            var target = edge.Resolution is { Status:ReferenceStatus.Unique,Candidates.Count:1 } ? edge.Resolution.Candidates[0] : null;
            return new SceneComponentEdgeRow(edge, CanOpenComponentTarget(target) ? target : null);
        }).ToArray();
        ComponentResolvedReferences.ItemsSource = rows.Where(item => item.Edge.Resolution.Status == ReferenceStatus.Unique).ToArray();
        ComponentUnresolvedReferences.ItemsSource = rows.Where(item => item.Edge.Resolution.Status != ReferenceStatus.Unique).ToArray();
    }

    private bool CanOpenComponentTarget(ResourceIdentity? target)
    {
        if (target is null || section?.Result.Value is not { } document ||
            !ReferenceEquals(componentSource,document) || section.Result.Revision != session?.Revision ||
            target.IndexContentId != document.SourceContainer.IndexContentId ||
            target.Ordinal != document.SourceContainer.Ordinal || target.MemberPath is null) return false;
        return document.Hierarchy.Nodes.Any(node => node.Identity == target) || FindEntityNode(section,target) is not null;
    }

    private void ComponentResolvedReferences_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if (OpenComponentTarget is null) return;
        OpenComponentTarget.IsEnabled = ComponentResolvedReferences.SelectedItem is SceneComponentEdgeRow row &&
            CanOpenComponentTarget(row.NavigationTarget);
    }

    private void OpenComponentTarget_Click(object sender,RoutedEventArgs e)
    {
        // Local exact member navigation only; never cause a foreign or unverified archive load.
        if (ComponentResolvedReferences.SelectedItem is SceneComponentEdgeRow {NavigationTarget:{ } target} &&
            CanOpenComponentTarget(target) && section is { } current)
            TrySelectIdentity(current,target);
    }
}