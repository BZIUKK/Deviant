using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Word = Deviant.Formats.Narrative.Lua51InstructionWord;
using Value = Deviant.Formats.Narrative.Lua51Operand;
using Kind = Deviant.Formats.Narrative.Lua51ValueKind;

namespace Deviant.Formats.Narrative;

/// <summary>
/// Forward analysis of one validated, unexecuted Lua 5.1 chunk. Each prototype is analyzed
/// relative to its own entry. Only forward CFGs are qualified. A closure is not a call.
/// </summary>
public static class Lua51OperandReader
{
    public static Lua51OperandEvidence Read(DecodeResult<Lua51ChunkDocument> decoded,
        Lua51OperandLimits? limits = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(decoded);
        token.ThrowIfCancellationRequested();
        limits ??= new();
        if (limits.MaximumInstructions is < 1 or > 100_000 || limits.MaximumPrototypes is < 1 or > 4096 ||
            limits.MaximumBlocks is < 1 or > 16_384 || limits.MaximumTransfers is < 1 or > 2_000_000 ||
            limits.MaximumRecords is < 1 or > 16_384 || limits.MaximumDepth is < 1 or > 16 ||
            limits.MaximumAnalysisBytes is < 1 or > 32L * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(limits));

        var chunk = decoded.Value ?? throw new InvalidDataException("Missing validated Lua chunk.");
        if (chunk.Identity != decoded.Identity || chunk.Revision != decoded.Revision ||
            chunk.Identity.IndexContentId != chunk.Revision.IndexContentId ||
            chunk.InputExtent != chunk.ConsumedExtent || chunk.InputExtent.Length != chunk.RawBytes.Length ||
            !chunk.OriginalPhysicalExtents.SequenceEqual(decoded.Extents) ||
            decoded.Steps is not [{ Version: Lua51ChunkReader.Version, PayloadSha256: { } digest }] ||
            !StringComparer.OrdinalIgnoreCase.Equals(digest, Convert.ToHexString(SHA256.HashData(chunk.RawBytes))))
            throw new InvalidDataException("Lua operand source mismatch.");

        var source = new Lua51EvidenceSource(chunk.Identity, chunk.Revision, chunk.InputExtent, digest,
            Array.AsReadOnly(decoded.Extents.ToArray()));
        return new Analysis(chunk, limits, token).Run(source);
    }

    // Only implemented opcodes are named. Dispatch from the digest-checked word, never display text.
    private enum Op : byte
    {
        Move = 0, LoadK = 1, LoadBool = 2, LoadNil = 3, GetUpval = 4, GetGlobal = 5, GetTable = 6,
        SetUpval = 8, SetTable = 9, NewTable = 10, Self = 11, Concat = 21, Jmp = 22, Eq = 23, Lt = 24, Le = 25,
        Test = 26, Call = 28, TailCall = 29, Return = 30, Close = 35, Closure = 36
    }

    private sealed class Analysis(Lua51ChunkDocument chunk, Lua51OperandLimits limits, CancellationToken token)
    {
        private readonly List<Lua51CallSite> calls = [];
        private readonly List<Lua51ClosureField> fields = [];
        private readonly List<Lua51OperandIssue> issues = [];
        private static readonly UTF8Encoding Strict = new(false, true);
        private int prototypes, instructions, blocks, transfers;
        private long bytes;
        private bool mutableUpvalues;

        public Lua51OperandEvidence Run(Lua51EvidenceSource source)
        {
            var root = chunk.Identity with { MemberPath = (chunk.Identity.MemberPath ?? "lua51") + "/proto/0" };
            Inspect(chunk.RootPrototype, root, 0);
            Analyze(chunk.RootPrototype, new Value?[chunk.RootPrototype.UpvalueCount]);
            token.ThrowIfCancellationRequested();
            return new(source, calls.AsReadOnly(), fields.AsReadOnly(), issues.AsReadOnly());
        }

        private void Charge(long amount)
        {
            if (amount > limits.MaximumAnalysisBytes - bytes) throw Invalid("analysis memory limit");
            bytes += amount;
        }

        private void Step(int count = 1)
        {
            token.ThrowIfCancellationRequested();
            if (count > limits.MaximumTransfers - transfers) throw Invalid("transfer limit");
            transfers += count;
        }

        private void Record()
        {
            if (calls.Count + fields.Count + issues.Count >= limits.MaximumRecords) throw Invalid("record limit");
            Charge(256);
        }

        private void Issue(Lua51Prototype p, int? pc, string reason)
        {
            Record();
            issues.Add(new(p.Identity, pc, reason));
        }

