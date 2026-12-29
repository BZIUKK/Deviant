using Deviant.Assets;
using Deviant.Core;
using Deviant.Formats.Animation;

namespace Deviant.Browser;

public sealed record GameplayGraphIndexFailure(long Ordinal,uint Id,string Diagnostic);
public sealed record GameplayGraphIndexProgress(int Visited,int Total,int NamedRows,int ExactRows);

/// <summary>Opt-in bounded metadata index. No clip pose, mesh or rig geometry is loaded. Names remain graph-node labels.</summary>
public sealed class GameplayAnimationBulkIndex : IDisposable
{
    public const int MaximumGraphs=4096,MaximumRows=100_000;
    private readonly ArchiveSnapshot source;
    private readonly List<IDisposable> reservations=[];
    private readonly Dictionary<long,GameplayAnimationGraphInspection> graphs=[];
    private readonly List<GameplayGraphIndexFailure> failures=[];
    private bool disposed;
    private GameplayAnimationBulkIndex(ArchiveSnapshot source,int total){this.source=source;TotalGraphs=total;Revision=new(source.IndexContentId,source.PhysicalSourceStamp);}
    public SourceRevision Revision {get;}
    public int TotalGraphs {get;}
    public IReadOnlyDictionary<long,GameplayAnimationGraphInspection> Graphs=>graphs;
    public IReadOnlyList<GameplayGraphIndexFailure> Failures=>failures;
    public int NamedRows {get;private set;}
    public int ExactRows {get;private set;}
    public int UnresolvedRows=>NamedRows-ExactRows;
    public int UniqueClips {get;private set;}

    public static async Task<GameplayAnimationBulkIndex> ReadAsync(ArchiveSnapshot source,AssetMemoryBudget budget,
        IProgress<GameplayGraphIndexProgress>? progress=null,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(source);ArgumentNullException.ThrowIfNull(budget);token.ThrowIfCancellationRequested();
        var records=source.Records.Where(r=>r.Type==GameplayAnimationGraphReader.ResourceType).Take(MaximumGraphs+1).ToArray();
        if(records.Length>MaximumGraphs)throw new InvalidDataException("Gameplay graph inventory exceeds the bounded graph count.");
        var index=new GameplayAnimationBulkIndex(source,records.Length);
        try
        {
            var inspector=new GameplayAnimationGraphInspector();
            foreach(var record in records)
            {
                token.ThrowIfCancellationRequested();
                if(record.Validity!=ResourceValidity.Valid)index.failures.Add(new(record.Ordinal,record.Id,"Archive record unavailable."));
                else try
                {
                    var graph=await inspector.ReadAsync(source,record.Ordinal,budget,token,includeTiming:false).ConfigureAwait(false);
                    if(graph.Rows.Count>MaximumRows-index.NamedRows)throw new InvalidDataException("Graph exceeds remaining bounded bulk row capacity.");
                    var reservation=budget.Reserve(checked(4096L+graph.Rows.Sum(r=>1024L+2L*r.Label.StoredName.Length+2L*(r.ClipIdentity?.Key.Length??0))),"bulk gameplay graph metadata rows");
                    try{index.graphs.Add(record.Ordinal,graph);index.reservations.Add(reservation);}
                    catch{reservation.Dispose();throw;}
                    index.NamedRows+=graph.Rows.Count;index.ExactRows+=graph.Rows.Count(r=>r.ClipIdentity is not null);
                }
                catch(OperationCanceledException){throw;}
                catch(ArchiveException ex) when(ex.Code=="SourceChanged"){throw;}
                catch(Exception ex) when(ex is InvalidDataException or ArchiveException or IOException or OverflowException)
                {index.failures.Add(new(record.Ordinal,record.Id,ex.Message));}
                progress?.Report(new(index.graphs.Count+index.failures.Count,records.Length,index.NamedRows,index.ExactRows));
            }
            index.UniqueClips=CountUniqueClips(index.graphs.Values);
            index.EnsureCurrent(source);token.ThrowIfCancellationRequested();return index;
        }
        catch{index.Dispose();throw;}
    }
    public static int CountUniqueClips(IEnumerable<GameplayAnimationGraphInspection> graphs)=>graphs.SelectMany(g=>g.Rows).Where(r=>r.ClipIdentity is not null).Select(r=>r.ClipIdentity).Distinct().Count();
    /// <summary>Re-use only for the same archive/build and unchanged physical source stamps. Actions still verify exact graph hash/member.</summary>
    public void EnsureCurrent(ArchiveSnapshot expected)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(expected.IndexContentId!=Revision.IndexContentId||expected.PhysicalSourceStamp!=source.PhysicalSourceStamp)
            throw new ArchiveException("SourceChanged","Bulk gameplay graph index belongs to a different archive revision.");
        var revisions=new FileRevisionProvider();
        if(revisions.Capture(source.IndexPath)!=source.IndexStamp)throw new ArchiveException("SourceChanged","Bulk gameplay graph index source changed.");
        // Include failures too: the inventory must not silently re-use stale unsupported diagnostics.
        var packages=source.Records.Where(r=>r.Type==GameplayAnimationGraphReader.ResourceType&&r.Validity==ResourceValidity.Valid).Select(r=>r.Package)
            .Concat(graphs.Values.Select(g=>source.Records[(int)g.Container.Ordinal].Package)).Distinct().ToHashSet();
        foreach(var v in source.Volumes.Where(v=>packages.Contains(v.Package)))
            if(revisions.Capture(v.FilePath)!=v.Stamp)throw new ArchiveException("SourceChanged","Bulk gameplay graph source volume changed.");
    }
    public void Dispose(){if(disposed)return;disposed=true;foreach(var r in reservations)r.Dispose();reservations.Clear();graphs.Clear();failures.Clear();}
}
