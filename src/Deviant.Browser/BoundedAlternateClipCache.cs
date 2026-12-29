namespace Deviant.Browser;

/// <summary>One exact alternate admission for a serialized preview clock. Evicts before loading; never returns a stale key.</summary>
public sealed class BoundedAlternateClipCache<TKey,T> : IDisposable where TKey:notnull where T:class,IDisposable
{
    private T? current;private TKey? key;private bool disposed,loading;
    public int Count=>current is null?0:1;
    public T? Find(TKey exact)=>current is not null&&EqualityComparer<TKey>.Default.Equals(key,exact)?current:null;
    public async Task<T> AdmitAsync(TKey exact,Func<CancellationToken,Task<T>> load,CancellationToken token=default)
    {
        ObjectDisposedException.ThrowIf(disposed,this);token.ThrowIfCancellationRequested();
        if(loading)throw new InvalidOperationException("Alternate clip admission must be serialized.");
        if(Find(exact) is {} retained)return retained;
        loading=true;T? pending=null;
        try
        {
            Evict();pending=await load(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();ObjectDisposedException.ThrowIf(disposed,this);
            current=pending??throw new InvalidDataException("Alternate clip admission returned no source.");key=exact;pending=null;return current;
        }
        finally{pending?.Dispose();loading=false;}
    }
    private void Evict(){var prior=current;current=null;key=default;prior?.Dispose();}
    public void Dispose(){if(disposed)return;disposed=true;Evict();}
}
