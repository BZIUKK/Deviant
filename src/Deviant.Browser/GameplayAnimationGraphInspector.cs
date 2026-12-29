using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Animation;
using Deviant.Formats.Containers;

namespace Deviant.Browser;

public sealed record GameplayAnimationGraphRow(GameplayAnimationGraphLabel Label,ResourceIdentity? ClipIdentity,
    string Status,float? DurationSeconds,int? FrameCount,int? PrimaryTrackRows)
{
    public CompatibleArchiveClipSelector? Selector => ClipIdentity is { } id ? new(id.Ordinal,Label.ClipNativeId,id.MemberPath) : null;
}
public sealed record GameplayAnimationGraphInspection(ResourceIdentity Source,ResourceIdentity Container,SourceRevision Revision,
    IReadOnlyList<GameplayAnimationGraphRow> Rows,string GraphSha256,int UnparsedGraphBytes,uint FormatVersion=37);

/// <summary>Resolve stored graph labels to one exact referenced native clip directory, never globally by numeric ID.</summary>
public sealed class GameplayAnimationGraphInspector
{
    public async Task<GameplayAnimationGraphInspection> ReadAsync(ArchiveSnapshot snapshot,long ordinal,
        AssetMemoryBudget budget,CancellationToken token=default,bool includeTiming=true)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(budget);token.ThrowIfCancellationRequested();
        if(ordinal<0||ordinal>=snapshot.Records.Count)throw new ArgumentOutOfRangeException(nameof(ordinal));
        var row=snapshot.Records[(int)ordinal];
        if(row.Ordinal!=ordinal||row.Type!=GameplayAnimationGraphReader.ResourceType||row.Validity!=ResourceValidity.Valid||row.StoredSize<0||row.StoredSize>GameplayAnimationGraphReader.MaximumBytes)
            throw new InvalidDataException("Choose an available type15000 gameplay graph.");
        var source=new ResourceIdentity(snapshot.IndexContentId,ordinal);
        using var metadata=budget.Reserve(checked(row.StoredSize*10L+65536),"gameplay animation graph metadata");
        var bytes=await new ArchiveResourceResolver(snapshot).ReadAsync(source,0,checked((int)row.StoredSize),token).ConfigureAwait(false);
        var graph=GameplayAnimationGraphReader.Decode(bytes,token);
        var candidate=snapshot.Records.Where(r=>r.Type==29&&r.Id==graph.ContainerNativeId).Take(2).ToArray();
        if(candidate.Length!=1||candidate[0].Validity!=ResourceValidity.Valid)throw new InvalidDataException("Gameplay graph container reference is missing or ambiguous.");
        var target=new ResourceIdentity(snapshot.IndexContentId,candidate[0].Ordinal);
        using var lease=await NativeContainerLease.OpenMetadataAsync(snapshot,target,budget,token).ConfigureAwait(false);
        var frames=lease.Directory.Objects.Where(f=>f.NativeType==NativeAnimationDataReader.NativeType).GroupBy(f=>f.NativeId).ToDictionary(g=>g.Key,g=>g.Take(2).ToArray());
        var results=new List<GameplayAnimationGraphRow>();
        var resolved=new Dictionary<uint,(ResourceIdentity? Identity,string Status,float? Duration,int? Frames,int? Tracks)>();
        foreach(var label in graph.Labels)
        {
            token.ThrowIfCancellationRequested();
            if(!resolved.TryGetValue(label.ClipNativeId,out var value))
            {
                if(!frames.TryGetValue(label.ClipNativeId,out var matches))value=(null,"Missing clip member",null,null,null);
                else if(matches.Length!=1)value=(null,"Ambiguous clip member",null,null,null);
                else
                {
                    var frame=matches[0];
                    if(frame.ClassCount!=3||!new NativeCommonPrefixReader().TryRead(frame,out var prefix,out _,token)||prefix is null||frame.RawPayload.Length-prefix.NextClassOffset<12||!frame.RawPayload.Span.Slice(prefix.NextClassOffset,8).SequenceEqual("ANIMDATA"u8))
                        value=(null,"Unsupported ANIMDATA member",null,null,null);
                    else
                    {
                        value=(frame.Identity,"Verified graph reference",null,null,null);
                        // Timing/track table is optional. Failure does not erase the proven name/clip relationship.
                        if(includeTiming)try
                        {
                            using var scratch=budget.Reserve(checked(frame.RawPayload.Length*48L+65536),"gameplay graph clip summary");
                            var decoded=new NativeAnimationDataReader().Decode(frame,lease.Revision,lease.SourceExtents,AnimationReadProfile.Version14Tables,token);
                            var layout=decoded.Value?.Version14Layout;var timing=layout?.Timing;
                            var tracks=layout?.Tables.SingleOrDefault(t=>t.Kind=="0x40");
                            value=(frame.Identity,value.Status,timing?.Duration,timing?.Count,tracks?.Rows.Count);
                        }
                        catch(ArchiveException e)when(e.Code=="AssetMemoryLimit"){value=(frame.Identity,"Verified graph reference; timing exceeds memory limit",null,null,null);}
                        catch(InvalidDataException){value=(frame.Identity,"Verified graph reference; timing unsupported",null,null,null);}
                    }
                }
                resolved[label.ClipNativeId]=value;
            }
            results.Add(new(label,value.Identity,value.Status,value.Duration,value.Frames,value.Tracks));
        }
        lease.EnsureUnchanged();token.ThrowIfCancellationRequested();
        var revisions=new FileRevisionProvider();var graphVolume=snapshot.Volumes.Single(v=>v.Package==row.Package);
        if(revisions.Capture(snapshot.IndexPath)!=snapshot.IndexStamp||revisions.Capture(graphVolume.FilePath)!=graphVolume.Stamp)
            throw new ArchiveException("SourceChanged","Gameplay graph source changed during clip resolution.");
        var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        return new(source,target,lease.Revision,Array.AsReadOnly(results.ToArray()),hash,graph.RemainingBytes,graph.FormatVersion);
    }
}
