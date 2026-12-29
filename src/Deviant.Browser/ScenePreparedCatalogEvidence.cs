using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Deviant.Assets;
using Deviant.Core;
using System.Numerics;

namespace Deviant.Browser;

/// <summary>Optional pointer-free witness covered by existing prepared-scene source verification.</summary>
internal static class ScenePreparedCatalogEvidence
{
    internal const int MaximumJsonBytes=512*1024;
    private static readonly JsonSerializerOptions json=new(){IncludeFields=true,MaxDepth=96};
    internal static JsonElement? Pack(SettledSceneCatalogEvidence? value,SourceRevision revision,IReadOnlyList<SourceExtent> extents,CancellationToken token)
    {
        if(!Valid(value,value?.SceneOwner,revision,extents,null,token))return null;
        try
        {
            var buffer=new LimitedJsonBuffer();
            using(var writer=new Utf8JsonWriter(buffer))JsonSerializer.Serialize(writer,value,json);
            using var doc=JsonDocument.Parse(buffer.Written);
            return doc.RootElement.Clone();
        }
        catch(Exception error) when(error is JsonException or ArgumentException or InvalidOperationException or InvalidDataException or OverflowException){return null;}
    }

    internal static SettledSceneCatalogEvidence? Restore(JsonElement? raw,ResourceIdentity? scene,SourceRevision revision,
        IReadOnlyList<SourceExtent> extents,ArchiveSnapshot? archive,AssetMemoryBudget budget,List<IDisposable> resources,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(scene is null||raw is not {ValueKind:JsonValueKind.Object} element)return null;
        AssetMemoryBudget.Reservation? ownership=null;
        try
        {
            if(!element.TryGetProperty("Candidates",out var rows)||rows.ValueKind!=JsonValueKind.Array||
                rows.GetArrayLength()>SceneCatalogTraversalCapture.MaximumCapture||
                !element.TryGetProperty("AuthoredTerminals",out var terms)||terms.ValueKind!=JsonValueKind.Array||
                terms.GetArrayLength()>SceneCatalogTraversalCapture.MaximumTerminalCapture)return null;
            using var noPrompt=budget.UseAdmission(null);
            using var scratch=budget.Reserve(checked(MaximumJsonBytes+extents.Count*64L),"prepared scene witness validation");
            var buffer=new LimitedJsonBuffer();
            using(var writer=new Utf8JsonWriter(buffer))element.WriteTo(writer);
            ownership=budget.Reserve(checked(buffer.Length*6L+65536),"prepared scene authored witness");
            var value=element.Deserialize<SettledSceneCatalogEvidence>(json);
            if(!Valid(value,scene,revision,extents,archive,token))return null;
            resources.Add(ownership);ownership=null;
            return value;
        }
        catch(ArchiveException error) when(error.Code=="AssetMemoryLimit"){return null;}
        catch(Exception error) when(error is JsonException or ArgumentException or InvalidOperationException or InvalidDataException or OverflowException){return null;}
        finally{ownership?.Dispose();}
    }

    private sealed class LimitedJsonBuffer:IBufferWriter<byte>
    {
        private readonly byte[] buffer=new byte[MaximumJsonBytes];
        public int Length {get;private set;}
        public ReadOnlyMemory<byte> Written=>buffer.AsMemory(0,Length);
        public Memory<byte> GetMemory(int sizeHint=0){Check(sizeHint);return buffer.AsMemory(Length);}
        public Span<byte> GetSpan(int sizeHint=0)=>GetMemory(sizeHint).Span;
        public void Advance(int count){if(count<0||count>buffer.Length-Length)throw new InvalidDataException("Optional witness exceeds limit.");Length+=count;}
        private void Check(int hint){if(hint<0||Math.Max(1,hint)>buffer.Length-Length)throw new InvalidDataException("Optional witness exceeds limit.");}
    }

