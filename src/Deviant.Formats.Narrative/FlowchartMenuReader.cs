using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Deviant.Formats.Narrative;

/// <summary>
/// Bounded static reader for the authored XML bound by a PC UI_MENU_RESOURCE
/// FlowchartData subclass constructor. Does not execute AVM2 or render GFx.
/// Unsupported layouts fail closed rather than guessing at XML strings.
/// </summary>
public sealed class FlowchartMenuReader
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string BaseClass = "comLib.QD_LIB_FLOWCHART.data:FlowchartData";

    public FlowchartMenuDocument Read(ReadOnlyMemory<byte> input, FlowchartMenuLimits? limits = null,
        CancellationToken token = default)
    {
        var charts = ReadAll(input, limits, token);
        Require(charts.Count == 1, "FlowchartMultipleCharts");
        return charts[0];
    }

    /// <summary>Returns each explicitly registered authored subchart in stored menu order.</summary>
    public IReadOnlyList<FlowchartMenuDocument> ReadAll(ReadOnlyMemory<byte> input, FlowchartMenuLimits? limits = null,
        CancellationToken token = default)
    {
        limits ??= new();
        token.ThrowIfCancellationRequested();
        Require(limits.MaximumInputBytes > 0 && limits.MaximumInputBytes <= 64 * 1024 * 1024 &&
            limits.MaximumXmlBytes > 0 && limits.MaximumXmlBytes <= 8 * 1024 * 1024 &&
            limits.MaximumTableItems is > 0 and <= 1000000 && limits.MaximumTagCount is > 0 and <= 1000000 &&
            limits.MaximumXmlDepth is > 0 and <= 256, "FlowchartInvalidLimits");
        Require(input.Length <= limits.MaximumInputBytes, "FlowchartInputCap");
        var c = new Cursor(input, limits, token);
        var (menu, chapter) = ReadMenuHeader(c, input.Length);
        _ = c.LengthString(c.Length(c.Word()));
        Require(float.IsFinite(BitConverter.UInt32BitsToSingle(c.Word())) &&
            float.IsFinite(BitConverter.UInt32BitsToSingle(c.Word())), "FlowchartMenuScale");
        Require(c.Byte() == 1, "FlowchartGfxFraming");
        uint descriptorValue = c.Word();
        Require(descriptorValue > 0 && descriptorValue <= limits.MaximumTableItems, "FlowchartGfxDescriptorValue");
        Require(c.LengthString(c.Length(c.Word())) == menu, "FlowchartGfxNameMismatch");
        int gfxLength = c.Length(c.Word());
        int gfxOffset = c.Position;
        var gfx = c.Take(gfxLength);
        var gc = new Cursor(gfx, limits, token);
        gc.Magic("GFX"u8, "FlowchartGfxMagic");
        Require(gc.Byte() == 21 && gc.Word() == gfxLength, "FlowchartGfxVersionOrExtent");
        byte rect = gc.Byte();
        int bits = rect >> 3;
        Require(bits is > 0 and < 32, "FlowchartGfxRect");
        gc.Skip((5 + 4 * bits + 7) / 8 - 1 + 4);
        ReadOnlyMemory<byte> abc = default;
        int abcOffset = -1;
        int tagCount = 0;
        var symbols = new List<FlowchartThumbnailBinding>();
        bool ended = false;
        while (gc.Remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            Require(++tagCount <= limits.MaximumTagCount, "FlowchartTagCap");
            int tag = gc.Half(), code = tag >> 6, count = tag & 63;
            if (count == 63) count = gc.Length(gc.Word());
            int offset = gc.Position;
            var payload = gc.Take(count);
            if (code == 82)
            {
                Require(abc.IsEmpty, "FlowchartAmbiguousAbc");
                var ac = new Cursor(payload, limits, token);
                _ = ac.Word();
                ac.SkipNullTerminated();
                abcOffset = gfxOffset + offset + ac.Position;
                abc = ac.Take(ac.Remaining);
                Require(!abc.IsEmpty, "FlowchartEmptyAbc");
            }
            if (code == 76)
            {
                var sc = new Cursor(payload, limits, token);
                int n = sc.Half();
                Require(n <= limits.MaximumTableItems - symbols.Count, "FlowchartSymbolCap");
                for (int i = 0; i < n; i++)
                    symbols.Add(new(sc.Half(), sc.NullTerminatedString()));
                Require(sc.Remaining == 0, "FlowchartSymbolExtent");
            }
            if (code == 0)
            {
                Require(count == 0 && gc.Remaining == 0, "FlowchartGfxEnd");
                ended = true;
                break;
            }
        }
        Require(ended && !abc.IsEmpty, "FlowchartMissingAbcOrEnd");
        var proofs = ReadAbc(abc, chapter, limits, token);
        string sourceHash = Sha(input.Span);
        var byClass = symbols.ToLookup(x => x.ClassName, StringComparer.Ordinal);
        var result = new List<FlowchartMenuDocument>(proofs.Count);
        foreach (var proof in proofs)
        {
            token.ThrowIfCancellationRequested();
            var (data, nodes, links, stateDependencies) = ReadXml(proof.Content, limits, token);
            var boundNodes = nodes.Select(node =>
            {
                token.ThrowIfCancellationRequested();
                string? key = node.Label is not null && data.Attributes.TryGetValue("labelPrefix", out string? prefixValue)
                    ? prefixValue + node.Label : null;
                if (node.Type != "checkpoint") return node with { LocalizationKey = key };
                var matches = node.Variable is null ? [] : byClass[node.Variable].ToArray();
                var status = matches.Length == 0 ? FlowchartThumbnailStatus.Missing :
                    matches.Length == 1 && matches[0].CharacterId != 0
                        ? FlowchartThumbnailStatus.Exact : FlowchartThumbnailStatus.Ambiguous;
                return node with { LocalizationKey = key, ThumbnailStatus = status,
                    ThumbnailBinding = status == FlowchartThumbnailStatus.Exact ? matches[0] : null };
            }).ToArray();
            result.Add(new(menu, proof.ClassName, proof.Method, proof.StringIndex, gfxOffset, gfxLength, abcOffset, abc.Length,
                abcOffset + proof.BodyOffset, sourceHash, Sha(proof.Content.Span), data, Array.AsReadOnly(boundNodes), links)
                {
                    GfxDescriptorValue = descriptorValue, ChartIndex = result.Count,
                    ChartCount = proofs.Count, Character = proof.Character, NextCharacterLabel = proof.NextLabel,
                    StateDependencies = stateDependencies
                });
        }
        return result.AsReadOnly();
    }

    /// <summary>Identifies an authored flowchart menu from a prefix no larger than 4 KiB.</summary>
    public static bool TryReadMenuName(ReadOnlyMemory<byte> prefix, long storedSize, out string? name)
    {
        name = null;
        if (prefix.Length == 0 || prefix.Length > 4096 || storedSize < prefix.Length) return false;
        try
        {
            var c = new Cursor(prefix, new(), CancellationToken.None);
            (name, _) = ReadMenuHeader(c, storedSize);
            return true;
        }
        catch (InvalidDataException) { name = null; return false; }
    }

    private static (string Menu, string Chapter) ReadMenuHeader(Cursor c, long storedSize)
    {
        c.Magic("COM_CONT"u8, "FlowchartContainerMagic");
        Require(c.Word() == 6, "FlowchartContainerVersion");
        int headerSize = c.Length(c.Word());
        Require(headerSize >= 4 && headerSize <= storedSize - 32 && headerSize <= int.MaxValue - 32,
            "FlowchartContainerHeader");
        c.Seek(32 + headerSize);
        c.Magic("MENU_RES"u8, "FlowchartMenuMagic");
        Require(c.Word() == 6, "FlowchartMenuVersion");
        int descriptorLength = c.Length(c.Word());
        Require((long)c.Position + descriptorLength == storedSize, "FlowchartDescriptorExtent");
        string menu = c.LengthString(c.Length(c.Word()));
        const string prefix = "MENU_FLOWCHART_";
        Require(menu.StartsWith(prefix, StringComparison.Ordinal) && menu.EndsWith(".gfx", StringComparison.Ordinal),
            "FlowchartMenuName");
        string chapter = menu[prefix.Length..^4];
        Require(chapter.Length is > 0 and <= 32 && chapter.All(ch => char.IsAsciiLetterOrDigit(ch)),
            "FlowchartChapterName");
        return (menu, chapter);
    }

    private sealed record AbcProof(string ClassName, int Method, int StringIndex, int BodyOffset,
        ReadOnlyMemory<byte> Content, string? Character, string? NextLabel);
    private sealed record RegisteredChart(Instance Instance, string? Character, string? NextLabel);
    private sealed record MethodBody(int Offset, int Exceptions, ReadOnlyMemory<byte> Instructions);
    private sealed record Name(int Kind, int Namespace, int String);
    private sealed record Instance(int Name, int Super, int Constructor);

    private static IReadOnlyList<AbcProof> ReadAbc(ReadOnlyMemory<byte> abc, string chapter, FlowchartMenuLimits limits, CancellationToken token)
    {
        var a = new Cursor(abc, limits, token);
        Require(a.Half() == 16 && a.Half() == 46, "FlowchartAbcVersion");
        for (int i = 0, n = a.PoolCount(); i < n; i++) _ = a.Var();
        for (int i = 0, n = a.PoolCount(); i < n; i++) _ = a.Var();
        a.Skip(checked(a.PoolCount() * 8));
        var strings = new ReadOnlyMemory<byte>[a.PoolCount() + 1];
        for (int i = 1; i < strings.Length; i++) strings[i] = a.Take(a.Length(a.U30()));
        var namespaces = new int[a.PoolCount() + 1];
        for (int i = 1; i < namespaces.Length; i++)
        {
            _ = a.Byte(); namespaces[i] = a.U30Int();
            Require(namespaces[i] < strings.Length, "FlowchartAbcNamespaceIndex");
        }
        for (int i = 0, n = a.PoolCount(); i < n; i++)
            for (int j = 0, k = a.Count(); j < k; j++) _ = a.U30();
        var names = new Name?[a.PoolCount() + 1];
        for (int i = 1; i < names.Length; i++)
        {
            int kind = a.Byte(), ns = 0, s = 0;
            switch (kind)
            {
                case 7: case 13: ns = a.U30Int(); s = a.U30Int(); break;
                case 9: case 14: s = a.U30Int(); _ = a.U30(); break;
                case 15: case 16: s = a.U30Int(); break;
                case 17: case 18: break;
                case 27: case 28: _ = a.U30(); break;
                case 29:
                    _ = a.U30();
                    for (int j = 0, k = a.Count(); j < k; j++) _ = a.U30();
                    break;
                default: throw Error("FlowchartAbcMultinameKind");
            }
            Require(ns < namespaces.Length && s < strings.Length, "FlowchartAbcNameIndex");
            names[i] = new(kind, ns, s);
        }
        string Qualified(int index)
        {
            if (index == 0) return "";
            Require(index < names.Length && names[index] is not null, "FlowchartAbcMultinameIndex");
            Name n = names[index]!;
            return n.Kind is 7 or 13 ? Decode(strings[namespaces[n.Namespace]]) + ":" + Decode(strings[n.String]) : "";
        }

        int methodCount = a.Count();
        for (int i = 0; i < methodCount; i++)
        {
            int n = a.Count();
            _ = a.U30();
            for (int j = 0; j < n; j++) _ = a.U30();
            _ = a.U30();
            int flags = a.Byte();
            if ((flags & 8) != 0)
                for (int j = 0, k = a.Count(); j < k; j++) { _ = a.U30(); _ = a.Byte(); }
            if ((flags & 128) != 0)
                for (int j = 0; j < n; j++) _ = a.U30();
        }
        for (int i = 0, n = a.Count(); i < n; i++)
        {
            _ = a.U30();
            int k = a.Count();
            for (int j = 0; j < k; j++) _ = a.U30();
            for (int j = 0; j < k; j++) _ = a.U30();
        }
        void Traits()
        {
            for (int i = 0, n = a.Count(); i < n; i++)
            {
                _ = a.U30();
                int flags = a.Byte();
                switch (flags & 15)
                {
                    case 0: case 6:
                        _ = a.U30(); _ = a.U30();
                        if (a.U30() != 0) _ = a.Byte();
                        break;
                    case 1: case 2: case 3: case 4: case 5:
                        _ = a.U30(); _ = a.U30();
                        break;
                    default: throw Error("FlowchartAbcTraitKind");
                }
                if ((flags & 64) != 0)
                    for (int j = 0, k = a.Count(); j < k; j++) _ = a.U30();
            }
        }
        int classCount = a.Count();
        var instances = new Instance[classCount];
        for (int i = 0; i < classCount; i++)
        {
            int nm = a.U30Int(), super = a.U30Int(), flags = a.Byte();
            if ((flags & 8) != 0) _ = a.U30();
            for (int j = 0, k = a.Count(); j < k; j++) _ = a.U30();
            int init = a.U30Int();
            Require(init < methodCount, "FlowchartAbcMethodIndex");
            instances[i] = new(nm, super, init);
            Traits();
        }
        for (int i = 0; i < classCount; i++) { _ = a.U30(); Traits(); }
        for (int i = 0, n = a.Count(); i < n; i++) { _ = a.U30(); Traits(); }
        string classPrefix = "comData.menu_flowchart_" + chapter.ToLowerInvariant() + ":Flowchart" + chapter;
        string mainName = "comData:MENU_FLOWCHART_" + chapter;
        const string menuBase = "comLib.QD_LIB_FLOWCHART:MAIN_MENU_FLOWCHART";
        const string multiBase = "comLib.QD_LIB_FLOWCHART:MAIN_MENU_FLOWCHART_MULTIPLE";
        var candidates = instances.Where(i => i.Super > 0 && Qualified(i.Super) == BaseClass &&
            Qualified(i.Name).StartsWith(classPrefix, StringComparison.Ordinal)).ToArray();
        var main = instances.Where(i => Qualified(i.Name) == mainName).ToArray();
        Require(main.Length <= 1, "FlowchartMainClassAmbiguous");
        bool multi = main.Length == 1 && Qualified(main[0].Super) == multiBase;
        Require(candidates.Length > 0 && candidates.Length <= 32, "FlowchartChapterClassMissingOrAmbiguous");
        if (!multi)
            Require(candidates.Length == 1 && Qualified(candidates[0].Name) == classPrefix,
                "FlowchartChapterClassMissingOrAmbiguous");
        else
            Require(candidates.Length >= 2 && (main[0].Super > 0), "FlowchartMultipleClassCount");

        var relevant = candidates.Select(i => i.Constructor).ToHashSet();
        if (multi) relevant.Add(main[0].Constructor);
        var bodies = new Dictionary<int, MethodBody>();
        var bodyMethods = new HashSet<int>();
        for (int i = 0, n = a.Count(); i < n; i++)
        {
            int method = a.U30Int();
            Require(method < methodCount && bodyMethods.Add(method), "FlowchartInvalidMethodBody");
            for (int j = 0; j < 4; j++) _ = a.U30();
            int size = a.U30Int(), offset = a.Position;
            var instructions = a.Take(size);
            int exceptions = a.Count();
            for (int j = 0; j < exceptions; j++) for (int k = 0; k < 5; k++) _ = a.U30();
            Traits();
            if (relevant.Contains(method)) bodies.Add(method, new(offset, exceptions, instructions));
        }
        Require(a.Remaining == 0 && relevant.All(bodies.ContainsKey), "FlowchartAbcExtentOrConstructorMissing");

        MethodBody GetBody(Instance instance)
        {
            var body = bodies[instance.Constructor];
            Require(body.Exceptions == 0 && !body.Instructions.IsEmpty, "FlowchartConstructorExceptionHandler");
            return body;
        }
        string StringAt(int index)
        {
            Require(index > 0 && index < strings.Length && strings[index].Length <= 4096, "FlowchartNavigationKey");
            return Decode(strings[index]);
        }
        var registered = new List<RegisteredChart>();
        if (!multi)
            registered.Add(new(candidates[0], null, null));
        else
        {
            // Match the exact straight-line ordered registrations in MENU_FLOWCHART_*.
            // The only supported variants store _flowchartsCount before or after super.
            // The optional final debug branch is validated through its exact return target.
            var m = new Cursor(GetBody(main[0]).Instructions, limits, token);
            void Op(byte opcode, string diagnostic = "FlowchartMultipleRegistration") => Require(m.Byte() == opcode, diagnostic);
            int Property(byte opcode, string expected)
            {
                Op(opcode);
                int value = m.U30Int();
                Require(Qualified(value) == expected, "FlowchartMultipleRegistrationProperty");
                return value;
            }
            void Assign(int expected)
            {
                Op(0x68);
                Require(m.U30Int() == expected, "FlowchartMultipleRegistrationAssignment");
            }
            void Call(byte opcode, int expected, int args)
            {
                Op(opcode);
                Require(m.U30Int() == expected && m.U30Int() == args, "FlowchartMultipleRegistrationCall");
            }
            const string countProperty = multiBase + ":_flowchartsCount";
            const string dataProperty = menuBase + ":_data";
            const string datasProperty = multiBase + ":_datas";
            const string pushProperty = "http://adobe.com/AS3/2006/builtin:push";
            int ReadCount(int property)
            {
                Op(0x24); int count = m.Byte();
                Require(count is >= 2 and <= 32, "FlowchartMultipleDeclaredCount");
                Assign(property); return count;
            }
            RegisteredChart Construct()
            {
                Op(0x5d);
                int candidate = m.U30Int();
                var match = candidates.Where(i => Qualified(i.Name) == Qualified(candidate)).ToArray();
                Require(match.Length == 1, "FlowchartMultipleUnknownClass");
                _ = Property(0x60, BaseClass);
                Op(0x66);
                string character = Qualified(m.U30Int());
                Require(character is ":CHAR_CONNOR" or ":CHAR_KARA" or ":CHAR_MARKUS", "FlowchartMultipleCharacter");
                Op(0x2c); string next = StringAt(m.U30Int());
                Call(0x4a, candidate, 2);
                return new(match[0], character[1..], next);
            }
            Op(0xd0); Op(0x30); Op(0x5e);
            int first = m.U30Int(), declared = 0;
            if (Qualified(first) == countProperty)
            {
                declared = ReadCount(first);
                first = Property(0x5e, dataProperty);
            }
            else Require(Qualified(first) == dataProperty, "FlowchartMultipleFirstProperty");
            registered.Add(Construct());
            Assign(first);
            Op(0xd0); Op(0x49); Require(m.U30Int() == 0, "FlowchartMultipleSuper");
            if (declared == 0) declared = ReadCount(Property(0x5e, countProperty));
            _ = Property(0x60, datasProperty);
            _ = Property(0x60, dataProperty);
            int push = Property(0x4f, pushProperty);
            Require(m.U30Int() == 1, "FlowchartMultiplePushCount");
            for (int i = 1; i < declared; i++)
            {
                _ = Property(0x60, datasProperty);
                registered.Add(Construct());
                Call(0x4f, push, 1);
            }
            Require(registered.Select(x => x.Instance.Name).Distinct().Count() == declared &&
                registered.Count == candidates.Length, "FlowchartMultipleRepeatedOrUnregisteredClass");
            int create = Property(0x5d, multiBase + ":_createManagers");
            Call(0x4f, create, 0);
            if (m.PeekByte() != 0x47)
            {
                int debug = Property(0x5d, "comLib.QD_LIB_COMPONENTS:QD_UI_DATA:IsDebug");
                Call(0x46, debug, 0);
                Op(0x12);
                int jump = m.Byte() | m.Byte() << 8 | m.Byte() << 16;
                int branchStart = m.Position;
                Op(0xd0);
                _ = Property(0x4f, mainName + ":_initDebug");
                Require(m.U30Int() == 0 && jump == m.Position - branchStart, "FlowchartMultipleDebugBranch");
            }
            Op(0x47);
            Require(m.Remaining == 0, "FlowchartMultipleRegistrationTail");
        }

        var proofs = new List<AbcProof>(registered.Count);
        foreach (var row in registered)
        {
            var body = GetBody(row.Instance);
            // Exact constructor grammar, never an XML string search. Multi-chart
            // constructors forward their two registered arguments to the base.
            var b = new Cursor(body.Instructions, limits, token);
            b.Magic(new byte[] { 0xd0, 0x30, 0xd0 }, "FlowchartConstructorLayout");
            b.Magic(multi ? new byte[] { 0xd1, 0xd2, 0x49, 0x02, 0x5e } :
                new byte[] { 0x49, 0x00, 0x5e }, "FlowchartConstructorLayout");
            int find = b.U30Int();
            Require(Qualified(find) == ":content" && b.Byte() == 0x2c, "FlowchartConstructorContent");
            int literal = b.U30Int();
            Require(literal > 0 && literal < strings.Length, "FlowchartContentIndex");
            Require(b.Byte() == 0x68 && b.U30Int() == find && b.Byte() == 0x47 && b.Remaining == 0,
                "FlowchartConstructorAssignment");
            proofs.Add(new(Qualified(row.Instance.Name), row.Instance.Constructor, literal, body.Offset, strings[literal],
                row.Character, row.NextLabel));
        }
        return proofs.AsReadOnly();
    }

    private static (FlowchartXmlElement Data, IReadOnlyList<FlowchartMenuNode> Nodes, IReadOnlyList<FlowchartMenuLink> Links,
        IReadOnlyList<FlowchartStateDependency> StateDependencies) ReadXml(ReadOnlyMemory<byte> bytes, FlowchartMenuLimits limits, CancellationToken token)
    {
        Require(bytes.Length > 0 && bytes.Length <= limits.MaximumXmlBytes, "FlowchartXmlCap");
        string text = Decode(bytes);
        using var sr = new StringReader(text);
        using var xr = XmlReader.Create(sr, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = limits.MaximumXmlBytes,
            MaxCharactersFromEntities = 0
        });
        XDocument xd;
        try { xd = XDocument.Load(xr, LoadOptions.PreserveWhitespace); }
        catch (XmlException ex) { throw new InvalidDataException("FlowchartXmlInvalid", ex); }
        var root = xd.Root ?? throw Error("FlowchartXmlRoot");
        Require(root.Name.LocalName == "data", "FlowchartXmlRoot");
        var ns = root.Name.Namespace;
        var nodeContainers = root.Elements(ns + "nodes").ToArray();
        var linkContainers = root.Elements(ns + "links").ToArray();
        Require(nodeContainers.Length == 1 && linkContainers.Length == 1, "FlowchartXmlContainers");
        int count = 0;
        FlowchartXmlElement Preserve(XElement e, int depth)
        {
            token.ThrowIfCancellationRequested();
            Require(depth <= limits.MaximumXmlDepth && ++count <= limits.MaximumTableItems, "FlowchartXmlStructureCap");
            var attrs = new ReadOnlyDictionary<string, string>(e.Attributes().ToDictionary(x => x.Name.ToString(), x => x.Value));
            return new(e.Name.ToString(), attrs, Array.AsReadOnly(e.Elements().Select(x => Preserve(x, depth + 1)).ToArray()),
                string.Concat(e.Nodes().OfType<XText>().Select(x => x.Value)));
        }
        var preserved = Preserve(root, 1);
        count = 0;
        string Required(XElement e, string key)
        {
            string? s = (string?)e.Attribute(key);
            Require(!string.IsNullOrWhiteSpace(s), "FlowchartMissingAttribute:" + key);
            return s!;
        }
        double Coordinate(XElement e, string key)
        {
            Require(double.TryParse(Required(e, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
                double.IsFinite(value), "FlowchartInvalidCoordinate:" + key);
            return value;
        }
        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        var nodes = new List<FlowchartMenuNode>();
        foreach (var node in nodeContainers[0].Elements(ns + "node"))
        {
            token.ThrowIfCancellationRequested();
            string id = Required(node, "id");
            Require(nodeIds.Add(id), "FlowchartDuplicateNodeId");
            string type = Required(node, "type");
            string? parent = (string?)node.Attribute("parent");
            bool x = node.Attribute("x") is not null, y = node.Attribute("y") is not null, z = node.Attribute("z") is not null;
            bool positioned = x && y && z;
            Require(positioned || (!x && !y && !z && type == "subchoice" && !string.IsNullOrWhiteSpace(parent)),
                "FlowchartNodeLayout");
            nodes.Add(new(id, type, positioned ? Coordinate(node, "x") : null,
                positioned ? Coordinate(node, "y") : null, positioned ? Coordinate(node, "z") : null,
                (string?)node.Attribute("label"), (string?)node.Attribute("variable"), parent, Preserve(node, 1)));
        }
        Require(nodes.Count > 0, "FlowchartEmptyNodes");
        foreach (var node in nodes.Where(n => !n.HasAuthoredPosition))
            Require(node.Parent is not null && node.Parent != node.Id && nodeIds.Contains(node.Parent), "FlowchartUnresolvedSubchoiceParent");
        // Native retrieveTargetNode lowercases the exact variable key and searches the
        // current chart's variable index. Never infer cross-chapter causation from a
        // repeated display key; duplicates remain ambiguous in the editor.
        var variableIndex = nodes.Where(n => !string.IsNullOrEmpty(n.Variable))
            .ToLookup(n => n.Variable!, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<FlowchartConditionDependency> ParseConditions(string? authored)
        {
            if (authored is null) return [];
            var result = new List<FlowchartConditionDependency>();
            foreach (string rawToken in authored.Split('|', StringSplitOptions.None))
            {
                token.ThrowIfCancellationRequested();
                Require(result.Count < limits.MaximumTableItems, "FlowchartConditionCap");
                var fields = rawToken.Split(':', StringSplitOptions.None);
                if (fields.Length != 2 || string.IsNullOrEmpty(fields[0]) ||
                    !int.TryParse(fields[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int state))
                {
                    result.Add(new(rawToken, fields.Length > 0 && fields[0].Length > 0 ? fields[0] : null,
                        null, null, FlowchartDependencyResolution.Malformed));
                    continue;
                }
                var matches = variableIndex[fields[0]].ToArray();
                var resolution = matches.Length == 0 ? FlowchartDependencyResolution.Missing :
                    matches.Length == 1 ? FlowchartDependencyResolution.Exact : FlowchartDependencyResolution.Ambiguous;
                result.Add(new(rawToken, fields[0], state, matches.Length == 1 ? matches[0].Id : null, resolution));
            }
            return result.AsReadOnly();
        }

        var links = new List<FlowchartMenuLink>();
        foreach (var link in linkContainers[0].Elements(ns + "link"))
        {
            token.ThrowIfCancellationRequested();
            string origin = Required(link, "origin"), target = Required(link, "target");
            Require(nodeIds.Contains(origin) && nodeIds.Contains(target), "FlowchartUnresolvedEndpoint");
            links.Add(new(origin, target, (string?)link.Attribute("originPoint"), (string?)link.Attribute("targetPoint"),
                (string?)link.Attribute("offsetOrigin"), (string?)link.Attribute("offsetTarget"), Preserve(link, 1))
                { Conditions = ParseConditions((string?)link.Attribute("conditions")) });
        }

        // Native linkedNodes/node+target resolve by ID within this chart and
        // register state propagation, independent of the ordinary story edges.
        var stateDependencies = new List<FlowchartStateDependency>();
        foreach (var container in root.Elements(ns + "linkedNodes"))
        foreach (var dependency in container.Elements(ns + "linkedNode"))
        {
            token.ThrowIfCancellationRequested();
            string? from = (string?)dependency.Attribute("node"), to = (string?)dependency.Attribute("target");
            var resolution = string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)
                ? FlowchartDependencyResolution.Malformed
                : nodeIds.Contains(from) && nodeIds.Contains(to)
                    ? FlowchartDependencyResolution.Exact : FlowchartDependencyResolution.Missing;
            stateDependencies.Add(new(from, to, resolution, Preserve(dependency, 1)));
        }
        return (preserved, nodes.AsReadOnly(), links.AsReadOnly(), stateDependencies.AsReadOnly());
    }

    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Decode(ReadOnlyMemory<byte> bytes)
    {
        try { return Utf8.GetString(bytes.Span); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("FlowchartInvalidUtf8", ex); }
    }
    private static InvalidDataException Error(string code) => new(code);
    private static void Require(bool condition, string code) { if (!condition) throw Error(code); }

    private sealed class Cursor(ReadOnlyMemory<byte> bytes, FlowchartMenuLimits limits, CancellationToken token)
    {
        public int Position { get; private set; }
        public int Remaining => bytes.Length - Position;
        public ReadOnlyMemory<byte> Take(int n)
        {
            token.ThrowIfCancellationRequested();
            Require(n >= 0 && n <= Remaining, "FlowchartTruncated");
            var result = bytes.Slice(Position, n); Position += n; return result;
        }
        public void Seek(int offset) { Require(offset >= Position && offset <= bytes.Length, "FlowchartInvalidOffset"); Position = offset; }
        public void Skip(int n) => _ = Take(n);
        public byte Byte() => Take(1).Span[0];
        public byte PeekByte() { Require(Remaining > 0, "FlowchartTruncated"); return bytes.Span[Position]; }
        public ushort Half() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2).Span);
        public uint Word() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4).Span);
        public int Length(uint v) { Require(v <= int.MaxValue, "FlowchartLengthOverflow"); return (int)v; }
        public uint Var()
        {
            uint value = 0;
            for (int i = 0; i < 5; i++)
            {
                byte b = Byte();
                Require(i != 4 || b <= 15, "FlowchartVarintOverflow");
                value |= (uint)(b & 127) << (7 * i);
                if ((b & 128) == 0) return value;
            }
            throw Error("FlowchartVarintOverflow");
        }
        public uint U30() { uint v = Var(); Require(v <= 0x3fffffff, "FlowchartU30Overflow"); return v; }
        public int U30Int() => (int)U30();
        public int Count() { int n = U30Int(); Require(n <= limits.MaximumTableItems, "FlowchartTableCap"); return n; }
        public int PoolCount() => Math.Max(0, Count() - 1);
        public void Magic(ReadOnlySpan<byte> expected, string code) => Require(Take(expected.Length).Span.SequenceEqual(expected), code);
        public string LengthString(int n)
        {
            Require(n is > 0 and <= 4096, "FlowchartStringExtent");
            var v = Take(n);
            Require(v.Span.IndexOf((byte)0) < 0, "FlowchartStringContainsNul");
            return Decode(v);
        }
        public string NullTerminatedString()
        {
            int n = bytes.Span[Position..].IndexOf((byte)0);
            Require(n is > 0 and <= 4096, "FlowchartSymbolName");
            string value = Decode(Take(n));
            Skip(1);
            return value;
        }
        public void SkipNullTerminated()
        {
            int n = bytes.Span[Position..].IndexOf((byte)0);
            Require(n >= 0 && n <= 4096, "FlowchartAbcNameTerminator");
            Skip(n + 1);
        }
    }
}
