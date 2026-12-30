namespace Deviant.Formats.Narrative;

/// <summary>Authored menu topology, not a claim that a gameplay route is reachable.</summary>
public sealed record FlowchartMenuDocument(
    string MenuName, string ChapterClass, int ConstructorMethod, int ContentStringIndex,
    int GfxOffset, int GfxLength, int AbcOffset, int AbcLength, int ConstructorOffset,
    string InputSha256, string ContentSha256, FlowchartXmlElement Data,
    IReadOnlyList<FlowchartMenuNode> Nodes, IReadOnlyList<FlowchartMenuLink> Links)
{
    // Variable descriptor scalar observed in authored menus; semantic name not yet qualified.
    public uint GfxDescriptorValue { get; init; }
    public int ChartIndex { get; init; }
    public int ChartCount { get; init; } = 1;
    public string? Character { get; init; }
    public string? NextCharacterLabel { get; init; }
    /// <summary>Authored local state propagation, separate from story traversal edges.</summary>
    public IReadOnlyList<FlowchartStateDependency> StateDependencies { get; init; } = [];
}

/// <summary>Namespace-qualified names, optional attributes and nested elements are retained.</summary>
public sealed record FlowchartXmlElement(string Name, IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<FlowchartXmlElement> Children, string Text);

public sealed record FlowchartMenuNode(string Id, string Type, double? X, double? Y, double? Z,
    string? Label, string? Variable, string? Parent, FlowchartXmlElement Authored)
{
    public bool HasAuthoredPosition => X.HasValue && Y.HasValue && Z.HasValue;
    public string? LocalizationKey { get; init; }
    public FlowchartThumbnailStatus ThumbnailStatus { get; init; }
    public FlowchartThumbnailBinding? ThumbnailBinding { get; init; }
}

/// <summary>Exact authored local GFx class association only; no pixel content.</summary>
public sealed record FlowchartThumbnailBinding(ushort CharacterId, string ClassName);
public enum FlowchartThumbnailStatus { NotApplicable, Missing, Ambiguous, Exact }

public sealed record FlowchartMenuLink(string Origin, string Target, string? OriginPoint,
    string? TargetPoint, string? OffsetOrigin, string? OffsetTarget, FlowchartXmlElement Authored)
{
    public IReadOnlyList<FlowchartConditionDependency> Conditions { get; init; } = [];
}

public enum FlowchartDependencyResolution { Exact, Malformed, Missing, Ambiguous }

/// <summary>Local linkedNode state propagation; it is not a story flow edge.</summary>
public sealed record FlowchartStateDependency(string? SourceNodeId, string? TargetNodeId,
    FlowchartDependencyResolution Resolution, FlowchartXmlElement Authored);

/// <summary>Local link state condition. Unknown or malformed tokens are retained verbatim.</summary>
public sealed record FlowchartConditionDependency(string RawToken, string? VariableKey, int? RequiredState,
    string? TargetNodeId, FlowchartDependencyResolution Resolution);

public sealed record FlowchartMenuLimits(int MaximumInputBytes = 8 * 1024 * 1024,
    int MaximumXmlBytes = 1024 * 1024, int MaximumTableItems = 65536,
    int MaximumTagCount = 100000, int MaximumXmlDepth = 64);
