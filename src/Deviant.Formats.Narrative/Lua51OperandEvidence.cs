using Deviant.Assets;

namespace Deviant.Formats.Narrative;

public sealed record Lua51OperandLimits(int MaximumInstructions = 100_000, int MaximumPrototypes = 4096,
    int MaximumBlocks = 16_384, int MaximumTransfers = 2_000_000, int MaximumRecords = 16_384,
    int MaximumDepth = 16, long MaximumAnalysisBytes = 32L * 1024 * 1024);

public sealed record Lua51EvidenceSource(ResourceIdentity Chunk, SourceRevision Revision,
    DecodedExtent Input, string ChunkSha256, IReadOnlyList<SourceExtent> PhysicalSources);

/// <summary>PC counts serialized words from zero, including noninstruction words.</summary>
public sealed record Lua51Site(ResourceIdentity Prototype, int Pc, DecodedExtent Extent);

public enum Lua51ValueKind
{
    Unknown, Nil, Boolean, Number, String, Global, Parameter, Index, Table, Closure,
    Transfer, CallResult, OpenResults
}

/// <summary>
/// A symbolic expression, never a runtime value. Input/Key describe indexing. Transfers
/// retain their source, including closure captures. A call result points at its producing PC.
/// </summary>
public sealed record Lua51Operand(Lua51ValueKind Kind, Lua51Site Site, string? Text = null,
    uint? Bits = null, DecodedExtent? ConstantExtent = null, Lua51Operand? Input = null,
    Lua51Operand? Key = null, ResourceIdentity? Closure = null);

/// <summary>The condition an incoming control-flow edge requires. Comparisons keep both operands.</summary>
public sealed record Lua51Predicate(Lua51Site Site, string Operation, Lua51Operand Left,
    Lua51Operand? Right, bool Required);

public sealed record Lua51CallSite(Lua51Site Site, Lua51Operand Function, IReadOnlyList<Lua51Operand> Arguments,
    bool OpenArguments, int? ResultCount, IReadOnlyList<Lua51Predicate> Conditions);

/// <summary>A table field assignment alone does not establish invocation or template ownership.</summary>
public sealed record Lua51ClosureField(Lua51Site Site, Lua51Operand Table, string Field,
    Lua51Operand Closure, IReadOnlyList<Lua51Predicate> Conditions);

public sealed record Lua51OperandIssue(ResourceIdentity Prototype, int? Pc, string Reason);
public sealed record Lua51OperandEvidence(Lua51EvidenceSource Source, IReadOnlyList<Lua51CallSite> Calls,
    IReadOnlyList<Lua51ClosureField> ClosureFields, IReadOnlyList<Lua51OperandIssue> Issues);

public enum FlowchartVariableOperation { ReadBool, WriteBool, ReadInt, WriteInt }

/// <summary>One static call. The enclosing script need not run. Guards apply within this prototype only.</summary>
public sealed record FlowchartVariableAccess(Lua51CallSite Call, FlowchartVariableOperation Operation,
    FlowchartVariableOwner Owner, Guid VariableId, int? IntegerValue, bool? BooleanValue);

public sealed record FlowchartScriptEvidence(Lua51EvidenceSource Source,
    IReadOnlyList<FlowchartVariableAccess> Accesses, IReadOnlyList<Lua51OperandIssue> Issues);
