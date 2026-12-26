using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Deviant.Catalog;

internal static class CacheAdmissionChecks
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("deviant-admission-");
        try
        {
            using var cache = new CacheManager(Path.Combine(root.FullName, "settings"),
                new(Path.Combine(root.FullName, "cache"), 1024 * 1024));
            var canonical = OperatingSystem.IsWindows() ? cache.Location.ToUpperInvariant() : cache.Location;
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var owner = Task.Factory.StartNew(() =>
            {
                using var mutex = new Mutex(false, "Deviant.Storage.Lock." + id);
                if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                try { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); }
                finally { mutex.ReleaseMutex(); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            int writes = 0;
            Task<CacheLease> Store(string key, CancellationToken ct = default) =>
                cache.AcquirePreparedOutputAsync("test", key, ".test", async (stream, token) =>
                {
                    writes++;
                    await stream.WriteAsync(new byte[4096], token);
                }, (path, _) => Task.FromResult(new FileInfo(path).Length == 4096), ct, skipBusyStorage: true);
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                var timer = Stopwatch.StartNew();
                try { using var lease = await Store("first"); throw new InvalidDataException("Busy root admitted."); }
                catch (IOException error) when (error.Data["ErrorCode"] is "CacheStorageBusy") { }
                if (timer.ElapsedMilliseconds >= 250 || writes != 0 || cache.ActivePreviewLeases != 0)
                    throw new InvalidDataException("Optional admission stalled or created an artifact.");
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                try { using var lease = await Store("cancelled", cancelled.Token); throw new InvalidDataException("Ignored cancellation."); }
                catch (OperationCanceledException) { }
            }
            finally { release.Set(); await owner; }

            using (var stored = await Store("first"))
            using (var hit = await Store("first"))
                if (writes != 1 || stored.Path != hit.Path || cache.UsageBytes != 4096)
                    throw new InvalidDataException("Failed cache recovery.");
            await cache.SetLimitAsync(0);
            try { using var lease = await Store("disabled"); throw new InvalidDataException("Disabled cache admitted."); }
            catch (IOException error) when (error.Data["ErrorCode"] is "CacheStorageLimit") { }
            if (writes != 1 || cache.ActivePreviewLeases != 0 || cache.UsageBytes != 0)
                throw new InvalidDataException("Unexpected cache growth or retained leases.");
            Console.WriteLine("Cache contention, cancellation, retry, reuse and disabled storage checks passed.");
        }
        finally { root.Delete(recursive: true); }
    }
}
