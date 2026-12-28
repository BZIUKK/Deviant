using System.Buffers.Binary;
using Deviant.Assets;
namespace Deviant.Formats.Narrative;

public enum MovieAliasResolutionStatus { NotApplicable, Unavailable, Missing, Unique, Ambiguous }
public sealed record MovieAliasEntry(ulong Key,string StoredName,long ValueOffset);
public sealed record MovieAliasResolution(ulong Key,MovieAliasResolutionStatus Status,IReadOnlyList<MovieAliasEntry> Candidates);
public sealed record MovieAliasEvidence(bool Qualified,string Diagnostic,IReadOnlyList<MovieAliasEntry> Entries)
{
    public MovieAliasResolution Resolve(ulong key)
    {
        if(key==0)return new(key,MovieAliasResolutionStatus.NotApplicable,[]);
        if(!Qualified)return new(key,MovieAliasResolutionStatus.Unavailable,[]);
        var matches=Entries.Where(e=>e.Key==key).ToArray();
        return new(key,matches.Length switch {0=>MovieAliasResolutionStatus.Missing,1=>MovieAliasResolutionStatus.Unique,_=>MovieAliasResolutionStatus.Ambiguous},Array.AsReadOnly(matches));
    }
}

/// <summary>
/// Optional bounded editor-property trailer on the two qualified MOV_MISC/MOV_ELEM scripts.
/// Numeric keys and alias names are linked only by exact QD child fields, not string searches.
/// This does not resolve an actual scene entity or skeleton.
/// </summary>
public static class MovieAliasEvidenceReader
{
    private const uint ParentField=0x0C5D8374,KeyField=0x0004EBF4,NameField=0x005278BC;
    public static MovieAliasEvidence ReadTrailer(ReadOnlyMemory<byte> trailer,ResourceIdentity identity,SourceRevision revision,
        long offset,IReadOnlyList<SourceExtent> sources,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        MovieAliasEvidence Unavailable(string detail)=>new(false,detail,[]);
        if(trailer.Length<9||trailer.Length>MovieTimelineReader.MaximumInputBytes)return Unavailable("No bounded editor alias trailer.");
        var data=trailer.Span;
        if(data[0]!=0||data[1]!=0||data[^3]!=0||data[^2]!=0||data[^1]!=0)return Unavailable("Unqualified editor alias trailer framing.");
        uint n=BinaryPrimitives.ReadUInt32LittleEndian(data[2..]);
        if(n==0||n!=trailer.Length-9)return Unavailable("Editor alias payload length does not match the bounded trailer.");
        var value=new QdPropertyValueReader().Read(trailer.Slice(6,(int)n),identity,revision,new(identity,checked(offset+6),n),sources,
            cancellationToken:token);
        if(value.Value is not {} qd)return Unavailable("Editor alias property data was not decoded: "+string.Join("; ",value.Diagnostics));
        return FromProperties(qd,token);
    }
    public static MovieAliasEvidence FromProperties(QdPropertyValueDocument doc,CancellationToken token=default)
    {
        var indexed=doc.Nodes.ToDictionary(n=>n.NodeId);
        var children=doc.ChildEdges.ToLookup(e=>e.ParentNodeId,e=>indexed[e.TargetNodeId]);
        var records=new List<(ulong Parent,ulong Key,string Label,long Offset)>();
        foreach(var obj in doc.Nodes.Where(n=>n.Kind==QdPropertyValueKind.Object))
        {
            token.ThrowIfCancellationRequested();
            var fields=children[obj.NodeId].ToLookup(n=>n.PropertyNameHash);
            var parent=fields[ParentField].ToArray();var key=fields[KeyField].ToArray();var name=fields[NameField].ToArray();
            if(parent.Length!=1||key.Length!=1||name.Length!=1||parent[0].Kind!=QdPropertyValueKind.SignedInteger||
                key[0].Kind!=QdPropertyValueKind.SignedInteger||key[0].RawValueBytes.Length!=8||
                parent[0].NumericBits is not {} pk||key[0].NumericBits is not {} k||k==0||
                name[0].Kind!=QdPropertyValueKind.String||name[0].StringIsValidUtf8!=true||name[0].StringDisplay is not {Length:>0} label)
                continue;
            records.Add((pk,k,label,key[0].ValueExtent?.Offset??key[0].OwnExtent.Offset));
        }
        var groups=records.Where(r=>r.Parent==0&&r.Label=="Aliases").Select(r=>r.Key).ToArray();
        if(groups.Length!=1)return new(false,"No unique qualified alias group.",[]);
        var group=groups.Single();
        var entries=records.Where(r=>r.Parent==group&&r.Label.EndsWith(" - Alias",StringComparison.Ordinal))
            .Select(r=>new MovieAliasEntry(r.Key,r.Label,r.Offset)).ToArray();
        return new(true,$"{entries.Length} script-local aliases; scene entity binding not resolved.",Array.AsReadOnly(entries));
    }
}
