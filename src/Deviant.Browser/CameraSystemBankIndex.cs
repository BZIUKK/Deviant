using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Narrative;

namespace Deviant.Browser;
public sealed class CameraSystemBankCensus:IDisposable
{
    private readonly AssetMemoryBudget.Reservation retained;private readonly ArchiveSnapshot source;private readonly HashSet<uint> packages;private bool disposed;
    internal CameraSystemBankCensus(ArchiveSnapshot source,HashSet<uint> packages,SourceRevision revision,int candidates,IReadOnlyList<CameraSystemBankHeader> banks,long bytes,IReadOnlyList<string> diagnostics,AssetMemoryBudget.Reservation retained)
    {this.source=source;this.packages=packages;Revision=revision;Candidates=candidates;Banks=banks;PhysicalBytesRead=bytes;Diagnostics=diagnostics;this.retained=retained;}
    public SourceRevision Revision{get;}public int Candidates{get;}public IReadOnlyList<CameraSystemBankHeader> Banks{get;}
    public long PhysicalBytesRead{get;}public IReadOnlyList<string> Diagnostics{get;}
    public void EnsureCurrent(ArchiveSnapshot expected)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        var provider=new FileRevisionProvider();
        if(expected.IndexContentId!=Revision.IndexContentId||expected.PhysicalSourceStamp!=Revision.PhysicalSourceStamp||provider.Capture(source.IndexPath)!=source.IndexStamp||
            source.Volumes.Where(v=>packages.Contains(v.Package)).Any(v=>provider.Capture(v.FilePath)!=v.Stamp))throw new ArchiveException("SourceChanged","Camera bank source changed.");
    }
    public void Dispose(){if(disposed)return;disposed=true;retained.Dispose();}
}

/// <summary>Opt-in exact camera bank metadata; bounded source prefixes, no raw asset copies or disk caches.</summary>
public static class CameraSystemBankIndex
{
    public const int MaximumBanks=4096;public const long MaximumPhysicalBytes=64L*1024*1024;
    public static async Task<CameraSystemBankCensus> ReadAsync(ArchiveSnapshot snapshot,AssetMemoryBudget budget,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(budget);token.ThrowIfCancellationRequested();
        var rows=snapshot.Records.Where(r=>r.Type==CameraSystemBankReader.NativeType).ToArray();
        if(rows.Length>MaximumBanks)throw new InvalidDataException("Camera bank count exceeds bound.");
        var revision=new SourceRevision(snapshot.IndexContentId,snapshot.PhysicalSourceStamp);long bytes=snapshot.IndexStamp.Length;
        if(bytes>MaximumPhysicalBytes)throw new InvalidDataException("Camera bank metadata source exceeds bound.");
        var provider=new FileRevisionProvider();if(provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp)throw new ArchiveException("SourceChanged","Camera bank archive index changed.");
        using var pinned=ArchiveSourceSession.Acquire(snapshot,(size,category)=>budget.Reserve(size,category));var resolver=new ArchiveResourceResolver(snapshot);
        var banks=new List<CameraSystemBankHeader>();var diagnostics=new List<string>();int referenceTotal=0;
        var retained=budget.Reserve(8L*1024*1024,"camera bank bounded retained metadata");try{
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();var id=new ResourceIdentity(snapshot.IndexContentId,row.Ordinal);
            try
            {
                if(row.Validity!=ResourceValidity.Valid)throw new InvalidDataException("Camera bank resource unavailable.");
                // Actual profiles fit in 1KiB. If a future valid common reference count is larger, read only
                // the necessary bounded prefix up to the native metadata cap; never read the entire bank.
                int length=(int)Math.Min(row.StoredSize,CameraSystemBankReader.MaximumPrefix);
                if(bytes>MaximumPhysicalBytes-length)throw new InvalidOperationException("Camera bank metadata I/O cap reached.");
                using var lease=budget.Reserve(length*2L+65536,"camera bank prefix");
                // First small receipt, then exact additional bytes only if common envelope declares a larger prefix.
                int initial=Math.Min(length,1024);var first=await resolver.ReadAsync(id,0,initial,token).ConfigureAwait(false);bytes+=initial;
                byte[] prefix=first;
                if(initial>=16)
                {
                    uint commonLength=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(12));
                    long needed=16L+commonLength+16+16+24;
                    int take=(int)Math.Min(length,Math.Min(CameraSystemBankReader.MaximumPrefix,needed));
                    if(take>initial){if(bytes>MaximumPhysicalBytes-(take-initial))throw new InvalidOperationException("Camera bank metadata I/O cap reached.");var additional=await resolver.ReadAsync(id,initial,take-initial,token).ConfigureAwait(false);bytes+=additional.Length;prefix=[..first,..additional];}
                }
                var bank=CameraSystemBankReader.Read(row.Type,id,revision,row.StoredSize,prefix,token);referenceTotal=checked(referenceTotal+bank.CommonReferences.Count);if(referenceTotal>16384)throw new InvalidOperationException("Camera bank total common references exceed bound.");banks.Add(bank);
            }
            catch(InvalidDataException e){diagnostics.Add($"Camera bank {row.Ordinal}: {e.Message}");}
            catch(ArchiveException e) when(e.Code!="SourceChanged"&&e.Code!="AssetMemoryLimit"){diagnostics.Add($"Camera bank {row.Ordinal}: {e.Code}: {e.Message}");}
        }
        token.ThrowIfCancellationRequested();
        var packages=rows.Select(r=>r.Package).ToHashSet();if(provider.Capture(snapshot.IndexPath)!=snapshot.IndexStamp||snapshot.Volumes.Where(v=>packages.Contains(v.Package)).Any(v=>provider.Capture(v.FilePath)!=v.Stamp))throw new ArchiveException("SourceChanged","Camera bank source changed.");
        return new(snapshot,packages,revision,rows.Length,banks.AsReadOnly(),bytes,diagnostics.AsReadOnly(),retained);
        }catch{retained.Dispose();throw;}
    }
}
