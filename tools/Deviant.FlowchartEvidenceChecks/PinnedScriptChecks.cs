using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;
using Operation = Deviant.Formats.Narrative.FlowchartVariableOperation;

internal static class PinnedScriptChecks
{
    private const string IndexHash = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private const int IndexBytes = 10_465_049;
    private const ulong CrossScene = 0x15d77ed32e94a855, Jericho = 0x2bb2740687151e12, Fair = 0xcb7b9a539c805a61;
    private const string HighwaySeen = "16380b6e-3afd-4145-abef-9b5e264212ce";
    private sealed record Pin(int Ordinal, uint Id, uint Package, int Offset, int Size, int Chunk, string Root, string Sha);
    private static readonly Pin[] Pins =
    [
        new(196025,1180,14,1139648512,142588,0,"{10286685ca0f62d4}02 CHASE - HIGHWAY",
            "5a3d9f4561984b3b28b2366c810d6f050cae2be9297cc7c4529deb56bab59060"),
        new(211301,344,15,1115361280,237528,2,"{26a399992262a192}Intro_Boat",
            "53e0099413b617089398423cdcc148a3515b2cfb5168b27172b42113eb8cf462"),
        new(137265,1099,11,275601408,37427,0,"{2e60a21556b10d82}FC Jericho - Update",
            "0e562e6cbef4f769e7483b8d331df2c096fafae1b5195500ba3e9a00afc1cb69"),
        new(137263,1097,11,275357696,97280,0,"{516c2a3d2a00ba28}FC Fun Fair - Update",
            "1dfc4735f1e41c81b9f75b87449aa72424179c8362b56ca6767a809a2f632702")
    ];

