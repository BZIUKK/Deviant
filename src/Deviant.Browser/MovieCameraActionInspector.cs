using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;

public sealed record MovieCameraInspection(ResourceIdentity Source, SourceRevision Revision,
    long Offset, MovieCameraActionDocument Document, SourceExtent RecordExtent);

/// <summary>No graph search; reads explicitly supplied archive ordinal and record offset only.</summary>
public sealed class MovieCameraActionInspector
{
    public async Task<MovieCameraInspection> ReadAsync(ArchiveSnapshot snapshot, ResourceIdentity source,
        long offset, CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(snapshot); ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if(source.IndexContentId!=snapshot.IndexContentId||source.MemberPath is not null||offset<0)
            throw new ArgumentException("Invalid explicit archive resource or offset.");
        var row=snapshot.Records.SingleOrDefault(r=>r.Ordinal==source.Ordinal);
        if(row is null || row.Type!=MovieCameraActionReader.ScriptResourceType || row.Validity!=ResourceValidity.Valid)
            throw new InvalidDataException("Expected an available script resource (type 4288).");
        if(offset>row.StoredSize-MovieCameraActionReader.PrefixBytes)
            throw new InvalidDataException("Camera prefix exceeds resource bounds.");
        var resolver=new ArchiveResourceResolver(snapshot);
        var prefix=await resolver.ReadAsync(source,offset,MovieCameraActionReader.PrefixBytes,token).ConfigureAwait(false);
        var length=MovieCameraActionReader.RecordBytes(prefix);
        // Exact-build observed object boundary: 8-byte next-object header followed by COM_CONT.
        const int nextBoundaryBytes=16;
        if(offset>row.StoredSize-length-nextBoundaryBytes)
            throw new InvalidDataException("Camera record/boundary exceeds resource bounds.");
        var bytes=await resolver.ReadAsync(source,offset,checked(length+nextBoundaryBytes),token).ConfigureAwait(false);
        if(!bytes.AsSpan(0,prefix.Length).SequenceEqual(prefix))
            throw new InvalidDataException("Camera prefix changed between bounded reads.");
        if(!bytes.AsSpan(length+8,8).SequenceEqual("COM_CONT"u8))
            throw new InvalidDataException("Unqualified camera record boundary; no next-object COM_CONT anchor.");
        var doc=new MovieCameraActionReader().Decode(row.Type,bytes.AsSpan(0,length),token);
        token.ThrowIfCancellationRequested();
        var volume=snapshot.Volumes.Single(v=>v.Package==row.Package);
        return new(source,new(snapshot.IndexContentId,snapshot.PhysicalSourceStamp),offset,doc,
            new(volume.RelativeName,checked(row.Offset+offset),length,doc.RecordSha256));
    }
}
