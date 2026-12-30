using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Deviant.Archives;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;
using Deviant.Formats.Textures;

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
Check(FlowchartMenuReader.TryReadMenuName(fixture.AsMemory(0, 96), fixture.Length, out string? discovered) &&
    discovered == d.MenuName, "bounded prefix menu discovery");
Check(!FlowchartMenuReader.TryReadMenuName(fixture.AsMemory(0, 96), fixture.Length + 1, out _),
    "prefix validates complete descriptor extent");
Check(!FlowchartMenuReader.TryReadMenuName(fixture.AsMemory(0, 35), fixture.Length, out _),
    "truncated prefix rejected");
Check(!FlowchartMenuReader.TryReadMenuName(new byte[4097], 4097, out _), "prefix cap");
byte[] nonChart = (byte[])fixture.Clone(); nonChart[56] = (byte)'X';
Check(!FlowchartMenuReader.TryReadMenuName(nonChart.AsMemory(0, 96), nonChart.Length, out _),
    "non-flowchart descriptor ignored");
Check(d.ConstructorMethod == 0 && d.ContentStringIndex == 6 && d.Nodes.Count == 2 && d.Links.Count == 1, "bound content and topology");
Check(d.Nodes[0].X == 1.5 && d.Nodes[1].X == -3 && d.Nodes[1].Parent == "a", "authored layout");
Check(d.Data.Attributes["{urn:fixture}future"] == "ok" && d.Nodes[0].Authored.Attributes["{urn:fixture}future"] == "yes", "optional attributes preserved");
Check(d.Nodes[1].Type == "future-kind" && d.Nodes[1].Authored.Children[0].Name == "{urn:fixture}condition", "unknown optional type and nested condition preserved");
Check(d.Links[0].Origin == "a" && d.Links[0].Target == "b" && d.Links[0].Authored.Attributes["anchors"] == "fixture", "authored edge anchors");
Check(reader.Read(Make(good.Replace("<data ", "<data xmlns=\"urn:chart\" "))).Nodes.Count == 2, "namespace-qualified graph");
const string dependencyFixture = """
<data title="fixture" labelPrefix="FIX">
  <nodes>
    <node id="a" type="action" x="0" y="0" z="0" variable="stateA"/>
    <node id="b" type="action" x="150" y="0" z="0" variable="stateB"/>
    <node id="c" type="event" x="300" y="0" z="0" variable="STATEB"/>
  </nodes>
  <links>
    <link origin="a" target="b" conditions="STATEA:1|stateB:1|missing:1|not-qualified|stateA:abc|"/>
    <link origin="b" target="c"/>
  </links>
  <linkedNodes>
    <linkedNode node="a" target="c" future="preserved"/>
    <linkedNode node="b" target="missing"/>
    <linkedNode target="a"/>
  </linkedNodes>
</data>
""";
var dependencies = reader.Read(Make(dependencyFixture));
Check(dependencies.Links.Count == 2 && dependencies.StateDependencies.Count == 3,
    "state propagation separate from ordinary story links");
Check(dependencies.StateDependencies[0] is { SourceNodeId: "a", TargetNodeId: "c", Resolution: FlowchartDependencyResolution.Exact } &&
    dependencies.StateDependencies[0].Authored.Attributes["future"] == "preserved", "exact local state linkage and unknown attributes");
Check(dependencies.StateDependencies[1].Resolution == FlowchartDependencyResolution.Missing &&
    dependencies.StateDependencies[2].Resolution == FlowchartDependencyResolution.Malformed,
    "malformed optional state dependency retained without rejecting graph");
var typed = dependencies.Links[0].Conditions;
Check(typed.Count == 6 && typed[0] is { TargetNodeId: "a", RequiredState: 1, Resolution: FlowchartDependencyResolution.Exact } &&
    typed[0].VariableKey == "STATEA", "condition exact case-insensitive local variable and state operand");
Check(typed[1].Resolution == FlowchartDependencyResolution.Ambiguous && typed[1].TargetNodeId is null &&
    typed[2].Resolution == FlowchartDependencyResolution.Missing && typed[2].TargetNodeId is null,
    "ambiguous and absent local conditions remain unresolved");
Check(typed.Skip(3).All(x => x.Resolution == FlowchartDependencyResolution.Malformed) &&
    typed[3].RawToken == "not-qualified" && typed[4].RawToken == "stateA:abc" && typed[5].RawToken == "",
    "malformed condition tokens retained verbatim");
Check(dependencies.Links[1].Conditions.Count == 0, "absent condition has no invented dependency");
Check(d.ContentSha256 == Digest(Encoding.UTF8.GetBytes(good)), "content provenance");
Check(d.Nodes[0].LocalizationKey == "DEMOtextA" && d.Nodes[1].LocalizationKey is null,
    "exact labelPrefix + label key");