    public static void Run(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        Require(Pins.Sum(x => x.Size) == 514823 && Pins.Select(x => x.Ordinal).Distinct().Count() == 4,
            "Unexpected script input budget");
        using var index = File.OpenHandle(Path.Combine(directory, "BigFile_PC.idx"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(RandomAccess.GetLength(index) == IndexBytes, "Index length");
        var data = ReadOnce(index, 0, IndexBytes, token);
        Require(Convert.ToHexStringLower(SHA256.HashData(data)) == IndexHash, "Index SHA-256");
        foreach (var pin in Pins)
        {
            var row = IndexLayout.ReadRecord(data.AsSpan(IndexLayout.HeaderLength + pin.Ordinal * IndexLayout.RecordLength,
                IndexLayout.RecordLength), pin.Ordinal, "BigFile_PC");
            Require(row.Type == 63 && row.Package == pin.Package && row.Id == pin.Id &&
                row.Offset == pin.Offset && row.StoredSize == pin.Size, $"Script locator {pin.Ordinal}");
        }
        var revision = new SourceRevision(IndexHash, "selected-scripts:" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(Pins.Select(p => p.Sha))))));
        foreach (var pin in Pins) Verify(directory, revision, pin, token);
        Console.WriteLine("PASS four pinned chunks, 514823 bundle bytes and one index read.");
    }

    private static byte[] ReadOnce(Microsoft.Win32.SafeHandles.SafeFileHandle file, int offset, int length, CancellationToken token)
    {
        var buffer = new byte[length];
        for (int at = 0; at < length;)
        {
            token.ThrowIfCancellationRequested();
            int count = RandomAccess.Read(file, buffer.AsSpan(at), checked(offset + at));
            if (count == 0) throw new EndOfStreamException();
            at += count;
        }
        return buffer;
    }

    private static void Verify(string directory, SourceRevision revision, Pin pin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = IndexLayout.VolumeName("BigFile_PC", pin.Package);
        using var file = File.OpenHandle(Path.Combine(directory, name), FileMode.Open, FileAccess.Read, FileShare.Read);
        var raw = ReadOnce(file, pin.Offset, pin.Size, token);
        try
        {
            Require(Convert.ToHexStringLower(SHA256.HashData(raw)) == pin.Sha, $"Payload SHA-256 {pin.Ordinal}");
            var id = new ResourceIdentity(IndexHash, pin.Ordinal);
            var source = new SourceExtent(name, pin.Offset, pin.Size, pin.Sha);
            var selected = new ScriptBundleInspectionReader().Read(raw, id, revision, new(id, 0, raw.Length),
                [source], pin.Chunk, new(MaximumInputBytes: pin.Size, MaximumRetainedBytes: 16 << 20),
                new(MaximumChunkBytes: pin.Size, MaximumRetainedBytes: 32 << 20), token);
            if (selected.LuaChunk?.Value is not { } chunk || selected.SelectedChunk is not { } member)
                throw new InvalidDataException($"Decode {pin.Ordinal}/{pin.Chunk}: " +
                    string.Join(", ", selected.LuaChunk?.Diagnostics ?? selected.Bundle.Diagnostics));
            Require(chunk.RootPrototype.SourceName.DisplayText == pin.Root &&
                chunk.Identity == id with { MemberPath = $"script/chunk/{pin.Chunk}" } &&
                chunk.InputExtent == member.BytecodeSpan, "Unexpected chunk source");
            Console.WriteLine($"Verified {pin.Ordinal}/chunk/{pin.Chunk} bytes {member.BytecodeSpan.Length}.");
            var operands = Lua51OperandReader.Read(selected.LuaChunk, new(MaximumAnalysisBytes: 32 << 20), token);
            var report = FlowchartScriptEvidenceReader.Read(operands, token);
            Require(report.Source.PhysicalSources.SequenceEqual([source]) && report.Source.Revision == revision &&
                report.Source.ChunkSha256 == Convert.ToHexStringLower(SHA256.HashData(member.BytecodeBytes.Span)), "Provenance");
            Console.WriteLine($"Static accesses {report.Accesses.Count}, diagnostics {report.Issues.Count}.");
            try { VerifySites(pin, operands, report); }
            catch (InvalidDataException)
            {
                foreach (var issue in report.Issues.Take(12))
                    Console.WriteLine($"{issue.Prototype.MemberPath} PC {issue.Pc}: {issue.Reason}");
                throw;
            }
        }
        finally { Array.Clear(raw); }
    }

    private static void VerifySites(Pin pin, Lua51OperandEvidence operands, FlowchartScriptEvidence report)
    {
        string PathOf(int index) => $"script/chunk/{pin.Chunk}/proto/0/0/{index}";
        FlowchartVariableAccess Check(int index, int pc, Operation op, ulong owner, string guid,
            int? number = null, bool? flag = null)
        {
            var matches = report.Accesses.Where(a => a.Call.Site.Prototype.MemberPath == PathOf(index) &&
                a.Call.Site.Pc == pc).ToArray();
            string site = $"{pin.Ordinal} {PathOf(index)} PC {pc}";
            Require(matches.Length == 1, $"Missing or ambiguous variable access at {site}");
            var access = matches[0];
            Require(access.Operation == op && access.Owner == new FlowchartVariableOwner(owner, "") &&
                access.VariableId == Guid.Parse(guid) && access.IntegerValue == number && access.BooleanValue == flag,
                $"Contradictory operands at {site}");
            Console.WriteLine($"PASS {site} {op} at bundle byte {access.Call.Site.Extent.Offset}.");
            return access;
        }

        switch (pin.Ordinal)
        {
            case 196025:
                Check(138, 10, Operation.WriteBool, CrossScene, HighwaySeen, flag: true);
                break;
            case 211301:
                Check(7, 9, Operation.ReadBool, CrossScene, HighwaySeen);
                Check(9, 27, Operation.ReadBool, CrossScene, HighwaySeen);
                break;
            case 137265:
                var read = Check(3, 9, Operation.ReadBool, CrossScene, HighwaySeen);
                // Keep the guarded dispatch and its local closure assignment separate from the write.
                foreach (var (pc, block, required, writer) in new[] { (16, "SCRIPT_BLOCK_26", true, 22), (22, "SCRIPT_BLOCK_27", false, 23) })
                {
                    var dispatch = operands.Calls.Where(c => c.Site.Prototype == read.Call.Site.Prototype && c.Site.Pc == pc).ToArray();
                    Require(dispatch is [{ Conditions: [{ Operation: "TEST", Site.Pc: 10, Left.Kind: Lua51ValueKind.CallResult } guard] }]
                        && guard.Left.Site == read.Call.Site && guard.Required == required &&
                        dispatch[0].Function is { Key.Text: "Run", Input.Key.Text: { } node } && node == block,
                        $"Unresolved local branch {PathOf(3)} PC {pc}");
                    Require(operands.ClosureFields.Count(f => f.Field == "Run" &&
                        f.Closure.Closure?.MemberPath == PathOf(writer)) == 1, $"Unresolved writer closure {PathOf(writer)}");
                }
                Check(22, 10, Operation.WriteInt, Jericho, "396a8ace-91fb-48e1-ab6d-1d1a1ff3fc19", 2);
                Check(23, 10, Operation.WriteInt, Jericho, "8bdff754-169d-43ee-88b3-ad141699d361", 2);
                break;
            case 137263:
                var writes = report.Accesses.Where(a => a.Operation == Operation.WriteInt).ToArray();
                Require(writes.Length == 99 && writes.All(a => a.Owner == new FlowchartVariableOwner(Fair, "")) &&
                    writes.Count(a => a.IntegerValue == 1) == 24 && writes.Count(a => a.IntegerValue == 2) == 75 &&
                    writes.Select(a => a.VariableId).Distinct().Count() == 75, "Fun Fair write distribution");
                for (int i = 4; i <= 86; i++)
                    Require(writes.Any(a => a.Call.Site.Prototype.MemberPath == PathOf(i) && a.Call.Site.Pc == 10),
                        $"Missing writer {PathOf(i)} PC 10");
                Check(52, 10, Operation.WriteInt, Fair, "ea1e0798-eecf-4dce-9a82-2a058a56fe66", 2);
                Check(43, 10, Operation.WriteInt, Fair, "e66915ab-0a8a-4b1c-9903-1e90fc5c56b9", 2);
                Check(53, 10, Operation.WriteInt, Fair, "86badbb4-a84f-4889-a948-2e00e360ee40", 2);
                Check(71, 10, Operation.WriteInt, Fair, "240c4cf4-6df5-411f-9b02-b211865b24cb", 2);
                Console.WriteLine("PASS 83 writer blocks, 99 writes and 75 distinct local IDs.");
                break;
        }
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }
}
