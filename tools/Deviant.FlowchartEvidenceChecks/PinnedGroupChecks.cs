using System.Security.Cryptography;
using System.Text;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

internal static class PinnedGroupChecks
{
    private const string IndexHash = "e1a97a33ae8c9e651266dc2370aa5e18b64db697bc83b77f16c84031b62c36a4";
    private const int IndexSize = 10_465_049;
    private const ulong GuiOwner = 0xa89927c5a6b56861;
    private const string FunFair = "961660e8-5056-4b12-a4b1-d9d47f253940";
    private const string Jericho = "2bea2270-d13e-4ed9-9ea3-20451407404d";
    private sealed record Pin(int Ordinal, uint Id, int At, int Size, string Hash, ulong Owner, string Context);

    private static readonly Pin[] Groups =
    [
        new(256,7449,1466368,24359,"d1b5298e6a0c99725c7a2e24ea2716e650c67e1875c3ff17f60454f35ebd7770",0xcb7b9a539c805a61,""),
        new(292,7387,2007040,2694,"7ba3449c8c1db8bed8e5386fb633abf31bca6ad62fb466e2ec6add78d4a57d65",GuiOwner,FunFair),
        new(245,7443,1220608,11252,"6c935c8b93874b8bfad500a0f717c9392bd4f7b2c03170890c1e0397786a34c2",0x2bb2740687151e12,""),
        new(281,7394,1961984,2692,"e372a2cf43222b1693bf8811c8e98995298bc9c73a291e087f28f659922ebbee",GuiOwner,Jericho)
    ];