var thumbnail = reader.Read(Make(good, symbols: [(5, "vA")])).Nodes[0];
Check(thumbnail.ThumbnailStatus == FlowchartThumbnailStatus.Exact && thumbnail.ThumbnailBinding == new FlowchartThumbnailBinding(5, "vA"),
    "exact checkpoint variable to symbol class");
Check(reader.Read(Make(good, symbols: [(5, "va")])).Nodes[0].ThumbnailStatus == FlowchartThumbnailStatus.Missing,
    "checkpoint binding is case-sensitive");
Check(reader.Read(Make(good, symbols: [(5, "vA"), (5, "vA")])).Nodes[0].ThumbnailStatus == FlowchartThumbnailStatus.Ambiguous,
    "duplicate exact symbol is ambiguous");
Check(reader.Read(Make(good, symbols: [(5, "vA"), (6, "vA")])).Nodes[0].ThumbnailBinding is null,
    "different symbol IDs remain unresolved");
Check(reader.Read(Make(good, symbols: [(0, "vA")])).Nodes[0].ThumbnailStatus == FlowchartThumbnailStatus.Ambiguous,
    "zero character ID cannot be a checkpoint image");
string nested = good.Replace("type=\"future-kind\" x=\"-3\" y=\"4\" z=\"0\"", "type=\"subchoice\"");
var nestedChart = reader.Read(Make(nested));
Check(!nestedChart.Nodes[1].HasAuthoredPosition && nestedChart.Nodes[1].X is null &&
    nestedChart.Nodes[1].Parent == "a", "native unpositioned subchoice");
Reject(() => reader.Read(Make(nested.Replace("parent=\"a\"", "parent=\"missing\""))), "FlowchartUnresolvedSubchoiceParent");
Reject(() => reader.Read(Make(nested.Replace("type=\"subchoice\"", "type=\"subchoice\" x=\"0\""))), "FlowchartNodeLayout");
Reject(() => reader.Read(Make(nested.Replace("type=\"subchoice\"", "type=\"action\""))), "FlowchartNodeLayout");
var multiple = reader.ReadAll(MakeMulti(good, nested));
Check(multiple.Count == 2 && multiple[0].ChartIndex == 0 && multiple[1].ChartIndex == 1 &&
    multiple.All(x => x.ChartCount == 2), "exact ordered multi-chart registrations");
Check(multiple[0].Character == "CHAR_KARA" && multiple[1].Character == "CHAR_CONNOR" &&
    multiple[0].NextCharacterLabel == "NEXT_FIXTURE" && multiple[1].NextCharacterLabel == "END_FIXTURE",
    "multi constructor character/navigation operands");
Check(multiple[0].Nodes[1].HasAuthoredPosition && !multiple[1].Nodes[1].HasAuthoredPosition &&
    multiple[0].Nodes[0].Id == multiple[1].Nodes[0].Id, "subchart-local IDs and layout");
Check(reader.ReadAll(MakeMulti(good, nested, countBefore: false, debug: true)).Count == 2,
    "multi count-after-super and exact native _initDebug branch");
Reject(() => reader.ReadAll(MakeMulti(good, nested, debug: true, wrongDebugName: true)),
    "FlowchartMultipleRegistrationProperty");
Reject(() => reader.Read(MakeMulti(good, nested)), "FlowchartMultipleCharts");
Reject(() => reader.ReadAll(MakeMulti(good, nested, repeated: true)), "FlowchartMultipleRepeatedOrUnregisteredClass");
Reject(() => reader.ReadAll(MakeMulti(good, nested, count: 1)), "FlowchartMultipleDeclaredCount");
Reject(() => reader.ReadAll(MakeMulti(good, nested, count: 3)), "FlowchartMultipleRegistration");
Reject(() => reader.ReadAll(MakeMulti(good, nested, invalidTail: true)), "FlowchartMultipleRegistrationTail");
Reject(() => reader.ReadAll(MakeMulti(good, nested, duplicateMain: true)), "FlowchartMainClassAmbiguous");
Check(reader.Read(Make(good, descriptorValue: 107)).GfxDescriptorValue == 107, "non-hardcoded descriptor scalar");
Reject(() => reader.Read(Make(good, descriptorValue: 0)), "FlowchartGfxDescriptorValue");
Reject(() => reader.Read(Make(good, gfxFlag: 0)), "FlowchartGfxFraming");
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
Reject(() => reader.Read(Make(good, descriptorValue: 1), new(MaximumTableItems: 3)), "FlowchartTableCap");
Reject(() => reader.Read(fixture, new(MaximumTagCount: 1)), "FlowchartTagCap");
Reject(() => reader.Read(fixture, new(MaximumXmlDepth: 2)), "FlowchartXmlStructureCap");
using (var cts = new CancellationTokenSource())
{
    cts.Cancel();
    try { _ = reader.Read(fixture, token: cts.Token); throw new Exception("Cancellation ignored"); }
    catch (OperationCanceledException) { Check(true, "cancellation"); }
}

