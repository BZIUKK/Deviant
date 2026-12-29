using System.Numerics;
using Deviant.Assets;

namespace Deviant.Browser;

/// <summary>Exact retained endpoint evidence from the existing terminal sampler refusal.
/// This is diagnostic evidence only, not an alternate branch or export decision.</summary>
public sealed record AnimationFbxFailureReceipt(ResourceIdentity Clip,ResourceIdentity Owner,string TargetKey,
    int NodeOrdinal,double StartSeconds,double EndSeconds,double FailedFraction,
    SourceTransform StartMatrix,SourceTransform EndMatrix,Vector3 StartEuler,Vector3 EndEuler,string Diagnostic);

/// <summary>Opt-in async-context diagnostic observer. No observer or receipt is created on normal paths.</summary>
public static class AnimationFbxFailureDiagnostics
{
    private static readonly AsyncLocal<Action<AnimationFbxFailureReceipt>?> observer=new();
    public static bool IsActive=>observer.Value is not null;
    public static IDisposable Observe(Action<AnimationFbxFailureReceipt> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var previous=observer.Value;observer.Value=handler;return new Scope(previous);
    }
    private sealed class Scope(Action<AnimationFbxFailureReceipt>? previous):IDisposable
    {
        private bool disposed;
        public void Dispose(){if(disposed)return;disposed=true;observer.Value=previous;}
    }
    internal static void Report(ResourceIdentity clip,ResourceIdentity owner,string key,int ordinal,
        double start,double end,double fraction,SourceTransform first,SourceTransform last,
        Vector3 firstEuler,Vector3 lastEuler,string diagnostic)
    {
        observer.Value?.Invoke(new(clip,owner,key,ordinal,start,end,fraction,first,last,firstEuler,lastEuler,diagnostic));
    }
}
