using System.Diagnostics;
using System.Collections.ObjectModel;

namespace Deviant.Assets;

/// <summary>Optional asset timings, file-read requests, and aggregate work counters.</summary>
public static class AssetLoadDiagnostics
{
    public const string ListenerName = "Deviant.AssetLoad";
    public const string MeasurementName = "Measurement";
    public const string CounterName = "Counters";
    public const int MaximumCounterFields = 32;
    public static DiagnosticListener Listener { get; } = new(ListenerName);
    public static bool CountersEnabled => Listener.IsEnabled(CounterName);

    private static readonly AsyncLocal<Action<string,long>?> archiveReadAdmission = new();

    /// <summary>Optional diagnostic-only, async-context-scoped admission for instrumented archive
    /// file reads, before their requested bytes are issued. Normal callers have no admission hook.
    /// CatalogRead may conservatively overlap a subsequent ArchiveRead in a shared session.</summary>
    public static IDisposable UseArchiveReadAdmission(Action<string,long> admit)
    {
        ArgumentNullException.ThrowIfNull(admit);
        var previous=archiveReadAdmission.Value;archiveReadAdmission.Value=admit;
        return new AdmissionScope(previous);
    }
    /// <summary>Add an admission restriction without replacing an existing upstream restriction.</summary>
    public static IDisposable UseAdditionalArchiveReadAdmission(Action<string,long> admit)
    {
        ArgumentNullException.ThrowIfNull(admit);
        var previous=archiveReadAdmission.Value;
        archiveReadAdmission.Value=(stage,bytes)=>{previous?.Invoke(stage,bytes);admit(stage,bytes);};
        return new AdmissionScope(previous);
    }    private sealed class AdmissionScope(Action<string,long>? previous):IDisposable
    {
        private bool disposed;
        public void Dispose(){if(disposed)return;disposed=true;archiveReadAdmission.Value=previous;}
    }
    public static IDisposable? Measure(string stage, string? key = null, string? relativeSource = null,
        long offset = 0, long requestedBytes = 0)
    {
        if(requestedBytes>0&&stage is "ArchiveRead" or "VerificationRead" or "CatalogRead")
            archiveReadAdmission.Value?.Invoke(stage,requestedBytes);
        return Listener.IsEnabled(MeasurementName)?new Timing(stage,key,relativeSource,offset,requestedBytes):null;
    }

    public static void Cache(string stage, string key, bool hit)
    {
        if (Listener.IsEnabled(MeasurementName))
            Listener.Write(MeasurementName, new AssetLoadMeasurement(stage, key, 0, null, 0, 0, hit));
    }

    public static void Counters(string stage, string? key, IReadOnlyDictionary<string, long> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (!CountersEnabled) return;
        if (values.Count > MaximumCounterFields || values.Keys.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 128))
            throw new ArgumentException("Diagnostic counters exceed the field limits.", nameof(values));
        var captured = new ReadOnlyDictionary<string, long>(new Dictionary<string, long>(values, StringComparer.Ordinal));
        Listener.Write(CounterName, new AssetLoadCounterMeasurement(stage, key, captured));
    }

    private sealed class Timing(string stage, string? key, string? source, long offset, long bytes) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Listener.Write(MeasurementName, new AssetLoadMeasurement(stage, key,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, source, offset, bytes, null));
        }
    }
}

/// <summary>Elapsed scope time includes failed or cancelled work. File bytes are requested bytes, not physical device I/O.</summary>
public sealed record AssetLoadMeasurement(string Stage, string? Key, double ElapsedMilliseconds,
    string? RelativeSource, long Offset, long RequestedBytes, bool? CacheHit);

public sealed record AssetLoadCounterMeasurement(string Stage, string? Key, IReadOnlyDictionary<string, long> Values);
