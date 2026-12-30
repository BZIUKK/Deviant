using System.Globalization;
using static Deviant.Formats.Narrative.Lua51OperandReader;
using Kind = Deviant.Formats.Narrative.Lua51ValueKind;
using Value = Deviant.Formats.Narrative.Lua51Operand;

namespace Deviant.Formats.Narrative;

/// <summary>Recognizes only the observed CppCall GC_VARIABLE_CONTAINER positional signatures.</summary>
public static class FlowchartScriptEvidenceReader
{
    public static FlowchartScriptEvidence Read(Lua51OperandEvidence evidence, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        token.ThrowIfCancellationRequested();
        var accesses = new List<FlowchartVariableAccess>();
        var issues = new List<Lua51OperandIssue>(evidence.Issues);
        foreach (var call in evidence.Calls)
        {
            token.ThrowIfCancellationRequested();
            if (Origin(call.Function) is not { Kind: Kind.Global, Text: "CppCall" }) continue;
            var args = call.Arguments;
            void Unresolved(string reason) => issues.Add(new(call.Site.Prototype, call.Site.Pc, reason));
            if (args.Count < 2 || !TryPath(args[0], out var receiver, out var scope))
            {
                Unresolved("Unqualified CppCall receiver");
                continue;
            }
            if (receiver != "GC_VARIABLE_CONTAINER") continue;
            var method = Text(args[1]);
            FlowchartVariableOperation? op = method switch
            {
                "GetVariableBool" => FlowchartVariableOperation.ReadBool,
                "SetVariableBool" => FlowchartVariableOperation.WriteBool,
                "GetVariableInt" => FlowchartVariableOperation.ReadInt,
                "SetVariableInt" => FlowchartVariableOperation.WriteInt,
                _ => null
            };
            if (op is null)
            {
                Unresolved("Unsupported variable operation");
                continue;
            }
            bool write = op is FlowchartVariableOperation.WriteBool or FlowchartVariableOperation.WriteInt;
            if (scope != "" || call.OpenArguments || args.Count != (write ? 5 : 4))
            {
                Unresolved("Unqualified variable receiver context or arity");
                continue;
            }
            if (Text(args[2]) is not { Length: 36 } id || !Guid.TryParseExact(id, "D", out var guid) ||
                guid == Guid.Empty || !TryPath(args[^1], out var key, out var context) ||
                !key.StartsWith("GO_", StringComparison.Ordinal) || key.Length != 19 ||
                !ulong.TryParse(key.AsSpan(3), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var owner) ||
                owner == 0 || (context.Length > 0 && string.IsNullOrWhiteSpace(context)))
            {
                Unresolved("Unqualified variable GUID, owner or context");
                continue;
            }
            bool? boolean = null;
            int? integer = null;
            var value = Origin(args[3]);
            if (op == FlowchartVariableOperation.WriteBool)
            {
                if (value is not { Kind: Kind.Boolean, Bits: 0 or 1 })
                {
                    Unresolved("Nonliteral Boolean write");
                    continue;
                }
                boolean = value.Bits == 1;
            }
            if (op == FlowchartVariableOperation.WriteInt)
            {
                if (value is not { Kind: Kind.Number, Bits: { } bits } ||
                    !TryInteger(bits, out var number))
                {
                    Unresolved("Nonliteral or nonintegral Int32 write");
                    continue;
                }
                integer = number;
            }
            accesses.Add(new(call, op.Value, new(owner, context), guid, integer, boolean));
        }
        token.ThrowIfCancellationRequested();
        return new(evidence.Source, accesses.AsReadOnly(), issues.AsReadOnly());
    }

    private static bool TryInteger(uint bits, out int result)
    {
        double n = BitConverter.UInt32BitsToSingle(bits);
        result = 0;
        if (!double.IsFinite(n) || n != Math.Truncate(n) || n < int.MinValue || n > int.MaxValue) return false;
        result = (int)n;
        return true;
    }

    private static string? Text(Value? v) => Origin(v) is { Kind: Kind.String } s ? s.Text : null;

    private static bool TryPath(Value operand, out string key, out string scope)
    {
        key = scope = "";
        if (Origin(operand) is not { Kind: Kind.Index } leaf ||
            Origin(leaf.Input) is not { Kind: Kind.Index } parent ||
            Origin(parent.Input) is not { Kind: Kind.Global, Text: "QDScript" } ||
            Text(parent.Key) is not { } name || Text(leaf.Key) is not { } context) return false;
        key = name;
        scope = context;
        return true;
    }
}