    public static void Run(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        Require(Groups.Sum(p => p.Size) == 40997, "Group input cap");
        using var index = File.OpenHandle(Path.Combine(directory, "BigFile_PC.idx"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Require(RandomAccess.GetLength(index) == IndexSize, "Index length");
        var bytes = new byte[IndexSize];
        ReadExactly(index, bytes, 0, token);
        Require(Convert.ToHexStringLower(SHA256.HashData(bytes)) == IndexHash, "Index hash");
        var rows = new Dictionary<int, ResourceRecord>();
        foreach (var p in Groups)
        {
            var row = IndexLayout.ReadRecord(bytes.AsSpan(IndexLayout.HeaderLength + p.Ordinal * IndexLayout.RecordLength,
                IndexLayout.RecordLength), p.Ordinal, "BigFile_PC");
            Require(row.Type == 19000 && row.Id == p.Id && row.Package == 0 &&
                row.Offset == p.At && row.StoredSize == p.Size, $"Locator {p.Ordinal}");
            rows.Add(p.Ordinal, row);
        }

        using var volume = File.OpenHandle(Path.Combine(directory, "BigFile_PC.dat"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var revision = new SourceRevision(IndexHash, "selected-groups:" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(Groups.Select(g => g.Hash))))));
        var results = new Dictionary<int, FlowchartVariableContainer>();
        foreach (var p in Groups)
        {
            var raw = new byte[p.Size];
            try
            {
                ReadExactly(volume, raw, p.At, token);
                Require(Convert.ToHexStringLower(SHA256.HashData(raw)) == p.Hash, $"Payload {p.Ordinal}");
                FlowchartVariableContainer Read(FlowchartVariableOwner owner) =>
                    FlowchartVariableBindingReader.Read(raw, rows[p.Ordinal], new(IndexHash, p.Ordinal),
                        revision, new("BigFile_PC.dat", p.At, p.Size, p.Hash), owner, token);
                var group = Read(new(p.Owner, p.Context));
                Require(group.Owner.ObjectId == BitConverter.ToUInt64(Slice(raw, group.OwnerExtent)), "Owner extent");
                if (p.Owner == GuiOwner)
                    Require(group.ContextExtent is { } context && Text(raw, context) == p.Context, "Context extent");
                foreach (var v in group.Variables)
                {
                    Require(Text(raw, v.NameExtent) == v.Name && Text(raw, v.IdExtent) == v.Id.ToString("D"), "Variable spans");
                    if (v.ObjectReference is { } r)
                        Require(BitConverter.ToUInt64(Slice(raw, r.ObjectIdExtent)) == r.Target.ObjectId &&
                            Text(raw, r.ContextExtent) == r.Target.Context, "Reference spans");
                }
                var wrong = p.Owner == GuiOwner ? new FlowchartVariableOwner(GuiOwner, p.Context == FunFair ? Jericho : FunFair)
                    : new FlowchartVariableOwner(p.Ordinal == 256 ? Groups[2].Owner : Groups[0].Owner, "");
                try { Read(wrong); throw new InvalidDataException("Accepted another chapter's owner or context."); }
                catch (InvalidDataException ex) when (ex.Message == "Variable owner or context missing.") { }
                results.Add(p.Ordinal, group);
                Console.WriteLine($"Verified group {p.Ordinal}/{p.Id}, {group.Variables.Count} declarations, rejected swapped scope.");
            }
            finally { Array.Clear(raw); }
        }

        VerifyPair(results[256], results[292], 76, 0x27f602bd27e120bd);
        VerifyPair(results[245], results[281], 30, 0x6c036b0502231f71);
        VerifyKey(results[256], "07K_huntersArrive", "ea1e0798-eecf-4dce-9a82-2a058a56fe66", 17495, 17569);
        VerifyKey(results[256], "07K_attackThreaten", "e66915ab-0a8a-4b1c-9903-1e90fc5c56b9", 15252, 15327);
        VerifyKey(results[245], "05M_magazine01", "396a8ace-91fb-48e1-ab6d-1d1a1ff3fc19", 10546, 10617);
        VerifyKey(results[245], "05M_magazine02", "8bdff754-169d-43ee-88b3-ad141699d361", 10822, 10893);
        Console.WriteLine("Verified four pinned groups, separate active and save references, and four variable pairs.");
    }

    private static void VerifyPair(FlowchartVariableContainer variables, FlowchartVariableContainer gui,
        int count, ulong savedOwner)
    {
        Require(variables.Variables.Count == count, "Variable count");
        var active = gui.Variables.Single(v => v.Id == Guid.Parse("97e8c13f-1a67-4cca-a28e-20a454bc2099"));
        var saved = gui.Variables.Single(v => v.Id == Guid.Parse("adce7df3-647c-4753-9574-739247794719"));
        Require(active.ObjectReference?.Target == variables.Owner && savedOwner != variables.Owner.ObjectId &&
            saved.ObjectReference?.Target == new FlowchartVariableOwner(savedOwner, ""),
            $"Unexpected GUI references {gui.GroupId}, type hashes {active.ValueTypeHash:X8}/{saved.ValueTypeHash:X8}");
    }

    private static void VerifyKey(FlowchartVariableContainer table, string name, string id, int nameAt, int idAt)
    {
        var field = table.Variables.Single(v => v.Name == name);
        Require(field.Id == Guid.Parse(id) && field.NameExtent.Offset == nameAt && field.IdExtent.Offset == idAt, name);
    }

    private static ReadOnlySpan<byte> Slice(byte[] raw, DecodedExtent e) =>
        raw.AsSpan(checked((int)e.Offset), checked((int)e.Length));
    private static string Text(byte[] raw, DecodedExtent e) => Encoding.UTF8.GetString(Slice(raw, e));

    private static void ReadExactly(Microsoft.Win32.SafeHandles.SafeFileHandle file, Span<byte> bytes,
        long offset, CancellationToken token)
    {
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int read = RandomAccess.Read(file, bytes, offset);
            if (read == 0) throw new EndOfStreamException();
            bytes = bytes[read..];
            offset += read;
        }
    }

    private static void Require(bool ok, string check)
    {
        if (!ok) throw new InvalidDataException(check);
    }
}