        private static InvalidDataException Invalid(string reason) => new("Lua operand analysis: " + reason);

        private void Inspect(Lua51Prototype p, ResourceIdentity expected, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (++prototypes > limits.MaximumPrototypes || depth > limits.MaximumDepth ||
                p.Code.Count > limits.MaximumInstructions - instructions) throw Invalid("prototype or instruction limit");
            instructions += p.Code.Count;
            if (p.Identity != expected || p.MaximumStackSize == 0 || p.ParameterCount > p.MaximumStackSize ||
                p.Code.Count == 0 || p.Constants.Count > 262144)
                throw Invalid("invalid prototype shape");
            // The public DTOs can be copied with edited fields. Cross-check the instruction
            // stream, indexes and constants against the digest-bound bytes before using them.
            var source = Raw(p.Extent);
            if (source.Length < 20) throw Invalid("prototype header");
            long header = 20L + BinaryPrimitives.ReadUInt32LittleEndian(source);
            if (header > source.Length || source[(int)header - 8] != p.UpvalueCount ||
                source[(int)header - 7] != p.ParameterCount || source[(int)header - 5] != p.MaximumStackSize ||
                BinaryPrimitives.ReadUInt32LittleEndian(source[((int)header - 4)..]) != p.Code.Count)
                throw Invalid("prototype header");
            long expectedOffset = p.Extent.Offset + header;
            for (int pc = 0; pc < p.Code.Count; pc++)
            {
                var w = p.Code[pc];
                if ((pc & 255) == 0) token.ThrowIfCancellationRequested();
                uint raw = w.RawWord;
                if (w.ProgramCounter != pc || w.Extent.Length != 4 || w.Extent.Offset != expectedOffset ||
                    BinaryPrimitives.ReadUInt32LittleEndian(Raw(w.Extent)) != raw ||
                    w.RawOpcode != (raw & 63) || w.A != ((raw >> 6) & 255) ||
                    w.C != ((raw >> 14) & 511) || w.B != raw >> 23 ||
                    w.Bx != raw >> 14 || w.SBx != (int)w.Bx - 131071)
                    throw Invalid("word provenance");
                expectedOffset += 4;
                // Any SETUPVAL can mutate a cell shared across sibling closures.
                if (w.Role == Lua51InstructionRole.Instruction && (Op)w.RawOpcode == Op.SetUpval) mutableUpvalues = true;
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(Raw(new(p.Extent.Container, expectedOffset, 4))) != p.Constants.Count)
                throw Invalid("constant table");
            expectedOffset += 4;
            foreach (var constant in p.Constants)
            {
                if (constant.Extent.Offset != expectedOffset || constant.Extent.Length < 1)
                    throw Invalid("constant order");
                expectedOffset += constant.Extent.Length;
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(Raw(new(p.Extent.Container, expectedOffset, 4))) != p.Children.Count)
                throw Invalid("child count");
            expectedOffset += 4;
            for (int i = 0; i < p.Children.Count; i++)
            {
                var child = p.Children[i];
                if (child.Extent.Offset != expectedOffset) throw Invalid("child order");
                Inspect(child, expected with { MemberPath = expected.MemberPath + "/" +
                    i.ToString(System.Globalization.CultureInfo.InvariantCulture) }, depth + 1);
                expectedOffset += child.Extent.Length;
            }
        }

        private ReadOnlySpan<byte> Raw(DecodedExtent extent)
        {
            var start = extent.Offset - chunk.InputExtent.Offset;
            if (extent.Container != chunk.InputExtent.Container || start < 0 || start > chunk.RawBytes.Length ||
                extent.Length < 0 || extent.Length > chunk.RawBytes.Length - start) throw Invalid("source extent");
            return chunk.RawBytes.AsSpan((int)start, (int)extent.Length);
        }

        private sealed class Frame(Value?[] registers, Lua51Predicate[] guards)
        {
            public readonly Value?[] Registers = registers;
            public Lua51Predicate[] Guards = guards;
            public int? OpenBase;
            public bool UnknownEffects;
        }

