using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

int passed = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception("Failed: " + name);
    passed++;
    Console.WriteLine("PASS " + name);
}
void Reject(Action action, string diagnostic)
{
    try { action(); }
    catch (InvalidDataException e)
    {
        Check(e.Message.StartsWith(diagnostic, StringComparison.Ordinal), diagnostic);
        return;
    }
    throw new Exception("Expected failure: " + diagnostic);
}

const string good = """
<data title="example" labelPrefix="DEMO" xmlns:extra="urn:fixture" extra:future="ok">
  <nodes>
    <node id="a" type="checkpoint" x="1.5" y="2" z="0" variable="vA" label="textA" extra:future="yes"/>
    <node id="b" type="future-kind" x="-3" y="4" z="0" parent="a">
      <extra:condition state="new"/>
    </node>
  </nodes>
  <links><link origin="a" target="b" originPoint="right" targetPoint="left" offsetOrigin="5" offsetTarget="0" anchors="fixture"/></links>
  <extra:future/>
</data>
""";
var reader = new FlowchartMenuReader();
byte[] fixture = Make(good);
var d = reader.Read(fixture);
Check(d.MenuName == "MENU_FLOWCHART_TEST.gfx" && d.ChapterClass == "comData.menu_flowchart_test:FlowchartTEST", "exact chapter class");
Check(d.ConstructorMethod == 0 && d.ContentStringIndex == 6 && d.Nodes.Count == 2 && d.Links.Count == 1, "bound content and topology");
Check(d.Nodes[0].X == 1.5 && d.Nodes[1].X == -3 && d.Nodes[1].Parent == "a", "authored layout");
Check(d.Data.Attributes["{urn:fixture}future"] == "ok" && d.Nodes[0].Authored.Attributes["{urn:fixture}future"] == "yes", "optional attributes preserved");
Check(d.Nodes[1].Type == "future-kind" && d.Nodes[1].Authored.Children[0].Name == "{urn:fixture}condition", "unknown optional type and nested condition preserved");
Check(d.Links[0].Origin == "a" && d.Links[0].Target == "b" && d.Links[0].Authored.Attributes["anchors"] == "fixture", "authored edge anchors");
Check(reader.Read(Make(good.Replace("<data ", "<data xmlns=\"urn:chart\" "))).Nodes.Count == 2, "namespace-qualified graph");
Check(d.ContentSha256 == Digest(Encoding.UTF8.GetBytes(good)), "content provenance");
Reject(() => reader.Read(Make(good.Replace("id=\"b\"", "id=\"a\""))), "FlowchartDuplicateNodeId");
Reject(() => reader.Read(Make(good.Replace("target=\"b\"", "target=\"missing\""))), "FlowchartUnresolvedEndpoint");
Reject(() => reader.Read(Make(good.Replace("x=\"1.5\"", "x=\"NaN\""))), "FlowchartInvalidCoordinate");
Reject(() => reader.Read(Make(good.Replace("id=\"b\"", "future=\"b\""))), "FlowchartMissingAttribute:id");
Reject(() => reader.Read(Make("<!DOCTYPE data [<!ENTITY x 'bad'>]>" + good)), "FlowchartXmlInvalid");
Reject(() => reader.Read(Make(good, literal: 7)), "FlowchartXmlInvalid"); // unbound decoy cannot replace authored content.
Reject(() => reader.Read(Make(good, findProperty: 2)), "FlowchartConstructorContent");
Reject(() => reader.Read(Make(good, assignmentProperty: 2)), "FlowchartConstructorAssignment");
Reject(() => reader.Read(Make(good, className: "Different")), "FlowchartChapterClassMissingOrAmbiguous");
Reject(() => reader.Read(Make(good, duplicateAbc: true)), "FlowchartAmbiguousAbc");
Reject(() => reader.Read(Make(good, omitEnd: true)), "FlowchartMissingAbcOrEnd");
Reject(() => reader.Read(fixture[..^1]), "FlowchartDescriptorExtent");
Reject(() => reader.Read(fixture, new(MaximumInputBytes: fixture.Length - 1)), "FlowchartInputCap");
Reject(() => reader.Read(fixture, new(MaximumXmlBytes: 64)), "FlowchartXmlCap");
Reject(() => reader.Read(fixture, new(MaximumTableItems: 3)), "FlowchartTableCap");
Reject(() => reader.Read(fixture, new(MaximumTagCount: 1)), "FlowchartTagCap");
Reject(() => reader.Read(fixture, new(MaximumXmlDepth: 2)), "FlowchartXmlStructureCap");
using (var cts = new CancellationTokenSource())
{
    cts.Cancel();
    try { _ = reader.Read(fixture, token: cts.Token); throw new Exception("Cancellation ignored"); }
    catch (OperationCanceledException) { Check(true, "cancellation"); }
}