var td = new FlowchartThumbnailDecoder();
var tf = MakeThumbnailFixture();
FlowchartThumbnailPreview DecodeThumb((byte[] Bytes, int GfxOffset, int GfxLength) f, ushort id = 5, string cls = "test_image",
    int maxW = 5, int maxH = 3) => td.Decode(f.Bytes, Digest(f.Bytes), f.GfxOffset, f.GfxLength, 1, id, cls, maxW, maxH);
var pixels = DecodeThumb(tf);
Check(pixels.Width == 5 && pixels.Height == 3 && pixels.PaddedWidth == 8 && pixels.PaddedHeight == 4 &&
    pixels.Rgba8.Length == 5 * 3 * 4, "thumbnail nominal crop removes BC3 padding");
bool exactPixels = true;
for (int y = 0; y < 3; y++)
for (int x = 0; x < 5; x++)
{
    byte[] expected = x < 4 ? [255, 0, 0, 255] : [0, 255, 0, 255];
    exactPixels &= pixels.Rgba8.Span.Slice((y * 5 + x) * 4, 4).SequenceEqual(expected);
}
Check(exactPixels, "thumbnail decoded BC3 pixels match independent known blocks");
var smaller = DecodeThumb(tf, maxW: 2, maxH: 2);
Check(smaller.Width == 2 && smaller.Height == 1 && smaller.Rgba8.Length == 8, "thumbnail bounded aspect-preserving resize");
Reject(() => DecodeThumb(tf, id: 7), "FlowchartThumbnailUnresolvedSymbol");
Reject(() => DecodeThumb(tf, cls: "other"), "FlowchartThumbnailUnresolvedSymbol");
Reject(() => DecodeThumb(MakeThumbnailFixture(duplicateSymbol: true)), "FlowchartThumbnailUnresolvedSymbol");
Reject(() => DecodeThumb(MakeThumbnailFixture(rawFormat: 2)), "FlowchartThumbnailUnsupportedImageFormat");
Reject(() => DecodeThumb(MakeThumbnailFixture(ddsFormat: "DXT1")), "FlowchartThumbnailUnsupportedDds");
Reject(() => DecodeThumb(MakeThumbnailFixture(badPaddedWidth: true)), "FlowchartThumbnailPaddedSize");
Reject(() => DecodeThumb(MakeThumbnailFixture(corruptZlib: true)), "FlowchartThumbnailZlib");
Reject(() => DecodeThumb(MakeThumbnailFixture(extraZlib: true)), "FlowchartThumbnailZlib");
Reject(() => DecodeThumb(MakeThumbnailFixture(badFilename: true)), "FlowchartThumbnailEmbeddedRecord");
Reject(() => DecodeThumb(MakeThumbnailFixture(badFooter: true)), "FlowchartThumbnailEmbeddedFooterOrCount");
Reject(() => DecodeThumb(tf, maxW: 513), "FlowchartThumbnailPreviewCap");
Reject(() => td.Decode(tf.Bytes, new string('0', 64), tf.GfxOffset, tf.GfxLength, 1, 5, "test_image"),
    "FlowchartThumbnailSourceChanged");
using (var thumbnailCancellation = new CancellationTokenSource())
{
    thumbnailCancellation.Cancel();
    try
    {
        _ = td.Decode(tf.Bytes, Digest(tf.Bytes), tf.GfxOffset, tf.GfxLength, 1, 5, "test_image",
            token: thumbnailCancellation.Token);
        throw new Exception("Thumbnail cancellation ignored");
    }
    catch (OperationCanceledException) { Check(true, "thumbnail cancellation"); }
}