    private static bool Valid(SettledSceneCatalogEvidence? value,ResourceIdentity? scene,SourceRevision revision,
        IReadOnlyList<SourceExtent> extents,ArchiveSnapshot? archive,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(value is null||scene is null||value.SceneOwner!=scene||!Identity(scene,false)||value.Revision!=revision||
            value.Candidates is null||value.Candidates.Count is <1 or >SceneCatalogTraversalCapture.MaximumCapture||
            value.AuthoredTerminals is null||value.AuthoredTerminals.Count>SceneCatalogTraversalCapture.MaximumTerminalCapture||
            value.Unresolved<0||value.ScopeComplete&&(value.Capped||value.Unresolved!=0||value.TargetedOnly)||
            value.ManifestPartial&&!value.TargetedOnly||archive is not null&&!Record(scene,29))return false;
        var covered=extents.ToHashSet();
        var paths=new Dictionary<string,SceneCatalogOccurrence>(StringComparer.Ordinal);
        foreach(var row in value.Candidates)
        {
            token.ThrowIfCancellationRequested();
            if(row is null||row.SceneOwner!=scene||row.Revision!=revision||row.CatalogId==0||
                !Identity(row.Catalog,false)||!Identity(row.Companion,false)||!Typed(row.Node,2002)||
                !Path(row.InstancePath)||row.Node.Ordinal!=row.InstancePath[^1].Ordinal||
                !Decoded(row.NodeExtent,row.Node.Ordinal,196)||!Decoded(row.CatalogReferenceExtent,row.Node.Ordinal,8)||
                !Physical(row.CatalogTableExtent)||row.ContainerWorld is not {} local||
                archive is not null&&(!Record(row.Catalog,3,row.CatalogId)||!Record(row.Companion,29)||
                  archive.RequireRecord(row.Catalog.Ordinal) is {} cat&&(row.CatalogTableExtent.RelativeSource!=cat.VolumeName||
                  row.CatalogTableExtent.Offset!=cat.Offset||row.CatalogTableExtent.Length<20||row.CatalogTableExtent.Length>cat.StoredSize)))
                return false;
            if(!paths.TryAdd(Key(row.InstancePath),row))return false;
            var parent=Matrix4x4.Identity;
            if(row.InstancePath.Count>1)
            {
                if(!paths.TryGetValue(Key(row.InstancePath.Take(row.InstancePath.Count-1)),out var previous)||
                    previous.Companion.Ordinal!=row.InstancePath[^1].Ordinal)return false;
                parent=previous.World;
            }
            if(!SceneCatalogOccurrenceLedger.TryCompose(local,parent,out var world)||world!=row.World)return false;
        }
        int extentCount=0;
        foreach(var terminal in value.AuthoredTerminals)
        {
            token.ThrowIfCancellationRequested();
            if(terminal is null||terminal.Revision!=revision||!Identity(terminal.Container,false)||!Path(terminal.InstancePath)||
                !paths.TryGetValue(Key(terminal.InstancePath),out var owner)||owner.Companion!=terminal.Container||
                !Typed(terminal.Terminal,2064,terminal.NativeId)||!Typed(terminal.Node,2002)||
                terminal.Terminal.Ordinal!=terminal.Container.Ordinal||terminal.Node.Ordinal!=terminal.Container.Ordinal||
                !Decoded(terminal.NodeExtent,terminal.Container.Ordinal,196)||!Decoded(terminal.NodeReferenceExtent,terminal.Container.Ordinal,8)||
                !SceneCatalogOccurrenceLedger.TryCompose(terminal.ContainerWorld,owner.World,out _)||
                terminal.PhysicalExtents is null||terminal.PhysicalExtents.Count is <1 or >4096||
                (extentCount+=terminal.PhysicalExtents.Count)>4096||terminal.PhysicalExtents.Any(e=>!Physical(e)))return false;
        }
        return true;

        bool Identity(ResourceIdentity? id,bool member)=>id is not null&&id.Ordinal>=0&&id.IndexContentId==revision.IndexContentId&&
            (member?id.MemberPath is {Length:>0 and <=128}:id.MemberPath is null)&&
            (archive is null||id.Ordinal<archive.Records.Count);
        bool Record(ResourceIdentity id,uint type,uint? native=null)=>archive!.Records[(int)id.Ordinal] is {} record&&
            record.Validity==ResourceValidity.Valid&&record.Type==type&&(native is null||record.Id==native);
        bool Typed(ResourceIdentity? id,uint type,uint? native=null)
        {
            if(!Identity(id,true))return false;
            var parts=id!.MemberPath!.Split('/');
            return parts is ["dc-object",var index,var t,var n]&&uint.TryParse(index,NumberStyles.None,CultureInfo.InvariantCulture,out _)&&
                uint.TryParse(t,NumberStyles.None,CultureInfo.InvariantCulture,out var kind)&&kind==type&&
                uint.TryParse(n,NumberStyles.None,CultureInfo.InvariantCulture,out var number)&&number!=0&&(native is null||native==number);
        }
        bool Path(IReadOnlyList<ResourceIdentity>? path)=>path is {Count:>=1 and <=SceneCatalogOccurrenceLedger.MaximumDepth}&&
            path[0]?.Ordinal==scene.Ordinal&&path.All(p=>Typed(p,2207));
        bool Decoded(DecodedExtent? e,long ordinal,long length)=>e is not null&&Identity(e.Container,false)&&e.Container.Ordinal==ordinal&&
            e.Offset>=0&&e.Length==length&&e.Offset<=long.MaxValue-e.Length;
        bool Physical(SourceExtent? e)=>e is not null&&e.Offset>=0&&e.Length>0&&e.Offset<=long.MaxValue-e.Length&&
            e.PayloadSha256 is {Length:64} sha&&sha.All(Uri.IsHexDigit)&&covered.Contains(e);
        static string Key(IEnumerable<ResourceIdentity> path)=>string.Concat(path.Select(p=>$"{p.Key.Length}:{p.Key}"));
    }
}