if (args.Length > 0)
{
    if (args.Length != 2 || args[0] != "--actual") throw new ArgumentException("Usage: --actual <installed index>");
    string indexHash = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    const string sourceHash = "e3d42566b35fbcc8e047ffac01b3a47ed23cb8acb591d394c5bbdaa1599ab622";
    const int ordinal = 137569;
    var snapshot = await new ArchiveReader().OpenAsync(args[1]);
    Check(snapshot.IndexContentId == indexHash, "actual pinned index");
    var r = snapshot.Records[ordinal];
    Check(r.Ordinal == ordinal && r.Type == 18002 && r.Id == 150 && r.Package == 11 &&
        r.Offset == 300062720 && r.StoredSize == 497686 && r.Validity == ResourceValidity.Valid, "actual pinned locator");
    var resource = new ResourceIdentity(snapshot.IndexContentId, ordinal);
    byte[] bytes = await new ArchiveResourceResolver(snapshot).ReadAsync(resource, 0, checked((int)r.StoredSize));
    try
    {
        Check(Digest(bytes) == sourceHash, "actual pinned content");
        using var lease = await new SourceExtentVerifier().AcquireAsync(snapshot,
            [new SourceExtent(r.VolumeName, r.Offset, bytes.Length, sourceHash)], CancellationToken.None,
            maximumBytes: 497686, maximumExtentCount: 1);
        var actual = reader.Read(bytes);
        lease.EnsureUnchanged();
        Check(actual.InputSha256 == sourceHash && actual.Nodes.Count == 14 && actual.Links.Count == 13 &&
            actual.ConstructorMethod == 302 && actual.ContentStringIndex == 2560 &&
            actual.ConstructorOffset == 123518 && actual.GfxOffset == 377 && actual.GfxLength == 236690,
            "actual complete authored graph");
        Check(actual.Nodes.Select(n => n.Id).Distinct().Count() == actual.Nodes.Count &&
            actual.Links.All(l => actual.Nodes.Any(n => n.Id == l.Origin) && actual.Nodes.Any(n => n.Id == l.Target)),
            "actual edge endpoint integrity");
        Check(actual.Nodes.All(n => n.Label is not null && n.Variable is not null) &&
            actual.Links.All(l => l.OriginPoint is not null && l.TargetPoint is not null),
            "actual labels, variables and anchor bindings");
        Console.WriteLine("Actual topology counts only: nodes={0} links={1}", actual.Nodes.Count, actual.Links.Count);
    }
    finally { Array.Clear(bytes); }
}
Console.WriteLine($"Passed {passed} flowchart checks.");

static string Digest(ReadOnlySpan<byte> b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

static byte[] Make(string xml, int literal = 6, int findProperty = 3, int assignmentProperty = 3,
    string className = "FlowchartTEST", bool duplicateAbc = false, bool omitEnd = false)
{
    static void U(BinaryWriter w, int v)
    {
        uint n = checked((uint)v);
        while (n >= 128) { w.Write((byte)(n | 128)); n >>= 7; }
        w.Write((byte)n);
    }
    static void Text(BinaryWriter w, string s)
    { byte[] b = Encoding.UTF8.GetBytes(s); U(w, b.Length); w.Write(b); }
    static void CString(BinaryWriter w, string s)
    { byte[] b = Encoding.UTF8.GetBytes(s); w.Write(b.Length); w.Write(b); }
    static void QName(BinaryWriter w, int ns, int text) { w.Write((byte)7); U(w, ns); U(w, text); }
    const string menu = "MENU_FLOWCHART_TEST.gfx";
    using var am = new MemoryStream();
    using (var a = new BinaryWriter(am, Encoding.UTF8, leaveOpen: true))
    {
        a.Write((ushort)16); a.Write((ushort)46);
        U(a, 1); U(a, 1); U(a, 1); // integer, unsigned, double pools
        U(a, 8);
        foreach (string s in new[] { "comData.menu_flowchart_test", className,
            "comLib.QD_LIB_FLOWCHART.data", "FlowchartData", "content", xml, "not XML" }) Text(a, s);
        U(a, 4);
        foreach (int ns in new[] { 1, 3, 0 }) { a.Write((byte)0x16); U(a, ns); }
        U(a, 1); // namespace-set pool
        U(a, 4); QName(a, 1, 2); QName(a, 2, 4); QName(a, 3, 5);
        U(a, 2); // two method declarations
        for (int i = 0; i < 2; i++) { U(a, 0); U(a, 0); U(a, 0); a.Write((byte)0); }
        U(a, 0); // metadata
        U(a, 1); // one instance/class
        U(a, 1); U(a, 2); a.Write((byte)0); U(a, 0); U(a, 0); U(a, 0);
        U(a, 1); U(a, 0); // class initializer and traits
        U(a, 0); // scripts
        U(a, 1); // one body
        U(a, 0); U(a, 2); U(a, 1); U(a, 0); U(a, 1);
        byte[] body = [0xd0, 0x30, 0xd0, 0x49, 0x00, 0x5e, (byte)findProperty,
            0x2c, (byte)literal, 0x68, (byte)assignmentProperty, 0x47];
        U(a, body.Length); a.Write(body); U(a, 0); U(a, 0);
    }
    byte[] abc = am.ToArray();
    using var gm = new MemoryStream();
    using (var g = new BinaryWriter(gm, Encoding.UTF8, leaveOpen: true))
    {
        g.Write("GFX"u8); g.Write((byte)21); g.Write(0); // backfilled extent
        g.Write((byte)8); g.Write((byte)0); g.Write((ushort)0); g.Write((ushort)1);
        void AbcTag()
        {
            g.Write((ushort)((82 << 6) | 63)); g.Write(abc.Length + 5);
            g.Write((uint)1); g.Write((byte)0); g.Write(abc);
        }
        AbcTag(); if (duplicateAbc) AbcTag();
        if (!omitEnd) g.Write((ushort)0);
    }
    byte[] gfx = gm.ToArray(); BinaryPrimitives.WriteInt32LittleEndian(gfx.AsSpan(4), gfx.Length);
    using var cm = new MemoryStream();
    using (var c = new BinaryWriter(cm, Encoding.UTF8, leaveOpen: true))
    {
        c.Write("COM_CONT"u8); c.Write(6); c.Write(4); c.Write(new byte[20]);
        c.Write("MENU_RES"u8); c.Write(6); c.Write(0); // backfilled extent
        CString(c, menu); CString(c, "fixture");
        c.Write(1f); c.Write(1f); c.Write((byte)1); c.Write(18);
        CString(c, menu); c.Write(gfx.Length); c.Write(gfx);
    }
    byte[] result = cm.ToArray(); BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(48), result.Length - 52);
    return result;
}