if (args.Length == 2 && (args[0] == "--family" || args[0] == "--multiple"))
{
    await Family(args[1], args[0] == "--multiple");
}
else if (args.Length == 2 && args[0] == "--dependencies")
{
    const string expectedIndex = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    const string expectedResource = "d987e4fd4cb5d96d21de384ece5930913a75c8f8e491df9805c6e5261195db4f";
    const int ordinal = 137603;
    var snapshot = await new ArchiveReader().OpenAsync(args[1]);
    Check(snapshot.IndexContentId == expectedIndex, "dependency actual pinned index");
    var row = snapshot.Records[ordinal];
    Check(row.Ordinal == ordinal && row.Type == 18002 && row.Id == 181 && row.Package == 11 &&
        row.Offset == 314370048 && row.StoredSize == 1064775 && row.Validity == ResourceValidity.Valid,
        "dependency actual pinned locator");
    var identity = new ResourceIdentity(snapshot.IndexContentId, ordinal);
    byte[] bytes = await new ArchiveResourceResolver(snapshot).ReadAsync(identity, 0, 1064775);
    try
    {
        Check(Digest(bytes) == expectedResource, "dependency actual pinned content");
        using var lease = await new SourceExtentVerifier().AcquireAsync(snapshot,
            [new SourceExtent(row.VolumeName, row.Offset, bytes.Length, expectedResource)], CancellationToken.None,
            maximumBytes: 1064775, maximumExtentCount: 1);
        var actual = reader.Read(bytes);
        lease.EnsureUnchanged();
        Check(actual.Nodes.Count == 122 && actual.Links.Count == 92 &&
            actual.StateDependencies.Count == 41 &&
            actual.StateDependencies.All(x => x.Resolution == FlowchartDependencyResolution.Exact),
            "actual authored 07M local state dependencies");
        var conditions = actual.Links.SelectMany(x => x.Conditions).ToArray();
        Check(actual.Links.Count(x => x.Conditions.Count > 0) == 2 && conditions.Length == 3 &&
            conditions.All(x => x.Resolution == FlowchartDependencyResolution.Exact && x.RequiredState == 1),
            "actual 07M exact local condition operands");
    }
    finally { Array.Clear(bytes); }
}
else if (args.Length > 0)
{
    if (args.Length != 2 || (args[0] != "--actual" && args[0] != "--thumbnail")) throw new ArgumentException("Usage: --actual|--thumbnail <installed index>");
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
        if (args[0] == "--thumbnail")
        {
            var exact = actual.Nodes.Where(n => n.ThumbnailStatus == FlowchartThumbnailStatus.Exact).ToArray();
            Check(exact.Length == 2 && exact.Select(n => n.ThumbnailBinding!.CharacterId).Order().SequenceEqual(new ushort[] { 4, 5 }),
                "actual exact two reviewed thumbnail bindings");
            foreach (var node in exact)
            {
                var binding = node.ThumbnailBinding!;
                var shot = td.Decode(bytes, actual.InputSha256, actual.GfxOffset, actual.GfxLength,
                    actual.GfxDescriptorValue, binding.CharacterId, binding.ClassName);
                string knownDds = binding.CharacterId == 4
                    ? "c27250f95eae11aeeab5b011a454637b5cf32f245fb6f9b735140b463e8f2596"
                    : "cf550c836e86209b33b5330bd1148546055c4d9700db06590e4c48c7f006132e";
                Check(shot.Width == 375 && shot.Height == 128 && shot.NominalWidth == 750 && shot.NominalHeight == 256 &&
                    shot.PaddedWidth == 752 && shot.PaddedHeight == 256 && shot.DdsSha256 == knownDds &&
                    shot.Rgba8.Length == 375 * 128 * 4, "actual verified decoded thumbnail " + binding.CharacterId);
                var rgba = shot.Rgba8.ToArray();
                Check(rgba.Distinct().Count() > 16, "actual nonuniform RGBA " + binding.CharacterId);
                Array.Clear(rgba);
            }
        }
    }
    finally { Array.Clear(bytes); }
}
Console.WriteLine($"Passed {passed} flowchart checks.");