        private void Analyze(Lua51Prototype p, Value?[] captures)
        {
            var code = p.Code;
            int size = p.MaximumStackSize;
            Charge(1024 + size * 40L + code.Count * 32L + p.Children.Count * 64L);
            var lastWrite = new int[size];
            var leaders = new bool[code.Count];
            var states = new Frame?[code.Count];
            var bindings = new Dictionary<int, Value?[]?>();
            bool unknownClosureEffects = false;
            int? unsupported = null;
            void Register(int r)
            {
                if ((uint)r >= size) throw Invalid("register outside stack");
            }
            void Write(int lo, int hi, int pc)
            {
                Register(lo);
                Register(hi);
                if (hi < lo) throw Invalid("reversed register range");
                Step(hi - lo + 1);
                Array.Fill(lastWrite, pc, lo, hi - lo + 1);
            }
            void ConstantIndex(int i)
            {
                if ((uint)i >= p.Constants.Count) throw Invalid("invalid constant index");
            }
            void CheckRk(int i)
            {
                if (i < 256) Register(i);
                else ConstantIndex(i - 256);
            }
            void Leader(int pc)
            {
                if ((uint)pc >= code.Count || code[pc].Role != Lua51InstructionRole.Instruction)
                    throw Invalid("branch into data or outside code");
                if (!leaders[pc] && ++blocks > limits.MaximumBlocks) throw Invalid("block limit");
                leaders[pc] = true;
            }
            Leader(0);
            foreach (var w in code)
            {
                Step();
                if (w.Role != Lua51InstructionRole.Instruction) continue;
                int pc = w.ProgramCounter, a = w.A, b = w.B, c = w.C;
                switch ((Op)w.RawOpcode)
                {
                    case Op.Move: Register(b); Write(a, a, pc); break;
                    case Op.LoadK: case Op.GetGlobal: ConstantIndex((int)w.Bx); Write(a, a, pc); break;
                    case Op.LoadBool:
                        if (b > 1 || c > 1) throw Invalid("noncanonical LOADBOOL");
                        if (c == 1) Leader(pc + 2);
                        Write(a, a, pc); break;
                    case Op.LoadNil: Write(a, b, pc); break;
                    case Op.GetUpval:
                        if (b >= captures.Length) throw Invalid("invalid upvalue");
                        Write(a, a, pc); break;
                    case Op.GetTable: case Op.Self:
                        Register(b); CheckRk(c); Write(a, (Op)w.RawOpcode == Op.Self ? a + 1 : a, pc); break;
                    case Op.SetTable: Register(a); CheckRk(b); CheckRk(c); break;
                    case Op.NewTable: Write(a, a, pc); break;
                    case Op.Concat:
                        // B and C are register bounds, not RK operands. The VM can use
                        // the input range as scratch before copying the result to A.
                        Write(a, a, pc);
                        Write(b, c, pc);
                        if (b == c) throw Invalid("CONCAT requires at least two operands");
                        break;
                    case Op.Closure:
                        if (w.Bx >= p.Children.Count) throw Invalid("bad child");
                        Write(a, a, pc);
                        for (int k = 1; k <= p.Children[(int)w.Bx].UpvalueCount; k++)
                        {
                            if (pc + k >= code.Count || code[pc + k] is not { Role: Lua51InstructionRole.ClosureBinding } bind ||
                                bind.AssociatedProgramCounter != pc) throw Invalid("missing capture");
                            if ((Op)bind.RawOpcode == Op.Move) Register(bind.B);
                            else if ((Op)bind.RawOpcode != Op.GetUpval || bind.B >= captures.Length)
                                throw Invalid("invalid capture source");
                        }
                        break;
                    case Op.Call: case Op.TailCall:
                        Register(a);
                        if (b != 0) Register(a + b - 1);
                        if (c > 1) Register(a + c - 2);
                        Write(a, size - 1, pc); break;
                    case Op.Jmp:
                        Leader(pc + 1 + w.SBx);
                        if (w.SBx < 0) unsupported ??= pc;
                        break;
                    case Op.Test: case Op.Eq: case Op.Lt: case Op.Le:
                        if ((Op)w.RawOpcode == Op.Test) Register(a);
                        else { CheckRk(b); CheckRk(c); }
                        if (((Op)w.RawOpcode == Op.Test ? c : a) > 1 || pc + 1 >= code.Count ||
                            (Op)code[pc + 1].RawOpcode != Op.Jmp) throw Invalid("invalid predicate");
                        Leader(pc + 1); Leader(pc + 2); break;
                    case Op.Return:
                        Register(a);
                        if (b > 1) Register(a + b - 2);
                        break;
                    case Op.Close: Register(a); break;
                    default: unsupported ??= pc; break;
                }
            }
            if (unsupported is { } bad)
            {
                Issue(p, bad, "Unsupported instruction or back edge: " + code[bad].OpcodeName);
                return;
            }

            Lua51Site Site(Word w) => new(p.Identity, w.ProgramCounter, w.Extent);
            Value Constant(int index, Lua51Site site)
            {
                var k = p.Constants[index];
                var raw = Raw(k.Extent);
                if (raw.Length == 0 || raw[0] != k.Tag) throw Invalid("constant provenance");
                Charge(128);
                switch (k.Tag)
                {
                    case 0 when raw.Length == 1: return new(Kind.Nil, site, ConstantExtent: k.Extent);
                    case 1 when raw.Length == 2 && raw[1] <= 1:
                        return new(Kind.Boolean, site, Bits: raw[1], ConstantExtent: k.Extent);
                    case 3 when raw.Length == 5:
                        return new(Kind.Number, site, Bits: BinaryPrimitives.ReadUInt32LittleEndian(raw[1..]), ConstantExtent: k.Extent);
                    case 4 when raw.Length is >= 6 and <= 1030 && raw[^1] == 0 &&
                        BinaryPrimitives.ReadUInt32LittleEndian(raw[1..]) == raw.Length - 5:
                        Charge(raw.Length * 2L);
                        try
                        {
                            var text = Strict.GetString(raw[5..^1]);
                            if (!text.Any(char.IsControl)) return new(Kind.String, site, text, ConstantExtent: k.Extent);
                        }
                        catch (DecoderFallbackException) { }
                        break;
                }
                return new(Kind.Unknown, site, ConstantExtent: k.Extent);
            }
            void Send(int target, Frame incoming)
            {
                if (target >= code.Count || code[target].Role != Lua51InstructionRole.Instruction)
                    throw Invalid("fallthrough outside executable code");
                if (states[target] is not { } previous)
                {
                    states[target] = incoming;
                    return;
                }
                // Preserve only shared definitions. Even equal literals loaded at different
                // sites are kept unresolved rather than inventing a single source PC.
                Step(size);
                for (int r = 0; r < size; r++)
                    if (!ReferenceEquals(previous.Registers[r], incoming.Registers[r])) previous.Registers[r] = null;
                previous.OpenBase = null;
                previous.UnknownEffects |= incoming.UnknownEffects;
                int common = 0;
                while (common < previous.Guards.Length && common < incoming.Guards.Length &&
                    ReferenceEquals(previous.Guards[common], incoming.Guards[common])) common++;
                if (common != previous.Guards.Length)
                {
                    Charge(32 + 8L * common);
                    previous.Guards = previous.Guards[..common];
                }
            }

            var initial = new Frame(new Value?[size], []);
            for (int i = 0; i < p.ParameterCount; i++)
                initial.Registers[i] = new(Kind.Parameter, Site(code[0]), Bits: (uint)i);
            states[0] = initial;
            for (int pc = 0; pc < code.Count; pc++)
            {
                if (states[pc] is not { } frame) continue;
                states[pc] = null;
                Step();
                Charge(256);
                var w = code[pc];
                var site = Site(w);
                int a = w.A, b = w.B, c = w.C, next = pc + 1;
                var regs = frame.Registers;
                Value Get(int r) => regs[r] ?? new(Kind.Unknown, site);
                Value Rk(int r) => r < 256 ? Get(r) : Constant(r - 256, site);
                Value Transfer(Value? value, Lua51Site at) => value is null ? new(Kind.Unknown, at) :
                    new(Kind.Transfer, at, Input: value);
                var open = frame.OpenBase;
                frame.OpenBase = null;
                switch ((Op)w.RawOpcode)
                {
                    case Op.Move: regs[a] = Transfer(regs[b], site); break;
                    case Op.LoadK: regs[a] = Constant((int)w.Bx, site); break;
                    case Op.LoadBool:
                        regs[a] = new(Kind.Boolean, site, Bits: (uint)b);
                        next += c; break;
                    case Op.LoadNil: Array.Fill(regs, new Value(Kind.Nil, site), a, b - a + 1); break;
                    case Op.GetGlobal:
                        var global = Constant((int)w.Bx, site);
                        regs[a] = !frame.UnknownEffects && global.Kind == Kind.String ? global with { Kind = Kind.Global } : null;
                        break;
                    case Op.GetUpval: regs[a] = frame.UnknownEffects ? null : Transfer(captures[b], site); break;
                    case Op.GetTable: case Op.Self:
                        var table = Get(b);
                        var key = Rk(c);
                        regs[a] = new(Kind.Index, site, Input: table, Key: key);
                        if ((Op)w.RawOpcode == Op.Self) regs[a + 1] = Transfer(table, site);
                        break;
                    case Op.NewTable: regs[a] = new(Kind.Table, site); break;
                    case Op.Concat:
                        Step(c - b + 1);
                        for (int r = b; r <= c; r++)
                        {
                            if (Origin(regs[r]) is { Kind: Kind.String or Kind.Number }) continue;
                            // __concat can invoke arbitrary code. Do not reuse loaded references,
                            // trust later global/upvalue lookups or qualify shared closure cells.
                            Issue(p, pc, "CONCAT may invoke a metamethod");
                            frame.UnknownEffects = unknownClosureEffects = true;
                            Step(size);
                            Array.Clear(regs);
                            break;
                        }
                        Array.Clear(regs, b, c - b + 1);
                        regs[a] = null;
                        break;
                    case Op.SetTable:
                        var contents = Rk(c);
                        if (Origin(contents) is { Kind: Kind.Closure } &&
                            Origin(Rk(b)) is { Kind: Kind.String, Text: { } field })
                        {
                            Record();
                            fields.Add(new(site, Get(a), field, contents, Array.AsReadOnly(frame.Guards)));
                        }
                        break;
                    case Op.Closure:
                        int child = (int)w.Bx;
                        var proto = p.Children[child];
                        Charge(64 + proto.UpvalueCount * 192L);
                        var up = new Value?[proto.UpvalueCount];
                        for (int k = 0; k < up.Length; k++)
                        {
                            var bind = code[next++];
                            Value? source = (Op)bind.RawOpcode == Op.GetUpval ? captures[bind.B] :
                                lastWrite[bind.B] >= pc ? null : regs[bind.B];
                            if (source is not null && !mutableUpvalues) up[k] = Transfer(source, Site(bind));
                            else Issue(p, bind.ProgramCounter, "Unresolved or mutable capture");
                        }
                        if (!bindings.TryAdd(child, up)) bindings[child] = null;
                        regs[a] = new(Kind.Closure, site, Closure: proto.Identity);
                        break;
                    case Op.Call: case Op.TailCall:
                        Record();
                        int end = b > 0 ? a + b : open is { } top && top > a ? top + 1 : a + 1;
                        Charge(128L * (end - a));
                        Step(end - a);
                        var arguments = new Value[end - a - 1];
                        for (int r = a + 1; r < end; r++) arguments[r - a - 1] = Get(r);
                        bool tail = (Op)w.RawOpcode == Op.TailCall;
                        calls.Add(new(site, Get(a), Array.AsReadOnly(arguments), b == 0,
                            tail || c == 0 ? null : c - 1, Array.AsReadOnly(frame.Guards)));
                        if (b == 0) Issue(p, pc, "Open call argument count");
                        if (tail) continue;
                        Array.Clear(regs, a, size - a);
                        if (c == 0)
                        {
                            frame.OpenBase = a;
                            regs[a] = new(Kind.OpenResults, site);
                        }
                        else if (c == 2) regs[a] = new(Kind.CallResult, site);
                        break;
                    case Op.Test: case Op.Eq: case Op.Lt: case Op.Le:
                        bool test = (Op)w.RawOpcode == Op.Test;
                        var left = test ? Get(a) : Rk(b);
                        var right = test ? null : Rk(c);
                        var condition = new Lua51Predicate(site, ((Op)w.RawOpcode).ToString().ToUpperInvariant(),
                            left, right, (test ? c : a) != 0);
                        bool? truth = test ? Origin(left) switch
                        {
                            { Kind: Kind.Boolean, Bits: var bit } => bit == 1,
                            { Kind: Kind.Nil } => false,
                            { Kind: Kind.String or Kind.Number or Kind.Closure or Kind.Table } => true,
                            _ => null
                        } : null;
                        if (truth.HasValue)
                        {
                            next = pc + (truth.Value == condition.Required ? 1 : 2);
                            break;
                        }
                        Charge(384 + 16L * frame.Guards.Length + 8L * size);
                        Step(size + frame.Guards.Length);
                        Send(pc + 1, new((Value?[])regs.Clone(), [.. frame.Guards, condition])
                            { UnknownEffects = frame.UnknownEffects });
                        frame.Guards = [.. frame.Guards, condition with { Required = !condition.Required }];
                        next = pc + 2;
                        break;
                    case Op.Jmp: next += w.SBx; break;
                    case Op.Return: continue;
                    case Op.Close: break;
                    default: throw Invalid("unsupported transfer");
                }
                Send(next, frame);
            }

            foreach (var (child, values) in bindings)
            {
                if (unknownClosureEffects) Issue(p.Children[child], null, "Unresolved closure after possible CONCAT effects");
                else if (values is null) Issue(p.Children[child], null, "Multiple closure creation sites");
                else Analyze(p.Children[child], values);
            }
        }
    }

    internal static Value? Origin(Value? value)
    {
        for (int n = 0; n < 64 && value?.Kind == Kind.Transfer; n++) value = value.Input;
        return value?.Kind == Kind.Transfer ? null : value;
    }
}
