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
        limits ??= new();
        token.ThrowIfCancellationRequested();
        Require(limits.MaximumInputBytes > 0 && limits.MaximumInputBytes <= 64 * 1024 * 1024 &&
            limits.MaximumXmlBytes > 0 && limits.MaximumXmlBytes <= 8 * 1024 * 1024 &&
            limits.MaximumTableItems is > 0 and <= 1000000 && limits.MaximumTagCount is > 0 and <= 1000000 &&
            limits.MaximumXmlDepth is > 0 and <= 256, "FlowchartInvalidLimits");
        Require(input.Length <= limits.MaximumInputBytes, "FlowchartInputCap");
        var c = new Cursor(input, limits, token);
        c.Magic("COM_CONT"u8, "FlowchartContainerMagic");
        Require(c.Word() == 6, "FlowchartContainerVersion");
        int headerSize = c.Length(c.Word());
        Require(headerSize >= 4 && headerSize <= input.Length - 32, "FlowchartContainerHeader");
        c.Seek(32 + headerSize);
        c.Magic("MENU_RES"u8, "FlowchartMenuMagic");
        Require(c.Word() == 6, "FlowchartMenuVersion");
        int descriptorLength = c.Length(c.Word());
        Require(descriptorLength == c.Remaining, "FlowchartDescriptorExtent");
        string menu = c.LengthString(c.Length(c.Word()));
        const string prefix = "MENU_FLOWCHART_";
        Require(menu.StartsWith(prefix, StringComparison.Ordinal) && menu.EndsWith(".gfx", StringComparison.Ordinal),
            "FlowchartMenuName");
        string chapter = menu[prefix.Length..^4];
        Require(chapter.Length is > 0 and <= 32 && chapter.All(ch => char.IsAsciiLetterOrDigit(ch)), "FlowchartChapterName");
        _ = c.LengthString(c.Length(c.Word()));
        Require(float.IsFinite(BitConverter.UInt32BitsToSingle(c.Word())) &&
            float.IsFinite(BitConverter.UInt32BitsToSingle(c.Word())), "FlowchartMenuScale");
        Require(c.Byte() == 1 && c.Word() == 18, "FlowchartGfxFraming");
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
            if (code == 0)
            {
                Require(count == 0 && gc.Remaining == 0, "FlowchartGfxEnd");
                ended = true;
                break;
            }
        }
        Require(ended && !abc.IsEmpty, "FlowchartMissingAbcOrEnd");
        var proof = ReadAbc(abc, chapter, limits, token);
        var (data, nodes, links) = ReadXml(proof.Content, limits, token);
        return new(menu, proof.ClassName, proof.Method, proof.StringIndex, gfxOffset, gfxLength, abcOffset, abc.Length,
            abcOffset + proof.BodyOffset, Sha(input.Span), Sha(proof.Content.Span), data, nodes, links);
    }

    private sealed record AbcProof(string ClassName, int Method, int StringIndex, int BodyOffset, ReadOnlyMemory<byte> Content);
    private sealed record Name(int Kind, int Namespace, int String);
    private sealed record Instance(int Name, int Super, int Constructor);

    private static AbcProof ReadAbc(ReadOnlyMemory<byte> abc, string chapter, FlowchartMenuLimits limits, CancellationToken token)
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
        string expectedClass = "comData.menu_flowchart_" + chapter.ToLowerInvariant() + ":Flowchart" + chapter;
        var candidates = instances.Where(i => Qualified(i.Name) == expectedClass && i.Super > 0 &&
            Qualified(i.Super) == BaseClass).ToArray();
        Require(candidates.Length == 1, "FlowchartChapterClassMissingOrAmbiguous");
        int constructor = candidates[0].Constructor;
        ReadOnlyMemory<byte> body = default;
        int bodyOffset = -1;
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
            if (method == constructor)
            {
                Require(exceptions == 0, "FlowchartConstructorExceptionHandler");
                body = instructions; bodyOffset = offset;
            }
        }
        Require(a.Remaining == 0 && !body.IsEmpty, "FlowchartAbcExtentOrConstructorMissing");

        // Exact straight-line constructor grammar, rather than an XML string search.
        // getlocal0, pushscope, getlocal0, constructsuper 0, findproperty content,
        // pushstring XML, initproperty content, returnvoid.
        var b = new Cursor(body, limits, token);
        b.Magic(new byte[] { 0xd0, 0x30, 0xd0, 0x49, 0x00, 0x5e }, "FlowchartConstructorLayout");
        int find = b.U30Int();
        Require(Qualified(find) == ":content" && b.Byte() == 0x2c, "FlowchartConstructorContent");
        int literal = b.U30Int();
        Require(literal > 0 && literal < strings.Length, "FlowchartContentIndex");
        Require(b.Byte() == 0x68 && b.U30Int() == find && b.Byte() == 0x47 && b.Remaining == 0,
            "FlowchartConstructorAssignment");
        return new(expectedClass, constructor, literal, bodyOffset, strings[literal]);
    }

    private static (FlowchartXmlElement Data, IReadOnlyList<FlowchartMenuNode> Nodes, IReadOnlyList<FlowchartMenuLink> Links)
        ReadXml(ReadOnlyMemory<byte> bytes, FlowchartMenuLimits limits, CancellationToken token)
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
            nodes.Add(new(id, Required(node, "type"), Coordinate(node, "x"), Coordinate(node, "y"), Coordinate(node, "z"),
                (string?)node.Attribute("label"), (string?)node.Attribute("variable"), (string?)node.Attribute("parent"), Preserve(node, 1)));
        }
        Require(nodes.Count > 0, "FlowchartEmptyNodes");
        var links = new List<FlowchartMenuLink>();
        foreach (var link in linkContainers[0].Elements(ns + "link"))
        {
            token.ThrowIfCancellationRequested();
            string origin = Required(link, "origin"), target = Required(link, "target");
            Require(nodeIds.Contains(origin) && nodeIds.Contains(target), "FlowchartUnresolvedEndpoint");
            links.Add(new(origin, target, (string?)link.Attribute("originPoint"), (string?)link.Attribute("targetPoint"),
                (string?)link.Attribute("offsetOrigin"), (string?)link.Attribute("offsetTarget"), Preserve(link, 1)));
        }
        return (preserved, nodes.AsReadOnly(), links.AsReadOnly());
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
        public void SkipNullTerminated()
        {
            int n = bytes.Span[Position..].IndexOf((byte)0);
            Require(n >= 0 && n <= 4096, "FlowchartAbcNameTerminator");
            Skip(n + 1);
        }
    }
}