static async Task Family(string input, bool multipleOnly)
{
    // Exact reviewed locator metadata only. Never embed the authored XML/graphics.
    (int Ordinal, uint Id, long Offset, int Size)[] manifest =
    [
        (137557,136,293982208,932938), (137559,142,295004160,1223849),
        (137561,144,296359936,1377487), (137563,145,297922560,697560),
        (137565,146,298696704,616818), (137567,149,299343872,689245),
        (137569,150,300062720,497686), (137571,151,300584960,698398),
        (137573,152,301350912,599762), (137575,153,301987840,888087),
        (137577,154,302966784,681556), (137579,155,303704064,792274),
        (137581,156,304566272,625593), (137583,157,305227776,676739),
        (137585,158,305977344,1029247), (137587,159,307087360,541491),
        (137589,162,307656704,834911), (137591,163,308615168,688536),
        (137593,176,309434368,796661), (137595,177,310290432,930368),
        (137597,178,311285760,683222), (137599,179,312053760,1085838),
        (137601,180,313319424,901417), (137603,181,314370048,1064775),
        (137605,182,315691008,1277252), (137607,183,317122560,1118000),
        (137609,184,318433280,1262967), (137611,185,319889408,1253111),
        (137613,186,321280000,1059420), (137615,187,322539520,1593233),
        (137617,195,324483072,4201219), (137619,196,329496576,6484971)
    ];
    if (multipleOnly) manifest = manifest.Where(x => x.Ordinal is 137605 or 137617 or 137619).ToArray();
    var snapshot = await new ArchiveReader().OpenAsync(input);
    if (snapshot.IndexContentId != "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4" ||
        !snapshot.IndexStamp.Reliable || !snapshot.Volumes.Single(x => x.Package == 11).Stamp.Reliable)
        throw new InvalidDataException("Pinned family index or source stamp mismatch.");
    long declared = manifest.Sum(x => (long)x.Size);
    if (declared != (multipleOnly ? 11963442 : 37804631) || declared > 40_000_000 || manifest.Any(x => x.Size < 1 || x.Size > 8 * 1024 * 1024))
        throw new InvalidDataException("Family cap mismatch.");
    // Preflight every row before reading any resource.
    foreach (var item in manifest)
    {
        var r = snapshot.Records[item.Ordinal];
        if (r.Ordinal != item.Ordinal || r.Type != 18002 || r.Id != item.Id || r.Package != 11 ||
            r.Offset != item.Offset || r.StoredSize != item.Size || r.Validity != ResourceValidity.Valid)
            throw new InvalidDataException("Family locator mismatch.");
    }
    await using var session = ArchiveSourceSession.Acquire(snapshot);
    await session.Session.ValidateIndexAsync();
    var reader = new FlowchartMenuReader();
    var nodeTypes = new Dictionary<string, int>();
    var attrNames = new Dictionary<string, int>();
    var childNames = new Dictionary<string, int>();
    var linkAttrNames = new Dictionary<string, int>();
    int successful = 0, subchartCount = 0, nodeCount = 0, linkCount = 0, keys = 0, conditions = 0, checkpointNodes = 0, matchingSymbols = 0, unpositioned = 0;
    void Inc(Dictionary<string, int> list, string name) => list[name] = list.GetValueOrDefault(name) + 1;
    void Children(FlowchartXmlElement e)
    {
        Inc(childNames, e.Name);
        foreach (var child in e.Children) Children(child);
    }
    foreach (var item in manifest)
    {
        var r = snapshot.Records[item.Ordinal];
        var identity = new ResourceIdentity(snapshot.IndexContentId, item.Ordinal);
        byte[] bytes = await session.Session.ReadAsync(identity, 0, item.Size);
        try
        {
            string sha = Digest(bytes);
            string? expected = item.Ordinal switch
            {
                137569 => "e3d42566b35fbcc8e047ffac01b3a47ed23cb8acb591d394c5bbdaa1599ab622",
                137605 => "5219f55ae84bfb58303db80a930164382edd7b41dc8d527b2c5cef790031bdf8",
                137617 => "a022e2eec7c888121fb385117bec3360508454eff87ec0536f29db7aaf5deeca",
                137619 => "c0578d3ed7fbc968658d5e5a67b98de21f7325f4346dffc443f98ad2fb1f0a96",
                _ => null
            };
            if (expected is not null && sha != expected)
                throw new CryptographicException("Previously qualified family source changed.");
            await session.Session.VerifyAsync([new SourceExtent(r.VolumeName, r.Offset, item.Size, sha)],
                CancellationToken.None, maximumBytes: item.Size, maximumExtentCount: 1);
            session.Session.EnsureCurrent(11);
            IReadOnlyList<FlowchartMenuDocument> charts;
            try { charts = reader.ReadAll(bytes); }
            catch (InvalidDataException e)
            {
                Console.WriteLine($"UNSUPPORTED ordinal={item.Ordinal} native={item.Id} code={e.Message}");
                continue;
            }
            foreach (var chart in charts)
            {
                int nKeys = chart.Nodes.Count(n => n.LocalizationKey is not null);
                int nConditions = chart.Links.Count(x => x.Authored.Attributes.ContainsKey("conditions"));
                int nCheckpoints = chart.Nodes.Count(x => x.Type == "checkpoint");
                int nSymbols = chart.Nodes.Count(x => x.ThumbnailStatus == FlowchartThumbnailStatus.Exact);
                foreach (var n in chart.Nodes)
                {
                    Inc(nodeTypes, n.Type);
                    foreach (var k in n.Authored.Attributes.Keys) Inc(attrNames, k);
                }
                foreach (var l in chart.Links)
                    foreach (var k in l.Authored.Attributes.Keys) Inc(linkAttrNames, k);
                Children(chart.Data);
                subchartCount++; nodeCount += chart.Nodes.Count; linkCount += chart.Links.Count;
                keys += nKeys; conditions += nConditions; checkpointNodes += nCheckpoints; matchingSymbols += nSymbols;
                unpositioned += chart.Nodes.Count(x => !x.HasAuthoredPosition);
                Console.WriteLine($"OK ordinal={item.Ordinal} native={item.Id} subchart={chart.ChartIndex + 1}/{chart.ChartCount} nodes={chart.Nodes.Count} links={chart.Links.Count} keys={nKeys} conditionalLinks={nConditions} checkpointSymbols={nSymbols}/{nCheckpoints}");
            }
            successful++;
        }
        finally { Array.Clear(bytes); }
    }
    session.Session.EnsureCurrent(11);
    Console.WriteLine($"Family parsed={successful}/{manifest.Length}, subcharts={subchartCount}, bytes={declared}, nodes={nodeCount}, unpositioned={unpositioned}, links={linkCount}, keys={keys}, conditionalLinks={conditions}, checkpointSymbols={matchingSymbols}/{checkpointNodes}");
    foreach (var (label, list) in new[] { ("node-type",nodeTypes), ("node-attr",attrNames), ("link-attr",linkAttrNames), ("xml-element",childNames) })
        Console.WriteLine(label + " " + string.Join(", ", list.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}")));
    if (multipleOnly && (successful != 3 || subchartCount != 11))
        throw new InvalidDataException("Not all exact multiple menus qualified.");
}

static (byte[] Bytes, int GfxOffset, int GfxLength) MakeThumbnailFixture(
    ushort rawFormat = 1, string ddsFormat = "DXT5", bool corruptZlib = false, bool extraZlib = false,
    bool badPaddedWidth = false, bool duplicateSymbol = false, bool badFilename = false, bool badFooter = false)
{
    // Synthetic 8x4 BC3 image: first block solid red, second block green,
    // and a declared visible 5x3 extent. No game image content is embedded.
    byte[] dds = new byte[160];
    "DDS "u8.CopyTo(dds);
    void W(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(at), value);
    W(4,124); W(8,0x81007); W(12,4); W(16,badPaddedWidth ? 4u : 8u); W(20,32); W(28,1);
    W(76,32); W(80,4); Encoding.ASCII.GetBytes(ddsFormat).CopyTo(dds,84); W(108,0x1000);
    dds[128] = 255; dds[144] = 255;
    BinaryPrimitives.WriteUInt16LittleEndian(dds.AsSpan(136), 0xf800);
    BinaryPrimitives.WriteUInt16LittleEndian(dds.AsSpan(152), 0x07e0);
    using var zipped = new MemoryStream();
    using (var z = new ZLibStream(zipped, CompressionLevel.Fastest, leaveOpen: true)) z.Write(dds);
    byte[] compressed = zipped.ToArray();
    if (corruptZlib) compressed[^1] ^= 0x80;
    if (extraZlib) compressed = [.. compressed, 1, 2, 3];

    static void ShortString(BinaryWriter w, string text)
    { byte[] b = Encoding.UTF8.GetBytes(text); w.Write((byte)b.Length); w.Write(b); }
    static void LongString(BinaryWriter w, string text)
    { byte[] b = Encoding.UTF8.GetBytes(text); w.Write(b.Length); w.Write(b); }
    static void Tag(BinaryWriter w, int tag, byte[] payload)
    { w.Write((ushort)((tag << 6) | 63)); w.Write(payload.Length); w.Write(payload); }
    using var gm = new MemoryStream();
    using (var g = new BinaryWriter(gm, Encoding.UTF8, leaveOpen: true))
    {
        g.Write("GFX"u8); g.Write((byte)21); g.Write(0); g.Write((byte)8); g.Write((byte)0);
        g.Write((ushort)0); g.Write((ushort)1);
        using var em = new MemoryStream(); using (var e = new BinaryWriter(em, Encoding.UTF8, leaveOpen: true))
        {
            e.Write((ushort)5); e.Write((ushort)0); e.Write(rawFormat); e.Write((ushort)5); e.Write((ushort)3);
            ShortString(e, "test_image"); ShortString(e, "test_image.dds");
        }
        Tag(g, 1009, em.ToArray());
        using var sm = new MemoryStream(); using (var s = new BinaryWriter(sm, Encoding.UTF8, leaveOpen: true))
        {
            s.Write((ushort)(duplicateSymbol ? 2 : 1));
            s.Write((ushort)5); s.Write("test_image"u8); s.Write((byte)0);
            if (duplicateSymbol) { s.Write((ushort)6); s.Write("test_image"u8); s.Write((byte)0); }
        }
        Tag(g, 76, sm.ToArray()); g.Write((ushort)0);
    }
    byte[] gfx = gm.ToArray(); BinaryPrimitives.WriteInt32LittleEndian(gfx.AsSpan(4), gfx.Length);
    using var cm = new MemoryStream();
    int gfxOffset;
    using (var c = new BinaryWriter(cm, Encoding.UTF8, leaveOpen: true))
    {
        c.Write("COM_CONT"u8); c.Write(6); c.Write(4); c.Write(new byte[8]); c.Write((uint)77); c.Write(new byte[8]);
        c.Write("MENU_RES"u8); c.Write(6); c.Write(0);
        LongString(c, "MENU_FLOWCHART_TEST.gfx"); LongString(c, "fixture");
        c.Write(1f); c.Write(1f); c.Write((byte)1); c.Write(1);
        LongString(c, "MENU_FLOWCHART_TEST.gfx"); c.Write(gfx.Length);
        gfxOffset = checked((int)cm.Position); c.Write(gfx);
        LongString(c, badFilename ? "other.dds" : "test_image.dds");
        c.Write(compressed.Length + 4); c.Write(dds.Length); c.Write(compressed);
        c.Write(1); c.Write(badFooter ? 78 : 77); c.Write(0);
    }
    byte[] source = cm.ToArray(); BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(48), source.Length - 52);
    return (source, gfxOffset, gfx.Length);
}

