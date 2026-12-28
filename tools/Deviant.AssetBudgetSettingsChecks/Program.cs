using System.Text.Json;
using Deviant.Browser;
using Deviant.Catalog;
using Deviant.Core;

const long MiB = 1048576;
SystemRamSnapshot Ram(long totalGiB, long availableGiB) => new(totalGiB * 1024 * MiB, availableGiB * 1024 * MiB);
void Check(bool result, string label) { if (!result) throw new Exception(label); Console.WriteLine($"PASS {label}"); }
Check(AssetMemorySettings.Resolve(null, Ram(4, 2)) == 512, "small RAM first estimate");
Check(AssetMemorySettings.Resolve(null, Ram(64, 32)) == 2048, "high RAM first estimate bounded");
Check(AssetMemorySettings.Resolve(null, Ram(64, 1)) == 512, "low available RAM first estimate");
Check(AssetMemorySettings.Resolve(null, Ram(12, 4)) == 1024, "available RAM bounds estimate");
Check(AssetMemorySettings.Resolve(768, Ram(64, 32)) == 768, "explicit preference preserved");
Check(AssetMemorySettings.Resolve(-10, Ram(64, 32)) == 512 && AssetMemorySettings.Resolve(99999, Ram(64, 32)) == 512, "invalid explicit limits use fallback");
Check(AssetMemorySettings.Resolve(null, default) == 512, "unknown RAM fallback");
Check(AssetMemorySettings.SuggestIncrease(512, 300 * MiB, 400 * MiB, Ram(16, 8)) == 768, "increase rounds to required admission");
Check(AssetMemorySettings.SuggestIncrease(512, 300 * MiB, 400 * MiB, Ram(16, 1)) == null, "insufficient available RAM declines increase");
Check(AssetMemorySettings.SuggestIncrease(512, 300 * MiB, long.MaxValue, Ram(64, 32)) == null, "oversize request cannot overflow or recommend unsupported budget");
var budget = new AssetMemoryBudget(512 * MiB);
using var retained = budget.Reserve(300 * MiB, "fixture");
Exception? failure = null;
try { using var denied = budget.Reserve(400 * MiB, "decode"); } catch (ArchiveException error) { failure = error; }
Check(failure is not null, "real admission denied");
var gate = new AssetBudgetPromptState();
Check(gate.TryOffer(new OutOfMemoryException(), 512, 512, Ram(64, 32)) == null, "real OOM distinct");
Check(gate.TryOffer(new ArchiveException("AssetMemoryLimit", "other fixed domain cap"), 512, 512, Ram(64, 32)) == null, "unmeasured domain limit distinct");
Check(gate.TryOffer(failure!, 512, 768, Ram(64, 32)) == null, "saved change awaits restart");
Check(gate.TryOffer(failure!, 512, 512, Ram(64, 1)) == null, "no offer when insufficient RAM");
Check(gate.TryOffer(failure!, 512, 512, Ram(64, 32)) == 768, "confirmed measured admission offers increase");
Check(gate.TryOffer(failure!, 512, 512, Ram(64, 32)) == null && budget.MaximumBytes == 512 * MiB, "dismissal suppresses repeats and leaves live limit unchanged");
Check(AssetMemorySettings.Resolve(512, Ram(64,32)) == 512, "legacy explicit 512 preserved");
var lowGate = new AssetBudgetPromptState();
Check(lowGate.TryExplain(failure!, 512, 512, Ram(64,1))?.Contains("No safe higher budget") == true && lowGate.TryExplain(failure!,512,512,Ram(64,1)) == null, "single actionable low-RAM explanation");
var maxBudget = new AssetMemoryBudget(2048 * MiB);
Exception? maxFailure = null;
try { using var denied = maxBudget.Reserve(2049 * MiB, "oversize"); } catch (ArchiveException error) { maxFailure = error; }
Check(new AssetBudgetPromptState().TryExplain(maxFailure!,2048,2048,Ram(64,32))?.Contains("supported maximum") == true, "max-limit explanation");
Check(new AssetBudgetPromptState().TryExplain(failure!,512,768,Ram(64,32))?.Contains("restart Deviant") == true, "pending restart explanation");
Check(new AssetBudgetPromptState().TryExplain(new OutOfMemoryException(),512,512,Ram(64,32)) == null, "real OOM receives no budget explanation");
var host = SystemRamSnapshot.Capture();
Console.WriteLine($"Host physical MiB {host.TotalBytes/MiB}, available MiB {host.AvailableBytes/MiB}, estimate {AssetMemorySettings.Estimate(host)} MiB");
var root = Directory.CreateTempSubdirectory("Deviant-asset-budget-settings-");
var settingFolder = root.CreateSubdirectory("settings").FullName;
var location = root.CreateSubdirectory("cache").FullName;
var settingsFile = Path.Combine(settingFolder, "cache.json");
using (var first = new CacheManager(settingFolder, new CacheSettings(location), () => Ram(64,32)))
    Check(first.AssetMemoryMiB == 2048, "first initialization selects estimate");
File.WriteAllText(settingsFile, JsonSerializer.Serialize(new { Location = location, Workers = 2, GraphicsMaximumMiB = 768, FutureValue = new { Key = "keep" } }));
using (var migrated = new CacheManager(settingFolder, ramProbe: () => Ram(12,4)))
{
    Check(migrated.AssetMemoryMiB == 1024 && migrated.GraphicsMaximumMiB == 768 && migrated.Workers == 2, "legacy missing setting migrates without changing unrelated settings");
    await migrated.SetAssetMemoryAsync(1280);
    Check(migrated.GraphicsMaximumMiB == 768 && migrated.Workers == 2, "asset-only save preserves graphics and worker settings");
    try { await migrated.SetAssetMemoryAsync(2049); throw new Exception("invalid setting accepted"); } catch (ArgumentOutOfRangeException) { }
    Check(migrated.AssetMemoryMiB == 1280, "invalid save rejected");
}
using (var doc = JsonDocument.Parse(File.ReadAllText(settingsFile)))
    Check(doc.RootElement.GetProperty("FutureValue").GetProperty("Key").GetString() == "keep", "unknown settings round trip");
using (var reopened = new CacheManager(settingFolder, ramProbe: () => Ram(4,1)))
    Check(reopened.AssetMemoryMiB == 1280, "saved preference preserved on low RAM later");
Console.WriteLine($"Fixture: {root.FullName}");
