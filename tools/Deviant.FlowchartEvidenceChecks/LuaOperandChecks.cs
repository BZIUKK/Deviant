using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Formats.Narrative;

internal static class LuaOperandChecks
{
    private const string Key = "12345678-1111-4222-9333-444444444444";
    private const ulong Owner = 0xfedcba9876543210;
    private static readonly ResourceIdentity Bundle = new("synthetic", 23);
    private static readonly ResourceIdentity Chunk = Bundle with { MemberPath = "script/chunk/7" };
    private static readonly SourceRevision Revision = new("synthetic", "fixture");
    private static readonly SourceExtent Physical = new("fixture.dat", 1200, 8192, new string('a', 64));
    private sealed record Proto(uint[] Code, object[] Constants, byte Upvalues = 0, Proto[]? Children = null);
    private sealed record RawBool(byte Value);
    private static uint Op(int op, int a = 0, int b = 0, int c = 0) =>
        (uint)(op | a << 6 | b << 23 | c << 14);
    private static uint Bx(int op, int a, int bx) => (uint)(op | a << 6 | bx << 14);
    private static uint Jump(int delta) => Bx(22, 0, 131071 + delta);
    private static readonly uint Return = Op(30, 0, 1);

    // Format fixtures are serialized independently and enter through the production chunk reader.
    private static DecodeResult<Lua51ChunkDocument> Decode(Proto root)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { 27, 76, 117, 97, 81, 0, 1, 4, 4, 4, 4, 0 });
        void Emit(Proto p)
        {
            writer.Write(0); writer.Write(0); writer.Write(0);
            writer.Write(p.Upvalues); writer.Write((byte)1); writer.Write((byte)0); writer.Write((byte)9);
            writer.Write(p.Code.Length);
            foreach (var word in p.Code) writer.Write(word);
            writer.Write(p.Constants.Length);
            foreach (var x in p.Constants)
            {
                switch (x)
                {
                    case float number: writer.Write((byte)3); writer.Write(number); break;
                    case RawBool flag: writer.Write((byte)1); writer.Write(flag.Value); break;
                    default:
                        var text = x is byte[] bytes ? bytes : Encoding.UTF8.GetBytes((string)x);
                        writer.Write((byte)4); writer.Write(text.Length + 1); writer.Write(text); writer.Write((byte)0);
                        break;
                }
            }
            writer.Write(p.Children?.Length ?? 0);
            foreach (var child in p.Children ?? []) Emit(child);
            writer.Write(0); writer.Write(0); writer.Write(0);
        }
        Emit(root);
        var data = stream.ToArray();
        var decoded = new Lua51ChunkReader().Read(data, Chunk, Revision, new(Bundle, 37, data.Length), [Physical]);
        if (decoded.Value is null) throw new Exception(string.Join(", ", decoded.Diagnostics));
        return decoded;
    }

    private static object[] Constants(string method = "SetVariableInt") =>
        ["CppCall", "QDScript", "GC_VARIABLE_CONTAINER", "", method, Key, 2f, $"GO_{Owner:x16}", ""];

    private static uint[] Call(bool read = false, bool upvalue = false)
    {
        uint Source(int a) => upvalue ? Op(4, a) : Bx(5, a, 1);
        int target = read ? 4 : 5;
        List<uint> code = [Bx(5, 0, 0), Source(1), Op(6, 1, 1, 258), Op(6, 1, 1, 259),
            Bx(1, 2, 4), Bx(1, 3, 5)];
        if (!read) code.Add(Bx(1, 4, 6));
        code.AddRange([Source(target), Op(6, target, target, 263), Op(6, target, target, 264),
            Op(28, 0, target + 1, read ? 2 : 1)]);
        return code.ToArray();
    }

    private static Lua51OperandEvidence Analyze(Proto p, Lua51OperandLimits? limits = null) =>
        Lua51OperandReader.Read(Decode(p), limits);
    private static FlowchartScriptEvidence Evidence(Proto p) => FlowchartScriptEvidenceReader.Read(Analyze(p));

    internal static void Run()
    {
        int passed = 0;
        void Check(bool test, string label)
        {
            if (!test) throw new Exception(label);
            passed++;
        }
        void Reject(Action action, string message)
        {
            try { action(); }
            catch (InvalidDataException e) when (e.Message.Contains(message, StringComparison.OrdinalIgnoreCase))
            { passed++; return; }
            throw new Exception("Expected rejection: " + message);
        }
        var write = new Proto([.. Call(), Return], Constants());
        var decoded = Decode(write);
        var operand = Lua51OperandReader.Read(decoded);
        var script = FlowchartScriptEvidenceReader.Read(operand);
        var access = script.Accesses.Single();
        Check(access.Operation == FlowchartVariableOperation.WriteInt && access.IntegerValue == 2 &&
            access.VariableId == Guid.Parse(Key) && access.Owner == new FlowchartVariableOwner(Owner, ""), "exact write");
        Check(script.Source.Chunk == Chunk && script.Source.Revision == Revision &&
            script.Source.PhysicalSources.Single() == Physical && script.Source.Input.Offset == 37 &&
            script.Source.ChunkSha256 == Convert.ToHexStringLower(SHA256.HashData(decoded.Value!.RawBytes)),
            "bound source and digest");
        Check(access.Call.Site.Prototype.MemberPath == "script/chunk/7/proto/0" && access.Call.Site.Pc == 10 &&
            access.Call.Site.Extent == new DecodedExtent(Bundle, 37 + 12 + 20 + 40, 4), "word PC and decoded span");
        Check(access.Call.Arguments[2].Site.Pc == 5 && access.Call.Arguments[2].ConstantExtent ==
            decoded.Value!.RootPrototype.Constants[5].Extent, "constant and defining instruction");
        Check(Evidence(write).Accesses.Single().Call.Site == access.Call.Site, "repeatable evidence");

        var scoped = Constants("SetVariableBool");
        scoped[8] = "Scene-42"; scoped[6] = new RawBool(1);
        var boolean = Evidence(write with { Constants = scoped }).Accesses.Single();
        Check(boolean.Owner.Context == "Scene-42" && boolean.BooleanValue == true &&
            boolean.Operation == FlowchartVariableOperation.WriteBool, "preserve scoped owner");
        var literal = Call(); literal[6] = Op(2, 4, 0);
        Check(Evidence(new([.. literal, Return], scoped)).Accesses.Single().BooleanValue == false, "LOADBOOL false");
        Check(Evidence(new([.. Call(true), Return], Constants("GetVariableInt"))).Accesses.Single().Operation ==
            FlowchartVariableOperation.ReadInt, "integer read");
        var moved = Call(); moved[6] = Bx(1, 8, 6);
        Check(Evidence(new([.. moved[..7], Op(0, 4, 8), .. moved[7..], Return], Constants())).Accesses.Single()
            .Call.Arguments[3].Input?.Site.Pc == 6, "move provenance");

        // A Boolean result guards two different literal writes. Control reconverges at a third write.
        var pool = Constants("GetVariableBool").Concat(new object[] { "SetVariableInt", 1f }).ToArray();
        var yes = Call(); yes[4] = Bx(1, 2, 9);
        var no = yes.ToArray(); no[6] = Bx(1, 4, 10);
        foreach (int invert in new[] { 0, 1 })
        {
            var code = new Proto([.. Call(true), Op(26, 0, 0, invert), Jump(12), .. yes,
                Jump(11), .. no, .. yes, Return], pool);
            var facts = Evidence(code).Accesses;
            Check(facts.Count == 4 && facts[0].Operation == FlowchartVariableOperation.ReadBool &&
                facts[1].IntegerValue == 2 && facts[2].IntegerValue == 1, "conditional stores");
            var first = facts[1].Call.Conditions.Single();
            Check(first.Left.Kind == Lua51ValueKind.CallResult && first.Left.Site == facts[0].Call.Site &&
                first.Site.Pc == 10 && first.Required == (invert == 0) &&
                facts[2].Call.Conditions.Single().Required != first.Required, "TEST polarity and read origin");
            Check(facts[3].Call.Conditions.Count == 0, "no guard after join");
        }
        var joined = new Proto([.. yes[..10], Op(26, 7), Jump(1), Bx(1, 4, 10), yes[10], Return], pool);
        Check(Evidence(joined).Accesses.Count == 0, "conflicting reaching definitions");
        joined.Code[12] = Bx(1, 8, 10);
        Check(Evidence(joined).Accesses.Single().IntegerValue == 2, "same reaching definition on both paths");
        Check(Analyze(new([Jump(11), .. Call(), Return], Constants())).Calls.Count == 0, "unreachable call");
        Check(Analyze(new([Op(2, 0, 1, 1), Op(28, 0, 1, 1), Return], [])).Calls.Count == 0, "LOADBOOL skip");
        Check(Evidence(new([Op(2, 0), Op(26, 0), Jump(11), .. Call(), Return], Constants()))
            .Accesses.Count == 0, "known false TEST cannot produce a write on the true path");
        Check(Evidence(new([Bx(1, 0, 6), Op(26, 0), Jump(11), .. Call(), Return], Constants()))
            .Accesses.Count == 1, "numbers are truthy in Lua");
        var compare = Analyze(new([Op(23, 0, 0, 262), Jump(11), .. Call(), Return], Constants()));
        Check(compare.Calls.Single().Conditions.Single() is { Operation: "EQ", Required: true,
            Right.Kind: Lua51ValueKind.Number }, "comparison retains RK operand and polarity");
        Check(Evidence(new([.. Call()[..10], Op(28, 0, 5, 1), Return], Constants())).Accesses.Count == 0,
            "too few arguments");
        Check(Evidence(new([.. Call()[..10], Op(28, 4, 1, 1), Op(28, 0, 6, 1), Return], Constants()))
            .Accesses.Count == 0, "intermediate call clobbers receiver arguments");

        // CONCAT is opaque, including its scratch range. Earlier evidence remains
        // available even when a later operand might invoke a metamethod.
        var readBeforeConcat = new Proto([.. Call(true), Bx(1, 1, 3), Op(21, 2, 0, 1),
            .. Call(true), Return], Constants("GetVariableBool"));
        var prefix = Evidence(readBeforeConcat);
        Check(prefix.Accesses is [{ Operation: FlowchartVariableOperation.ReadBool, Call.Site.Pc: 9 }] &&
            prefix.Issues.Any(i => i.Pc == 11 && i.Reason.Contains("metamethod")), "read retained across opaque CONCAT");
        var strings = new[] { Bx(1, 6, 3), Bx(1, 7, 8) };
        Check(Evidence(new([.. Call()[..10], .. strings, Op(21, 6, 6, 7), Call()[10], Return], Constants()))
            .Accesses.Single().IntegerValue == 2, "unrelated registers survive primitive CONCAT");
        Check(Evidence(new([.. Call()[..10], .. strings, Op(21, 3, 6, 7), Call()[10], Return], Constants()))
            .Accesses.Count == 0, "CONCAT destination cannot retain a GUID");
        var scratch = Analyze(new([Bx(5, 0, 0), Bx(1, 1, 6), Bx(1, 2, 3), Bx(1, 3, 8),
            Op(21, 4, 1, 3), Op(28, 0, 5, 1), Return], Constants()));
        Check(scratch.Calls.Single().Arguments.All(v => v.Kind == Lua51ValueKind.Unknown) &&
            scratch.Issues.Count == 0, "primitive CONCAT clobbers B through C and A without folding");
        Check(Evidence(new([.. Call()[..10], Op(10, 6), Bx(1, 7, 3), Op(21, 8, 6, 7), Call()[10],
            Return], Constants())).Accesses.Count == 0, "possible metamethod invalidates preloaded receiver");
        Check(Evidence(new([Op(26, 0), Jump(1), Op(21, 2, 0, 1), .. Call(), Return], Constants()))
            .Accesses.Count == 0, "possible CONCAT effects propagate through a join");
        Check(Evidence(new([Jump(1), Op(21, 2, 0, 1), .. Call(), Return], Constants()))
            .Accesses.Count == 1, "unreachable CONCAT has no effects");
        Reject(() => Analyze(new([Op(21, 9, 0, 1), Return], [])), "register outside");
        Reject(() => Analyze(new([Op(21, 0, 9, 9), Return], [])), "register outside");
        Reject(() => Analyze(new([Op(21, 0, 1, 256), Return], [])), "register outside");
        Reject(() => Analyze(new([Op(21, 0, 3, 2), Return], [])), "reversed register");
        Reject(() => Analyze(new([Op(21, 0, 1, 1), Return], [])), "at least two operands");

        var child = new Proto([.. Call(upvalue: true), Return], Constants(), 1);
        var root = new Proto([Bx(5, 1, 0), Op(10, 2), Bx(36, 3, 0), Op(0, 0, 1),
            Op(9, 2, 257, 3), Return], ["QDScript", "Handler"], Children: [child]);
        var captured = Analyze(root);
        Check(Evidence(root with { Code = [.. root.Code[..5], Op(21, 8, 6, 7), Return] })
            .Accesses.Count == 0, "possible metamethod invalidates pending captures");
        Check(Evidence(root with { Code = [.. root.Code[..5], Bx(1, 0, 1), Op(21, 8, 0, 1), Return] })
            .Accesses.Count == 0, "CONCAT scratch cannot preserve a captured global");
        var field = captured.ClosureFields.Single();
        var nested = FlowchartScriptEvidenceReader.Read(captured).Accesses.Single();
        Check(field.Field == "Handler" && field.Site.Pc == 4 && field.Table.Kind == Lua51ValueKind.Table &&
            field.Closure.Closure == nested.Call.Site.Prototype && nested.Call.Site.Prototype.MemberPath!.EndsWith("/0/0"),
            "closure declaration is separate from call");
        Check(nested.Call.Arguments[0].Input?.Input?.Input?.Site.Pc == 3, "capture binding PC");
        var bridge = new Proto([Bx(36, 2, 0), Op(4), Return], [], 1, [child]);
        Check(Evidence(root with { Children = [bridge] }).Accesses.Single().Call.Site.Prototype.MemberPath!
            .EndsWith("/0/0/0"), "nested GETUPVAL binding");
        Check(Evidence(root with { Code = [.. root.Code[..5], Op(3, 1, 1), Return] }).Accesses.Count == 0,
            "captured register later changed");
        Check(Evidence(root with { Code = [.. root.Code[..5], Bx(36, 4, 0), Op(0, 0, 1), Return] })
            .Accesses.Count == 0, "multiple creation sites");
        Check(Evidence(root with { Code = [Return] }).Accesses.Count == 0, "orphan prototype");

        foreach (var (at, replacement) in new (int, object)[] {
            (0,"NotCppCall"), (1,"QDScriptX"), (2,"GC_OTHER"), (3,"wrong"), (4,"SetVariableString"),
            (5,"not-a-guid"), (5,Guid.Empty.ToString()), (5,Key + "\0"), (5,new byte[]{0xff}),
            (6,1.25f), (6,float.PositiveInfinity), (6,2147483648f), (6,"2"), (7,"GO_1234"),
            (7,"GO_0000000000000000"), (7,"GO_ABCDEFGHIJKLMN12"), (8," ") })
        {
            var constants = Constants(); constants[at] = replacement;
            Check(Evidence(write with { Constants = constants }).Accesses.Count == 0, $"rejected operand {at}");
        }
        scoped[6] = new RawBool(2);
        Check(Evidence(write with { Constants = scoped }).Accesses.Count == 0, "noncanonical Boolean");
        var swapped = Call();
        (swapped[4], swapped[5]) = (Bx(1, 2, 5), Bx(1, 3, 4));
        Check(Evidence(new([.. swapped, Return], Constants())).Accesses.Count == 0, "wrong argument order");
        var open = Analyze(new([.. Call()[..10], Op(28, 0, 0, 1), Return], Constants()));
        Check(open.Calls.Single().OpenArguments && FlowchartScriptEvidenceReader.Read(open).Accesses.Count == 0,
            "unqualified open argument list");
        var multi = Analyze(new([Bx(5, 0, 0), Bx(5, 1, 1), Op(28, 1, 1, 0), Op(28, 0, 0, 1), Return], ["A", "B"]));
        Check(multi.Calls[1].Arguments.Single() is { Kind: Lua51ValueKind.OpenResults, Site.Pc: 2 },
            "open producer retained without inferring arity");
        Check(Analyze(new([Op(11, 1, 0, 256), Op(28, 1, 2, 1), Return], ["Run"])).Calls.Single()
            .Arguments.Single().Input?.Kind == Lua51ValueKind.Parameter, "SELF receiver");
        Check(Analyze(new([Jump(-1), Return], [])).Issues.Single().Reason.Contains("back edge"), "loop unresolved");
        Check(Analyze(new([Op(63), Return], [])).Issues.Single().Pc == 0, "unknown instruction unresolved");
        Reject(() => Analyze(new([Jump(1), Op(34), 0, Return], [])), "branch into data");
        Reject(() => Analyze(root with { Code = [Jump(2), .. root.Code[1..]] }), "branch into data");
        Reject(() => Analyze(root with { Code = [Bx(36, 2, 0), Op(2), Return] }), "capture source");
        Reject(() => Analyze(new([Bx(1, 0, 1), Return], [])), "constant index");
        Reject(() => Analyze(new([Op(0, 9, 1), Return], [])), "register outside");
        Reject(() => Analyze(new([Op(4), Return], [])), "invalid upvalue");
        Reject(() => Analyze(new([Op(26), Return], [])), "invalid predicate");
        Reject(() => Analyze(new([Op(2, 1, 2), Return], [])), "noncanonical");
        Reject(() => Analyze(new([Jump(10), Return], [])), "branch into data");
        Reject(() => Analyze(write, new(MaximumInstructions: 2)), "instruction limit");
        Reject(() => Analyze(root, new(MaximumPrototypes: 1)), "prototype");
        Reject(() => Analyze(joined, new(MaximumBlocks: 1)), "block limit");
        Reject(() => Analyze(write, new(MaximumTransfers: 1)), "transfer limit");
        Reject(() => Analyze(root, new(MaximumRecords: 1)), "record limit");
        Reject(() => Analyze(write, new(MaximumAnalysisBytes: 64)), "memory limit");
        Reject(() => Analyze(root with { Children = [bridge] }, new(MaximumDepth: 1)), "prototype");
        Reject(() => Lua51OperandReader.Read(decoded with { Revision = new("foreign", "source") }), "source mismatch");
        var document = decoded.Value!;
        var prototype = document.RootPrototype;
        var words = prototype.Code.ToArray();
        words[6] = words[6] with { Bx = 0 };
        Reject(() => Lua51OperandReader.Read(decoded with { Value = document with {
            RootPrototype = prototype with { Code = words } } }), "word provenance");
        Reject(() => Lua51OperandReader.Read(decoded with { Value = document with {
            RootPrototype = prototype with { Identity = Chunk } } }), "prototype shape");
        Reject(() => Lua51OperandReader.Read(decoded with { Value = document with {
            RootPrototype = prototype with { Constants = prototype.Constants.Reverse().ToArray() } } }), "constant order");
        var damaged = Decode(write); damaged.Value!.RawBytes[^1] ^= 1;
        Reject(() => Lua51OperandReader.Read(damaged), "source mismatch");
        try { Lua51OperandReader.Read(decoded, token: new(true)); throw new Exception("Missed cancellation"); }
        catch (OperationCanceledException) { passed++; }
        try { FlowchartScriptEvidenceReader.Read(operand, new(true)); throw new Exception("Missed cancellation"); }
        catch (OperationCanceledException) { passed++; }
        Console.WriteLine($"Passed {passed} synthetic Lua operand checks.");
    }
}