static string Digest(ReadOnlySpan<byte> b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

static byte[] Make(string xml, int literal = 6, int findProperty = 3, int assignmentProperty = 3,
    string className = "FlowchartTEST", bool duplicateAbc = false, bool omitEnd = false,
    int descriptorValue = 18, byte gfxFlag = 1, (ushort Id, string Name)[]? symbols = null)
{
    static void U(BinaryWriter w, int v)
    {
        uint n = checked((uint)v);
        while (n >= 128) { w.Write((byte)(n | 128)); n >>= 7; }
        w.Write((byte)n);
    }
    static void Text(BinaryWriter w, string s)
    { byte[] b = Encoding.UTF8.GetBytes(s); U(w, b.Length); w.Write(b); }
    static void QName(BinaryWriter w, int ns, int text) { w.Write((byte)7); U(w, ns); U(w, text); }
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
    return Wrap(am.ToArray(), duplicateAbc, omitEnd, descriptorValue, gfxFlag, symbols);
}

static byte[] MakeMulti(string xmlA, string xmlB, bool countBefore = true, bool debug = false,
    bool repeated = false, int count = 2, bool invalidTail = false, bool duplicateMain = false, bool wrongDebugName = false)
{
    const string dataClass = "comLib.QD_LIB_FLOWCHART.data:FlowchartData";
    const string menuBase = "comLib.QD_LIB_FLOWCHART:MAIN_MENU_FLOWCHART";
    const string multiBase = "comLib.QD_LIB_FLOWCHART:MAIN_MENU_FLOWCHART_MULTIPLE";
    const string mainClass = "comData:MENU_FLOWCHART_TEST";
    string[] qnames =
    [
        "comData.menu_flowchart_test:FlowchartTESTA",
        "comData.menu_flowchart_test:FlowchartTESTB",
        dataClass, mainClass, multiBase, ":content",
        menuBase + ":_data", multiBase + ":_datas", multiBase + ":_flowchartsCount",
        ":CHAR_KARA", ":CHAR_CONNOR", "http://adobe.com/AS3/2006/builtin:push",
        multiBase + ":_createManagers", "comLib.QD_LIB_COMPONENTS:QD_UI_DATA:IsDebug", mainClass + (wrongDebugName ? ":initDebug" : ":_initDebug")
    ];
    List<string> texts = ["", xmlA, xmlB, "NEXT_FIXTURE", "END_FIXTURE"];
    List<string> spaces = [""];
    int StringId(string v)
    {
        int i = texts.IndexOf(v); if (i >= 0) return i;
        texts.Add(v); return texts.Count - 1;
    }
    var names = new List<(int Namespace, int Text)>();
    foreach (string q in qnames)
    {
        int split = q.LastIndexOf(':'); string ns = q[..split], text = q[(split + 1)..];
        int nsid = spaces.IndexOf(ns);
        if (nsid < 0) { spaces.Add(ns); nsid = spaces.Count - 1; }
        _ = StringId(ns);
        names.Add((nsid + 1, StringId(text)));
    }
    int QNameId(string v) => Array.IndexOf(qnames, v) + 1;
    static void U(BinaryWriter w, int v)
    {
        uint n = checked((uint)v); while (n >= 128) { w.Write((byte)(n | 128)); n >>= 7; } w.Write((byte)n);
    }
    byte[] DataConstructor(int literal)
    {
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write(new byte[] { 0xd0, 0x30, 0xd0, 0xd1, 0xd2, 0x49, 2, 0x5e });
        U(w, QNameId(":content")); w.Write((byte)0x2c); U(w, literal);
        w.Write((byte)0x68); U(w, QNameId(":content")); w.Write((byte)0x47);
        return m.ToArray();
    }
    byte[] MainConstructor()
    {
        using var m = new MemoryStream(); using var w = new BinaryWriter(m);
        void Named(byte op, string name) { w.Write(op); U(w, QNameId(name)); }
        void Call(byte op, string name, int args) { Named(op, name); U(w, args); }
        void Count() { Named(0x5e, multiBase + ":_flowchartsCount"); w.Write((byte)0x24); w.Write((byte)count); Named(0x68, multiBase + ":_flowchartsCount"); }
        void Construct(string name, string character, int next)
        {
            Named(0x5d, name); Named(0x60, dataClass); Named(0x66, character);
            w.Write((byte)0x2c); U(w, next); Call(0x4a, name, 2);
        }
        w.Write(new byte[] { 0xd0, 0x30 });
        if (countBefore) Count();
        Named(0x5e, menuBase + ":_data"); Construct(qnames[0], ":CHAR_KARA", 3); Named(0x68, menuBase + ":_data");
        w.Write(new byte[] { 0xd0, 0x49, 0 });
        if (!countBefore) Count();
        Named(0x60, multiBase + ":_datas"); Named(0x60, menuBase + ":_data"); Call(0x4f, qnames[11], 1);
        Named(0x60, multiBase + ":_datas"); Construct(qnames[repeated ? 0 : 1], ":CHAR_CONNOR", 4); Call(0x4f, qnames[11], 1);
        Named(0x5d, multiBase + ":_createManagers"); Call(0x4f, multiBase + ":_createManagers", 0);
        if (debug)
        {
            Named(0x5d, qnames[13]); Call(0x46, qnames[13], 0);
            w.Write(new byte[] { 0x12, 4, 0, 0, 0xd0 }); Call(0x4f, qnames[14], 0);
        }
        w.Write((byte)0x47);
        if (invalidTail) w.Write((byte)0x02);
        return m.ToArray();
    }
    using var am = new MemoryStream();
    using (var a = new BinaryWriter(am, Encoding.UTF8, leaveOpen: true))
    {
        a.Write((ushort)16); a.Write((ushort)46);
        U(a, 1); U(a, 1); U(a, 1);
        U(a, texts.Count);
        foreach (string text in texts.Skip(1))
        { byte[] b = Encoding.UTF8.GetBytes(text); U(a, b.Length); a.Write(b); }
        U(a, spaces.Count + 1);
        foreach (string ns in spaces) { a.Write((byte)0x16); U(a, StringId(ns)); }
        U(a, 1); U(a, names.Count + 1);
        foreach (var n in names) { a.Write((byte)7); U(a, n.Namespace); U(a, n.Text); }
        U(a, 4);
        for (int i = 0; i < 4; i++) { U(a, 0); U(a, 0); U(a, 0); a.Write((byte)0); }
        U(a, 0);
        int instances = duplicateMain ? 4 : 3;
        U(a, instances);
        void Instance(int nm, int parent, int method)
        { U(a, nm); U(a, parent); a.Write((byte)0); U(a, 0); U(a, method); U(a, 0); }
        Instance(1, 3, 0); Instance(2, 3, 1); Instance(4, 5, 2);
        if (duplicateMain) Instance(4, 5, 2);
        for (int i = 0; i < instances; i++) { U(a, 3); U(a, 0); }
        U(a, 0); U(a, 3);
        byte[][] bodies = [DataConstructor(1), DataConstructor(2), MainConstructor()];
        for (int i = 0; i < bodies.Length; i++)
        {
            U(a, i); U(a, 6); U(a, 3); U(a, 0); U(a, 1);
            U(a, bodies[i].Length); a.Write(bodies[i]); U(a, 0); U(a, 0);
        }
    }
    return Wrap(am.ToArray(), false, false, 18, 1);
}

static byte[] Wrap(byte[] abc, bool duplicateAbc, bool omitEnd, int descriptorValue, byte gfxFlag,
    (ushort Id, string Name)[]? symbols = null)
{
    static void CString(BinaryWriter w, string s)
    { byte[] b = Encoding.UTF8.GetBytes(s); w.Write(b.Length); w.Write(b); }
    const string menu = "MENU_FLOWCHART_TEST.gfx";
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
        if (symbols is not null)
        {
            using var sm = new MemoryStream(); using var sw = new BinaryWriter(sm);
            sw.Write((ushort)symbols.Length);
            foreach (var symbol in symbols)
            { sw.Write(symbol.Id); sw.Write(Encoding.UTF8.GetBytes(symbol.Name)); sw.Write((byte)0); }
            byte[] table = sm.ToArray();
            g.Write((ushort)((76 << 6) | 63)); g.Write(table.Length); g.Write(table);
        }
        if (!omitEnd) g.Write((ushort)0);
    }
    byte[] gfx = gm.ToArray(); BinaryPrimitives.WriteInt32LittleEndian(gfx.AsSpan(4), gfx.Length);
    using var cm = new MemoryStream();
    using (var c = new BinaryWriter(cm, Encoding.UTF8, leaveOpen: true))
    {
        c.Write("COM_CONT"u8); c.Write(6); c.Write(4); c.Write(new byte[20]);
        c.Write("MENU_RES"u8); c.Write(6); c.Write(0); // backfilled extent
        CString(c, menu); CString(c, "fixture");
        c.Write(1f); c.Write(1f); c.Write(gfxFlag); c.Write(descriptorValue);
        CString(c, menu); c.Write(gfx.Length); c.Write(gfx);
    }
    byte[] result = cm.ToArray(); BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(48), result.Length - 52);
    return result;
}
