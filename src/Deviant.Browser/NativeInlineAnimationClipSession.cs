using System.Security.Cryptography;
using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Animation;

namespace Deviant.Browser;

/// <summary>Verified exact direct archive ANIMDATA resource with inline native stream, not a container-member guess.</summary>
public sealed class NativeInlineAnimationClipSession:IDisposable
{
    private readonly SourceExtentVerificationLease verifier;private readonly AnimationWideSamples samples;private bool disposed;
    public ResourceIdentity Identity{get;}public uint NativeId{get;}public SourceRevision Revision{get;}public SourceExtent Extent{get;}public int SecondaryTrackCount{get;}public AnimationWideSamples Samples=>!disposed?samples:throw new ObjectDisposedException(nameof(NativeInlineAnimationClipSession));
    private NativeInlineAnimationClipSession(ResourceIdentity identity,uint nativeId,SourceRevision revision,SourceExtent extent,SourceExtentVerificationLease verifier,AnimationWideSamples samples,int secondaryTrackCount)
    {Identity=identity;NativeId=nativeId;Revision=revision;Extent=extent;this.verifier=verifier;this.samples=samples;SecondaryTrackCount=secondaryTrackCount;}
    public static async Task<NativeInlineAnimationClipSession> OpenAsync(ArchiveSnapshot source,ResourceIdentity identity,uint nativeId,AssetMemoryBudget budget,string? expectedSha256=null,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var revision=new SourceRevision(source.IndexContentId,source.PhysicalSourceStamp);
        if(identity.IndexContentId!=revision.IndexContentId||identity.MemberPath is not null||identity.Ordinal<0||identity.Ordinal>=source.Records.Count||
            source.Records[(int)identity.Ordinal] is not {Type:AnimationDataReader.ResourceType,Validity:ResourceValidity.Valid} row||row.Id!=nativeId||row.StoredSize is <48 or >8*1024*1024||
            source.Records.Count(r=>r.Type==row.Type&&r.Id==row.Id)!=1)throw new InvalidDataException("Exact inline clip identity unavailable or ambiguous.");
        using var scratch=budget.Reserve(checked(row.StoredSize*16L+2*1024*1024),"inline native clip metadata");
        var resolver=new ArchiveResourceResolver(source);var raw=await resolver.ReadAsync(identity,0,(int)row.StoredSize,token).ConfigureAwait(false);
        var digest=Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        if(expectedSha256 is not null&&!StringComparer.OrdinalIgnoreCase.Equals(expectedSha256,digest))throw new ArchiveException("SourceChanged","Inline animation clip digest changed.");
        var extent=new SourceExtent(row.VolumeName,row.Offset,row.StoredSize,digest);
        SourceExtentVerificationLease? verified=null;AnimationWideSamples? motion=null;
        try
        {
            verified=await new SourceExtentVerifier().AcquireAsync(source,[extent],token,8*1024*1024).ConfigureAwait(false);
            var result=new AnimationDataReader().Decode(raw,identity,revision,extent,AnimationReadProfile.Version14Blocks,token);
            var document=result.Value??throw new InvalidDataException("Inline animation frame unavailable.");
            var layout=document.Version14Layout??throw new InvalidDataException("Inline v14 animation layout unavailable.");
            var descriptor=AnimationVersion14Streams.ReadDescriptor(document,token);
            if(layout.PostTableRemainderResourceOffset is not long offset||layout.PostTableRemainderLength is not long length||
                length!=(long)descriptor.Sizing.AlignedSourceByteLength||offset<0||length<0||offset+length!=raw.Length)
                throw new InvalidDataException("Inline animation stream does not match exact native sizing and EOF.");
            motion=AnimationWideSamples.Read(document,raw.AsMemory((int)offset,(int)length),budget.Reserve,token);
            verified.EnsureUnchanged();
            var session=new NativeInlineAnimationClipSession(identity,nativeId,revision,extent,verified,motion,descriptor.SecondaryFlags.Length);verified=null;motion=null;return session;
        }
        finally{motion?.Dispose();verified?.Dispose();}
    }
    public void EnsureUnchanged(){ObjectDisposedException.ThrowIf(disposed,this);verifier.EnsureUnchanged();}
    public void Dispose(){if(disposed)return;disposed=true;samples.Dispose();verifier.Dispose();}
}
