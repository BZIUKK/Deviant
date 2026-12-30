namespace Deviant.Formats.Narrative;

/// <summary>Authored menu topology, not a claim that a gameplay route is reachable.</summary>
public sealed record FlowchartMenuDocument(
    string MenuName, string ChapterClass, int ConstructorMethod, int ContentStringIndex,
    int GfxOffset, int GfxLength, int AbcOffset, int AbcLength, int ConstructorOffset,
    string InputSha256, string ContentSha256, FlowchartXmlElement Data,
    IReadOnlyList<FlowchartMenuNode> Nodes, IReadOnlyList<FlowchartMenuLink> Links);

/// <summary>Namespace-qualified names, optional attributes and nested elements are retained.</summary>
public sealed record FlowchartXmlElement(string Name, IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyList<FlowchartXmlElement> Children, string Text);

public sealed record FlowchartMenuNode(string Id, string Type, double X, double Y, double Z,
    string? Label, string? Variable, string? Parent, FlowchartXmlElement Authored);

public sealed record FlowchartMenuLink(string Origin, string Target, string? OriginPoint,
    string? TargetPoint, string? OffsetOrigin, string? OffsetTarget, FlowchartXmlElement Authored);

public sealed record FlowchartMenuLimits(int MaximumInputBytes = 8 * 1024 * 1024,
    int MaximumXmlBytes = 1024 * 1024, int MaximumTableItems = 65536,
    int MaximumTagCount = 100000, int MaximumXmlDepth = 64);
